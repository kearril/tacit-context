using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi;
using TacitContext.Core;
using TacitContext.Core.Logging;
using TacitContext.Core.Models;
using TacitContext.Core.Search;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Sync;
using TacitContext.Core.Transcripts;
using TacitContext.Core.Updates;
using TacitContext.Core.Writing;

namespace TacitContext.Host.Api;

internal sealed record PageSearchBody(string Query, int? Limit = null);

internal sealed record PageSearchHit(
    string Slug,
    string Path,
    int? LineFrom,
    int? LineTo,
    string Title,
    string Summary,
    DateOnly? Updated,
    string Match,
    IReadOnlyList<string> Links,
    double? Probability);

internal sealed record PageSearchReply(IReadOnlyList<PageSearchHit> Items, int TotalMatches, IReadOnlyList<string> Notes, string Text);

internal sealed record RawSearchBody(
    string Query,
    int? Limit = null,
    string? Machine = null,
    string? Client = null,
    string? Cwd = null,
    string? Since = null,
    string? Until = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RawFindBody(
    string Query,
    int? Limit = null,
    string? Machine = null,
    string? Client = null,
    string? Cwd = null,
    string? Since = null,
    string? Until = null,
    bool Any = false,
    string? Sort = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RawLocateBody(
    string Id,
    string Query,
    int? Limit = null,
    bool Any = false,
    string? Sort = null);

internal sealed record RawSearchHit(
    string Source,
    int? LineFrom,
    int? LineTo,
    string? Date,
    string? Project,
    string? Title,
    string Match,
    double? Probability,
    int? SessionHits = null,
    string? ShortId = null,
    string? MatchedTool = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RawLineRange? SecondaryRange = null);

internal sealed record RawSearchReply(IReadOnlyList<RawSearchHit> Items, int TotalMatches, IReadOnlyList<string> Notes, string Text);

internal sealed record WorkstreamBody(
    string? Name = null, string? Status = null, string? Summary = null, string? Background = null, string? Conventions = null,
    string? State = null, string? Log = null, bool ConfirmNoSecret = false);

internal sealed record SyncBody(SyncTarget Repo = SyncTarget.All);

internal sealed record ScanBody(bool DryRun = false, bool Force = false, bool Rescan = false, string? Client = null);

internal sealed record ClearRawBody(string? Id = null, string? Client = null);

internal sealed record SettingsBody(string Hash, SettingsChanges Changes);

internal sealed record RestartReply(string Message);

internal sealed record ShutdownReply(string Message);

internal sealed record PagesReply(IReadOnlyList<PageItem> Pages);

internal sealed record WorkstreamsReply(IReadOnlyList<WorkstreamItem> Workstreams);

internal sealed record PersonaReply(string Text);

internal sealed record RawSessionsReply(IReadOnlyList<RawItem> Sessions, int Total);

internal sealed record SyncReply(IReadOnlyList<RepoStatus> Repos);

internal sealed record ReindexReply(int Pages, int Transcripts);

internal sealed record ProbeReply(IReadOnlyList<ProbeResult> Results);

internal sealed record ApiFailure([property: JsonConverter(typeof(JsonStringEnumConverter<TacitError>))] TacitError Error, string Message);

/// <summary>
/// The HTTP API under /api, for the CLI and the web interface. No login: a request from another device on a private
/// network is served, but every request must come from the service's own origin, name a host that belongs to this
/// machine (DNS rebinding), and send JSON when it writes.
/// </summary>
internal static class TacitApi
{
    private const string Prefix = "/api";

    // Port is not checked: only the hostname matters for DNS rebinding defense.
    private static readonly Regex LoopbackHost = new(@"^(?:127\.0\.0\.1|localhost|\[::1\])(?::\d{1,5})?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static JsonSerializerOptions Json { get; } = CreateJson();

    public static void ApplyJson(JsonSerializerOptions options)
    {
        options.TypeInfoResolverChain.Insert(0, ApiJson.Default);
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.NumberHandling = JsonNumberHandling.Strict;
        // A body without a required field, or with null where the contract has none, is a bad request, not a null.
        options.RespectRequiredConstructorParameters = true;
        options.RespectNullableAnnotations = true;
    }

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        ApplyJson(options);
        options.TypeInfoResolver = ApiJson.Default;
        return options;
    }

    public static void AddOpenApi(IServiceCollection services)
    {
        services.ConfigureHttpJsonOptions(options => ApplyJson(options.SerializerOptions));
        services.AddOpenApi(options =>
        {
            // The frontend's type generator reads OpenAPI 3.0 and 3.1 only.
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "TacitContext API";
                // A relative server keeps the snapshot the same on every port the service runs on.
                document.Servers = [new OpenApiServer { Url = "/" }];
                // The generator writes null into a shared enum's values when it first meets the enum as nullable.
                foreach (var schema in document.Components?.Schemas?.Values.OfType<OpenApiSchema>() ?? [])
                {
                    if (schema.Enum is { } values)
                        schema.Enum = [.. values.Where(value => value is not null && value.GetValueKind() != JsonValueKind.Null)];
                }
                return Task.CompletedTask;
            });
        });
    }

    public static void Map(
        WebApplication app, TacitService service, TacitOptions options, ReleaseCheck releases, Func<IPAddress?, bool> isLocal, HostNames names,
        Action? restart, ILogger logger, Action? shutdown = null)
    {
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                await next(context);
                return;
            }

            if (Refusal(context, isLocal(context.Connection.RemoteIpAddress), names) is { } refusal)
            {
                await Reply(new ApiFailure(refusal.Error, refusal.Message), refusal.Status).ExecuteAsync(context);
                return;
            }

            try
            {
                await next(context);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var failure = e switch
                {
                    TacitException refused => new ApiFailure(refused.Error, refused.Message),
                    IOException or UnauthorizedAccessException => new ApiFailure(TacitError.FileSystemFailed, e.Message),
                    _ => new ApiFailure(TacitError.InternalFailure, "The service failed; see its log."),
                };
                if (failure.Error == TacitError.InternalFailure)
                    logger.LogError(e, "{Method} {Path} failed", context.Request.Method, context.Request.Path);
                await Reply(failure, StatusOf(failure.Error)).ExecuteAsync(context);
            }
        });

        var api = app.MapGroup(Prefix).WithTags("tacit");
        var reads = service.Reads;
        var writes = service.Writes;

        api.MapGet("/status", () => Reply(service.Status())).Produces<TacitStatus>().Errors();
        // With no body, the models config.yaml holds; with a draft of one model, that model as the settings page has it.
        api.MapPost("/probe", async Task<IResult> (HttpContext context) =>
        {
            var hasBody = context.Request.ContentLength > 0 || context.Request.Headers.TransferEncoding.Count > 0;
            var draft = hasBody ? await Body<ModelDraft>(context) : null;
            var settings = draft is null ? SettingsLoader.Load(options) : SettingsEditor.WithDraft(options, draft);
            return Reply(new ProbeReply(await ModelProbe.RunAsync(settings, draft?.Role, options.Time, context.RequestAborted)));
        }).Accepts<ModelDraft>(isOptional: true, "application/json").Produces<ProbeReply>()
            .Errors(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict, StatusCodes.Status415UnsupportedMediaType);
        api.MapPost("/reindex", () =>
        {
            var (pages, transcripts) = service.Reindex();
            return Reply(new ReindexReply(pages, transcripts));
        }).Produces<ReindexReply>().Errors(StatusCodes.Status415UnsupportedMediaType);
        api.MapPost("/sync", async Task<IResult> (HttpContext context) =>
        {
            var body = await Body<SyncBody>(context);
            return Reply(new SyncReply(await service.SyncAsync(body.Repo, context.RequestAborted)));
        }).Accepts<SyncBody>("application/json").Produces<SyncReply>().Errors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType);
        api.MapPost("/raw/scan", async Task<IResult> (HttpContext context) =>
        {
            var body = await Body<ScanBody>(context);
            return Reply(await service.ScanAsync(body.DryRun, context.RequestAborted, body.Force, body.Rescan, body.Client));
        }).Accepts<ScanBody>("application/json").Produces<TranscriptScan>().Errors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType);
        api.MapPost("/raw/clear", async Task<IResult> (HttpContext context) =>
        {
            var body = await Body<ClearRawBody>(context);
            return Reply(await service.ClearRawAsync(body.Id, body.Client, context.RequestAborted));
        }).Accepts<ClearRawBody>("application/json").Produces<RawClearResult>()
            .Errors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status415UnsupportedMediaType);
        api.MapGet("/update-check", async (bool? refresh, HttpContext context) =>
            Reply(await releases.LatestAsync(refresh ?? false, context.RequestAborted)))
            .Produces<LatestRelease>().Errors(StatusCodes.Status502BadGateway);
        api.MapGet("/logs", () => Reply(new ServiceLogDays(Today(options), ServiceLogReader.Days(options.TacitHome))))
            .Produces<ServiceLogDays>().Errors();
        api.MapGet("/logs/{date}", (string date, int? after) =>
        {
            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                throw new TacitException(TacitError.RequestInvalid, $"\"{date}\" is not a date (YYYY-MM-DD).");
            var today = Today(options);
            var entries = ServiceLogReader.Read(options.TacitHome, day)
                ?? (day == today ? [] : throw new TacitException(TacitError.LogDateNotFound, $"There is no log for {date}."));
            return Reply(new ServiceLogDay(day, today, [.. entries.Skip(Math.Max(0, after ?? 0))], entries.Count));
        }).Produces<ServiceLogDay>().Errors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound);
        api.MapGet("/settings", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Reply(SettingsEditor.Read(options, service.RestartNeeded()));
        }).Produces<SettingsDocument>().Errors(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
        api.MapPut("/settings", async Task<IResult> (HttpContext context) =>
        {
            var body = await Body<SettingsBody>(context);
            return Reply(new SettingsSaved(SettingsEditor.Save(options, body.Hash, body.Changes), service.RestartNeeded()));
        }).Accepts<SettingsBody>("application/json").Produces<SettingsSaved>()
            .Errors(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict, StatusCodes.Status415UnsupportedMediaType);
        api.MapPost("/restart", (HttpContext context) =>
        {
            if (restart is null)
                throw new TacitException(TacitError.RequestInvalid, "This service cannot restart itself.");
            // An earlier failure no longer stands: clear it and drop any rolled-back generation back to the last applied one.
            service.BeginRestart();
            // Prevent keep-alive reuse against the listener that OnCompleted is about to stop.
            context.Response.Headers.Connection = "close";
            // After the answer has gone out: the restart stops the listener this request came in on.
            context.Response.OnCompleted(() =>
            {
                restart();
                return Task.CompletedTask;
            });
            return Reply(new RestartReply("Restarting with the saved settings."), StatusCodes.Status202Accepted);
        }).Produces<RestartReply>(StatusCodes.Status202Accepted).Errors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType);

        api.MapPost("/shutdown", (HttpContext context) =>
        {
            if (!isLocal(context.Connection.RemoteIpAddress))
                return Reply(new ApiFailure(TacitError.ApiSourceRefused, "Shutdown is only accepted from loopback on this machine."), StatusCodes.Status403Forbidden);
            if (shutdown is null)
                throw new TacitException(TacitError.RequestInvalid, "This service cannot shut itself down.");
            context.Response.Headers.Connection = "close";
            context.Response.OnCompleted(() =>
            {
                shutdown();
                return Task.CompletedTask;
            });
            return Reply(new ShutdownReply("Shutting down."), StatusCodes.Status202Accepted);
        }).Produces<ShutdownReply>(StatusCodes.Status202Accepted).Errors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType);

        api.MapGet("/persona", () => Reply(new PersonaReply(reads.Persona() ?? throw NotFound("persona.md is missing or not valid UTF-8."))))
            .Produces<PersonaReply>().Errors(StatusCodes.Status404NotFound);
        api.MapGet("/persona/{domain}", (string domain, string? client) =>
            Reply(reads.PersonaDomain(domain, client) ?? throw NotFound($"There is no domain {domain} in persona.md.")))
            .Produces<DomainRules>().Errors(StatusCodes.Status404NotFound);

        api.MapGet("/workstreams", () => Reply(new WorkstreamsReply(reads.Workstreams())))
            .Produces<WorkstreamsReply>().Errors();
        api.MapPost("/workstreams", async Task<IResult> (HttpContext context) =>
        {
            var body = await Body<WorkstreamBody>(context);
            return Written(await writes.NewWorkstreamAsync(
                new WorkstreamInput(body.Name ?? "", Summary: body.Summary, Background: body.Background, Conventions: body.Conventions, State: body.State, ConfirmNoSecret: body.ConfirmNoSecret),
                context.RequestAborted));
        }).Accepts<WorkstreamBody>("application/json").Writes();
        api.MapGet("/workstreams/{name}", (string name) => Reply(reads.Workstream(name) ?? throw NotFound($"There is no workstream {name}.")))
            .Produces<WorkstreamDocument>().Errors(StatusCodes.Status404NotFound);
        api.MapPut("/workstreams/{name}", async (string name, HttpContext context) =>
        {
            var body = await Body<WorkstreamBody>(context);
            return Written(await writes.UpdateWorkstreamAsync(
                new WorkstreamInput(name, body.Status, body.Summary, body.Background, body.Conventions, body.State, body.Log, body.ConfirmNoSecret),
                context.RequestAborted));
        }).Accepts<WorkstreamBody>("application/json").Writes();

        api.MapGet("/pages", (int? limit) =>
        {
            if (limit is <= 0)
                throw new TacitException(TacitError.RequestInvalid, "The limit must be at least 1.");
            return Reply(new PagesReply(reads.Pages(limit)));
        }).Produces<PagesReply>().Errors(StatusCodes.Status400BadRequest);
        api.MapPost("/pages/search", async Task<IResult> (HttpContext context) =>
        {
            var body = await Body<PageSearchBody>(context);
            var limit = body.Limit ?? service.TopK;
            if (ContextSearch.ValidateQuery(body.Query, limit) is { } problem)
                throw new TacitException(TacitError.RequestInvalid, problem);
            service.RequireModels();
            var answer = await service.Search.SearchPagesAsync(body.Query, limit, context.RequestAborted);
            return Reply(new PageSearchReply(answer.Items.Select(PageHit).ToList(), answer.TotalMatches, answer.Notes, answer.Render()));
        }).Accepts<PageSearchBody>("application/json").Produces<PageSearchReply>()
            .Errors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status503ServiceUnavailable);
        api.MapGet("/pages/{slug}", (string slug) => Reply(reads.Page(slug) ?? throw NotFound($"There is no page {slug}.")))
            .Produces<PageDocument>().Errors(StatusCodes.Status404NotFound);

        api.MapGet("/raw", (string? machine, string? client, string? month, string? cwd, string? since, string? until, int? limit) =>
        {
            if (limit is <= 0)
                throw new TacitException(TacitError.RequestInvalid, "The limit must be at least 1.");
            var (sessions, total) = reads.RawSessions(machine, client, month, limit, cwd, since, until);
            return Reply(new RawSessionsReply(sessions, total));
        }).Produces<RawSessionsReply>().Errors(StatusCodes.Status400BadRequest);
        api.MapPost("/raw/search", async Task<IResult> (HttpContext context) =>
        {
            var body = await Body<RawSearchBody>(context);
            var limit = body.Limit ?? service.TopK;
            if (ContextSearch.ValidateQuery(body.Query, limit) is { } problem)
                throw new TacitException(TacitError.RequestInvalid, problem);
            service.RequireModels();
            var searchOptions = new RawSearchOptions(body.Machine, body.Client, body.Cwd, body.Since, body.Until);
            var answer = await service.Search.SearchRawAsync(body.Query, limit, searchOptions, context.RequestAborted);
            return Reply(new RawSearchReply(answer.Items.Select(RawHit).ToList(), answer.TotalMatches, answer.Notes, answer.Render()));
        }).Accepts<RawSearchBody>("application/json").Produces<RawSearchReply>()
            .Errors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType, StatusCodes.Status503ServiceUnavailable);
        api.MapPost("/raw/find", async Task<IResult> (HttpContext context) =>
        {
            var body = await Body<RawFindBody>(context);
            var limit = body.Limit ?? ContextSearch.DefaultFindLimit;
            if (ContextSearch.ValidateQuery(body.Query, limit) is { } problem)
                throw new TacitException(TacitError.RequestInvalid, problem);
            var findOptions = new RawFindOptions(body.Machine, body.Client, body.Cwd, body.Since, body.Until, body.Any, body.Sort);
            var answer = service.Search.FindRaw(body.Query, limit, findOptions);
            return Reply(new RawSearchReply(answer.Items.Select(RawHit).ToList(), answer.TotalMatches, answer.Notes, answer.Render()));
        }).Accepts<RawFindBody>("application/json").Produces<RawSearchReply>()
            .Errors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType);
        api.MapPost("/raw/locate", async Task<IResult> (HttpContext context) =>
        {
            var body = await Body<RawLocateBody>(context);
            var limit = body.Limit ?? ContextSearch.DefaultFindLimit;
            if (ContextSearch.ValidateQuery(body.Query, limit) is { } problem)
                throw new TacitException(TacitError.RequestInvalid, problem);
            var answer = service.Search.LocateRaw(body.Id, body.Query, limit, body.Any, body.Sort);
            return Reply(new RawSearchReply(answer.Items.Select(RawHit).ToList(), answer.TotalMatches, answer.Notes, answer.Render()));
        }).Accepts<RawLocateBody>("application/json").Produces<RawSearchReply>()
            .Errors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status415UnsupportedMediaType);
        api.MapGet("/raw/lines", (string id, int? from, int? to, int? limit, int? tail, int? around, bool? foldTools) =>
            Reply(reads.Raw(id, from, limit, to, tail, around, foldTools ?? false) ?? throw NotFound($"There is no transcript {id}.")))
            .Produces<RawLines>().Errors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
        api.MapGet("/raw/outline", (string id) =>
            Reply(reads.RawOutline(id) ?? throw NotFound($"There is no transcript {id}.")))
            .Produces<RawOutline>().Errors(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        api.MapGet("/graph", () => Reply(reads.Graph()))
            .Produces<ContextGraph>().Errors();

        app.MapOpenApi(Prefix + "/openapi.json");
    }

    private static PageSearchHit PageHit(PageSearchItem item) => new(
        item.Slug, item.Path, item.LineFrom, item.LineTo, item.Title, item.Summary, item.Updated, item.Match, item.Links, item.Probability);

    private static RawSearchHit RawHit(RawSearchItem item) => new(
        item.Source, item.LineFrom, item.LineTo, item.Date, item.Project, item.Title, item.Match, item.Probability, item.SessionHits, item.ShortId, item.MatchedTool, item.SecondaryRange);

    private static DateOnly Today(TacitOptions options) => DateOnly.FromDateTime(options.Time.GetLocalNow().DateTime);

    private static TacitException NotFound(string message) => new(TacitError.ContextNotFound, message);

    /// <summary>A write answers with its result: 200 written, 422 refused.</summary>
    private static IResult Written(WriteResult result) => Reply(result, result.Status switch
    {
        WriteStatus.Written => StatusCodes.Status200OK,
        _ => StatusCodes.Status422UnprocessableEntity,
    });

    private static RouteHandlerBuilder Writes(this RouteHandlerBuilder builder) =>
        builder.Produces<WriteResult>()
            .Produces<WriteResult>(StatusCodes.Status422UnprocessableEntity)
            .Errors(StatusCodes.Status400BadRequest, StatusCodes.Status415UnsupportedMediaType);

    private static RouteHandlerBuilder Errors(this RouteHandlerBuilder builder, params int[] statuses)
    {
        foreach (var status in statuses.Append(StatusCodes.Status403Forbidden).Append(StatusCodes.Status500InternalServerError))
            builder.Produces<ApiFailure>(status);
        return builder;
    }

    internal static IResult Reply<T>(T value, int statusCode = StatusCodes.Status200OK) =>
        Results.Text(JsonSerializer.Serialize(value, Json.For<T>()), "application/json; charset=utf-8", statusCode: statusCode);

    private static async Task<T> Body<T>(HttpContext context) where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync(context.Request.Body, Json.For<T>(), context.RequestAborted) ?? throw new JsonException();
        }
        catch (JsonException e)
        {
            var field = e.Path?.TrimStart('$').TrimStart('.');
            throw new TacitException(TacitError.RequestInvalid, string.IsNullOrEmpty(field) ? "The request body is not valid JSON for this call." : $"The request body's {field} is not valid.");
        }
    }

    internal static (TacitError Error, string Message, int Status)? Refusal(HttpContext context, bool local, HostNames names)
    {
        if (context.Request.Headers.TryGetValue("Origin", out var origin)
            && !string.Equals(origin.ToString(), $"{context.Request.Scheme}://{context.Request.Headers.Host}", StringComparison.OrdinalIgnoreCase))
            return (TacitError.ApiOriginRefused, "Requests from another origin are refused.", StatusCodes.Status403Forbidden);
        var host = context.Request.Headers.Host.ToString();
        if (local && !LoopbackHost.IsMatch(host))
            return (TacitError.ApiHostRefused, "A local request must name 127.0.0.1, localhost or [::1] as its host.", StatusCodes.Status403Forbidden);
        if (!local && !names.Allows(HostName(host), context.Connection.LocalIpAddress))
            return (TacitError.ApiHostRefused,
                "A request from another device must name this machine: its IP address, its name (with .local or a .ts.net name after it), or an entry in server.allowedHosts.",
                StatusCodes.Status403Forbidden);
        var method = context.Request.Method;
        if ((HttpMethods.IsPost(method) || HttpMethods.IsPut(method))
            && context.Request.ContentType?.Split(';')[0].Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase) != true)
            return (TacitError.ApiContentTypeRefused, "Writes must send application/json.", StatusCodes.Status415UnsupportedMediaType);
        return null;
    }

    // The Host header without its port; an IPv6 literal without its brackets.
    private static string HostName(string host) =>
        !host.StartsWith('[') ? host.Split(':')[0]
            : host.IndexOf(']', StringComparison.Ordinal) is > 0 and var end ? host[1..end] : "";

    private static int StatusOf(TacitError error) => error switch
    {
        TacitError.GitFailed or TacitError.FileSystemFailed or TacitError.InternalFailure => StatusCodes.Status500InternalServerError,
        TacitError.RequestInvalid or TacitError.ConfigInvalid => StatusCodes.Status400BadRequest,
        TacitError.ApiSourceRefused or TacitError.SettingNotEditable => StatusCodes.Status403Forbidden,
        TacitError.ModelsNotConfigured => StatusCodes.Status503ServiceUnavailable,
        TacitError.LogDateNotFound or TacitError.ContextNotFound => StatusCodes.Status404NotFound,
        TacitError.UpdateCheckUnreachable or TacitError.UpdateCheckRefused or TacitError.UpdateCheckUnrecognized => StatusCodes.Status502BadGateway,
        _ => StatusCodes.Status409Conflict,
    };
}
