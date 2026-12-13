using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace TacitContext.Core.Models;

/// <summary>
/// Calls a model with up to two short retries when it fails fast: a refused connection, HTTP 429 or a 5xx answer. An
/// attempt that times out is not retried, so a model that does not answer costs a call one timeout, not three. A failed
/// call is logged and answers null; the next call tries again, since a model that fails now may answer a moment later.
/// </summary>
internal sealed class ModelClient(HttpClient http, TimeProvider time, ILogger logger)
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestRetryAfter = TimeSpan.FromSeconds(5);

    public async Task<T?> SendAsync<T>(
        ModelRole role,
        TimeSpan attemptTimeout,
        Func<HttpRequestMessage> build,
        Func<HttpResponseMessage, CancellationToken, Task<T?>> read,
        CancellationToken cancellationToken) where T : class
    {
        for (var attempt = 1; ; attempt++)
        {
            var outcome = await AttemptAsync(build, read, attemptTimeout, cancellationToken);
            if (outcome.Value is { } value)
                return value;
            // A model that asks for a long wait is busy for longer than a caller should hold on.
            var pause = outcome.RetryAfter ?? Pause;
            if (!outcome.Retry || attempt == MaxAttempts || pause > LongestRetryAfter)
                break;
            await Task.Delay(pause, time, cancellationToken);
        }

        Unusable(role, "did not answer");
        return null;
    }

    /// <summary>Logs that a call goes on without the model, and why.</summary>
    public void Unusable(ModelRole role, string why) =>
        logger.LogWarning("The {Role} model {Why}; this call goes on without it", ModelRoles.Name(role), why);

    private async Task<(T? Value, bool Retry, TimeSpan? RetryAfter)> AttemptAsync<T>(
        Func<HttpRequestMessage> build,
        Func<HttpResponseMessage, CancellationToken, Task<T?>> read,
        TimeSpan limit,
        CancellationToken cancellationToken) where T : class
    {
        // The timer cancels this attempt alone; cancellation from the caller reaches the request through cancellationToken.
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var timer = time.CreateTimer(_ => attempt.Cancel(), null, limit, Timeout.InfiniteTimeSpan);
        try
        {
            using var request = build();
            using var response = await http.SendAsync(request, attempt.Token);
            var code = (int)response.StatusCode;
            if (code == 429)
                return (null, true, RetryAfter(response.Headers.RetryAfter));
            if (code >= 500)
                return (null, true, null);
            if (!response.IsSuccessStatusCode)
                return (null, false, null);
            return (await read(response, attempt.Token), false, null);
        }
        catch (HttpRequestException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, true, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The attempt timed out.
            return (null, false, null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException
                                      && !cancellationToken.IsCancellationRequested)
        {
            return (null, false, null);
        }
    }

    private TimeSpan? RetryAfter(RetryConditionHeaderValue? value)
    {
        if (value?.Delta is { } delta)
            return delta;
        if (value?.Date is { } date)
        {
            var wait = date - time.GetUtcNow();
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
        return null;
    }
}

internal static class ModelRequest
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = CoreJson.Default };

    public static HttpRequestMessage Post<T>(ModelConfig config, T body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, config.Url) { Content = JsonContent.Create(body, Json.For<T>()) };
        if (config.ApiKey is { } key)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Value);
        return request;
    }
}

internal sealed record CloudflareEnvelope<T>(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("result")] T? Result) where T : class
{
    public T? Answer => Success ? Result : null;
}
