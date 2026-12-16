using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using TacitContext.Host.Api;

namespace TacitContext.Host;

/// <summary>
/// Serves the built web interface under /ui: its files as they are, and index.html for any other path, which the page
/// routes itself. Only GET and HEAD are answered; the same host checks as the API apply.
/// </summary>
internal static class WebInterface
{
    private const string Prefix = "/ui";
    private const string EntryFile = "index.html";
    private const string HashedFolder = "assets";
    private const string NoStore = "no-store";
    private const string NoCache = "no-cache";
    private const string LongLived = "public, max-age=31536000, immutable";

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static void Map(WebApplication app, string webRoot, Func<IPAddress?, bool> isLocal, HostNames names)
    {
        var root = Path.GetFullPath(webRoot).TrimEnd(Path.DirectorySeparatorChar);
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "";
            var isRoot = path == "/";
            var underPrefix = path.Equals(Prefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Prefix + "/", StringComparison.OrdinalIgnoreCase);
            if (context.Request.Method is not ("GET" or "HEAD") || !(isRoot || underPrefix))
            {
                await next(context);
                return;
            }

            if (TacitApi.Refusal(context, isLocal(context.Connection.RemoteIpAddress), names) is { } refusal)
            {
                await Results.Text(refusal.Message, "text/plain; charset=utf-8", statusCode: refusal.Status).ExecuteAsync(context);
                return;
            }
            if (isRoot)
            {
                context.Response.Redirect(Prefix + "/");
                return;
            }
            if (!File.Exists(Path.Combine(root, EntryFile)))
            {
                await Results.Text($"The web interface is not built: the web folder beside the executable has no {EntryFile}. Build it with `bun run build` in web/, or publish the CLI project.",
                    "text/plain; charset=utf-8", statusCode: StatusCodes.Status404NotFound).ExecuteAsync(context);
                return;
            }

            var segments = path.Length <= Prefix.Length + 1
                ? []
                : path[(Prefix.Length + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (!segments.All(IsPlainSegment))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (segments.Length > 0 && FileWithin(root, segments) is { } file)
            {
                var entry = string.Equals(file, Path.Combine(root, EntryFile), StringComparison.OrdinalIgnoreCase);
                await Serve(context, file, entry ? NoStore : IsHashed(segments) ? LongLived : NoCache);
                return;
            }
            // A missing file with an extension outside known SPA route prefixes is a 404, so a missing script is not answered with the page.
            if (segments.Length > 0 && !IsSpaRoute(segments) && Path.HasExtension(segments[^1]))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await Serve(context, Path.Combine(root, EntryFile), NoStore);
        });
    }

    private static bool IsSpaRoute(string[] segments) =>
        segments[0].ToLowerInvariant() is "raw" or "pages" or "workstreams" or "persona" or "settings";

    private static bool IsPlainSegment(string segment) =>
        segment is not ("." or "..") && !segment.Contains('\\') && !segment.Contains('/') && !segment.Contains(':') && !segment.Contains('\0');

    private static bool IsHashed(string[] segments) =>
        segments.Length > 1 && string.Equals(segments[0], HashedFolder, StringComparison.OrdinalIgnoreCase);

    private static string? FileWithin(string root, string[] segments)
    {
        var full = Path.GetFullPath(Path.Combine([root, .. segments]));
        // The separator in the check stops a sibling folder whose name starts with the root's from passing.
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;
        return File.Exists(full) ? full : null;
    }

    private static Task Serve(HttpContext context, string file, string cacheControl)
    {
        context.Response.Headers.CacheControl = cacheControl;
        var contentType = ContentTypes.TryGetContentType(file, out var type) ? type : "application/octet-stream";
        return Results.File(file, contentType).ExecuteAsync(context);
    }
}
