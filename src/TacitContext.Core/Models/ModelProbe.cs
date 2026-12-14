using System.Net;
using System.Text;
using System.Text.Json;

namespace TacitContext.Core.Models;

internal sealed class ModelProbe
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    public const int BodyLimit = 500;

    private const string Replacement = "***";

    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly IReadOnlyList<string> _secrets;

    private ModelProbe(HttpClient http, TimeProvider time, IReadOnlyList<string> secrets)
    {
        _http = http;
        _time = time;
        _secrets = secrets;
    }

    /// <summary>Probes the auxiliary models: the embedding model, then the decision model, or only the one named.</summary>
    public static async Task<IReadOnlyList<ProbeResult>> RunAsync(
        Settings.TacitSettings settings, ModelRole? only, TimeProvider time, CancellationToken cancellationToken)
    {
        using var httpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var probe = new ModelProbe(httpClient, time,
            new[] { settings.Embedding?.ApiKey, settings.Decision?.ApiKey }.OfType<SecretValue>().Select(secret => secret.Value).ToList());
        var results = new List<ProbeResult>();
        if (only is null or ModelRole.Embedding)
            results.Add(settings.Embedding is { } embedding
                ? await EmbeddingModel.ProbeAsync(probe, embedding, cancellationToken)
                : NotConfigured(ModelRole.Embedding));
        if (only is null or ModelRole.Decision)
            results.Add(settings.Decision is { } decision
                ? await SystemOneDecisionModel.ProbeAsync(probe, decision, cancellationToken)
                : NotConfigured(ModelRole.Decision));
        return results;
    }

    private static ProbeResult NotConfigured(ModelRole role) => new(role, null, ProbeOutcome.NotConfigured, null, null, null, TimeSpan.Zero);

    public async Task<ProbeResult> SendAsync<T>(
        ModelRole role,
        string model,
        Func<HttpRequestMessage> build,
        Func<HttpResponseMessage, CancellationToken, Task<T?>> read,
        CancellationToken cancellationToken) where T : class
    {
        var started = _time.GetUtcNow();
        // The timer ends this attempt alone; cancellation from the caller reaches the request through cancellationToken.
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var timer = _time.CreateTimer(_ => attempt.Cancel(), null, Limit, Timeout.InfiniteTimeSpan);
        try
        {
            using var request = build();
            using var response = await _http.SendAsync(request, attempt.Token);
            var status = (int)response.StatusCode;
            var body = await response.Content.ReadAsStringAsync(attempt.Token);
            if (!response.IsSuccessStatusCode)
                return Failed(role, model, ProbeFailure.HttpStatus, status, body, started);

            var answer = await ReadAnswerAsync(read, response.StatusCode, body, attempt.Token);
            return answer is null
                ? Failed(role, model, ProbeFailure.WrongFormat, status, body, started)
                : new ProbeResult(role, model, ProbeOutcome.Succeeded, null, status, null, Elapsed(started));
        }
        catch (HttpRequestException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult(role, model, ProbeOutcome.Failed, ProbeFailure.Network, null, null, Elapsed(started));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The timer ended the attempt; the caller's own cancellation is not a result.
            return new ProbeResult(role, model, ProbeOutcome.Failed, ProbeFailure.Timeout, null, null, Elapsed(started));
        }
    }

    private static async Task<T?> ReadAnswerAsync<T>(
        Func<HttpResponseMessage, CancellationToken, Task<T?>> read, HttpStatusCode status, string body, CancellationToken cancellationToken)
        where T : class
    {
        using var reply = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        try
        {
            return await read(reply, cancellationToken);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private ProbeResult Failed(ModelRole role, string model, ProbeFailure failure, int status, string body, DateTimeOffset started) =>
        new(role, model, ProbeOutcome.Failed, failure, status, Preview(body), Elapsed(started));

    private string Preview(string body)
    {
        foreach (var secret in _secrets)
            body = body.Replace(secret, Replacement, StringComparison.Ordinal);
        return string.Concat(body.EnumerateRunes().Take(BodyLimit).Select(rune => rune.ToString()));
    }

    private TimeSpan Elapsed(DateTimeOffset started) => _time.GetUtcNow() - started;
}

internal static class ProbeInputs
{
    public const string Sentence = "This is a connection check for the embedding model.";

    public const string DecisionState = "Statement: the sky is blue on a clear day.";

    public const string DecisionInstructions = "Choose the option that says whether the statement is true.";

    public static readonly IReadOnlyDictionary<string, string> DecisionOptions = new Dictionary<string, string>
    {
        ["yes"] = "The statement is true.",
        ["no"] = "The statement is false.",
    };
}
