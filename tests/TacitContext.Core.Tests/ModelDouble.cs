using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace TacitContext.Core.Tests;

/// <summary>
/// The two models on 127.0.0.1, answering from what each test sets: <c>/v1/embeddings</c> and <c>/v1/systemone</c>.
/// A model that is down answers <see cref="DownStatus"/> at once; that is a client error, which the service does not
/// retry, so tests that are not about retries never wait. Scripted replies answer the next embedding requests, in
/// order, before the model answers as set.
/// </summary>
internal sealed class ModelDouble : IDisposable
{
    /// <summary>What a model that is down answers: a client error, which is not retried.</summary>
    public const int DownStatus = 404;

    private readonly WebApplication _app;
    private readonly CancellationTokenSource _closing = new();
    private readonly ConcurrentQueue<ModelReply> _embeddingScript = new();
    private int _embeddingCalls;

    public ModelDouble()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        _app = builder.Build();
        _app.MapPost("/v1/embeddings", EmbeddingsAsync);
        _app.MapPost("/v1/systemone", DecideAsync);
        _app.StartAsync().GetAwaiter().GetResult();
        var root = new Uri(_app.Urls.Single());
        EmbeddingUrl = new Uri(root, "/v1/embeddings");
        DecisionUrl = new Uri(root, "/v1/systemone");
    }

    /// <summary>The full URL the embedding model answers at; what configuration writes as <c>url</c>.</summary>
    public Uri EmbeddingUrl { get; }

    /// <summary>The full URL the decision model answers at.</summary>
    public Uri DecisionUrl { get; }

    public bool EmbeddingDown { get; set; }

    public bool DecisionDown { get; set; }

    /// <summary>The vector for a text; by default a bag of its character pairs, so similar wording is near.</summary>
    public Func<string, float[]> Embed { get; set; } = BagOfPairs;

    public int EmbeddingCalls => Volatile.Read(ref _embeddingCalls);

    /// <summary>The Authorization header of the last request either model answered, or null without one.</summary>
    public string? LastAuthorization { get; private set; }

    /// <summary>Probabilities for a choice question, given the state and the options by key; by default the last option, "none", certain.</summary>
    public Func<string, IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, double>> Choose { get; set; } =
        (_, options) => options.Keys.ToDictionary(key => key, key => key == options.Keys.Last() ? 1.0 : 0.0);

    /// <summary>Replies to the next embedding requests, in order, before the model answers as set.</summary>
    public void ScriptEmbedding(params ModelReply[] replies)
    {
        foreach (var reply in replies)
            _embeddingScript.Enqueue(reply);
    }

    public void Dispose()
    {
        _closing.Cancel();
        _app.StopAsync().GetAwaiter().GetResult();
        _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _closing.Dispose();
    }

    public static float[] BagOfPairs(string text)
    {
        var vector = new float[64];
        for (var i = 0; i + 1 < text.Length; i++)
            vector[(int)((uint)HashCode.Combine(text[i], text[i + 1]) % 64)] += 1;
        var length = MathF.Sqrt(vector.Sum(value => value * value));
        return length == 0 ? [1, .. new float[63]] : vector.Select(value => value / length).ToArray();
    }

    private async Task<IResult> EmbeddingsAsync(HttpRequest request)
    {
        Interlocked.Increment(ref _embeddingCalls);
        LastAuthorization = request.Headers.Authorization.FirstOrDefault();
        var body = (await JsonNode.ParseAsync(request.Body))!.AsObject();
        if (_embeddingScript.TryDequeue(out var reply))
            return await reply.ServeAsync(request.HttpContext, _closing.Token);
        if (EmbeddingDown)
            return Results.StatusCode(DownStatus);
        var inputs = body["input"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
        var data = new JsonArray();
        for (var i = 0; i < inputs.Count; i++)
            data.Add(new JsonObject { ["index"] = i, ["embedding"] = new JsonArray(Embed(inputs[i]).Select(value => (JsonNode)value).ToArray()) });
        return Results.Json(new JsonObject { ["data"] = data });
    }

    private async Task<IResult> DecideAsync(HttpRequest request)
    {
        LastAuthorization = request.Headers.Authorization.FirstOrDefault();
        var body = (await JsonNode.ParseAsync(request.Body))!.AsObject();
        if (DecisionDown)
            return Results.StatusCode(DownStatus);
        var answers = new JsonObject();
        foreach (var (id, node) in body["questions"]!.AsObject())
        {
            var options = node!["criteria"]!.AsObject().ToDictionary(option => option.Key, option => option.Value!.GetValue<string>());
            var probabilities = new JsonObject();
            foreach (var (key, probability) in Choose(body["state"]!.GetValue<string>(), options))
                probabilities[key] = probability;
            answers[id] = new JsonObject { ["type"] = "choice", ["probabilities"] = probabilities };
        }
        return Results.Json(new JsonObject { ["model"] = "double-decision", ["answers"] = answers });
    }
}

/// <summary>One scripted answer of a model: a status, with an optional <c>Retry-After</c> in seconds; or a hang, which ends only when the client gives up.</summary>
internal sealed class ModelReply
{
    private readonly Func<HttpContext, CancellationToken, Task<IResult>> _serve;

    private ModelReply(Func<HttpContext, CancellationToken, Task<IResult>> serve) => _serve = serve;

    public static ModelReply Status(int code, int? retryAfterSeconds = null) => new((http, _) =>
    {
        if (retryAfterSeconds is { } seconds)
            http.Response.Headers["Retry-After"] = seconds.ToString(CultureInfo.InvariantCulture);
        return Task.FromResult(Results.StatusCode(code));
    });

    public static ModelReply Hang() => new(async (http, closing) =>
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, closing);
        try
        {
            await Task.Delay(Timeout.Infinite, linked.Token);
        }
        catch (OperationCanceledException)
        {
            // The client gave up or the double is closing.
        }
        return Results.Empty;
    });

    internal Task<IResult> ServeAsync(HttpContext http, CancellationToken closing) => _serve(http, closing);
}
