using System.Net;
using System.Text;
using System.Text.Json;
using TacitContext.Core;
using TacitContext.Host.Api;

namespace TacitContext.Cli;

/// <summary>An answer of the running service: its JSON as sent, and the HTTP status.</summary>
internal sealed record ServiceReply(HttpStatusCode Status, string Json)
{
    public T Read<T>() => ServiceClient.Parse<T>(Json) ?? throw new ServiceException($"The service answered with JSON this tacit does not read: {Json}");
}

/// <summary>
/// Calls the HTTP API of `tacit serve` on 127.0.0.1. The port is read from config.yaml at the first call, so a command
/// checks its own arguments before a broken config can answer for them.
/// </summary>
internal sealed class ServiceClient(Func<int> readPort) : IDisposable
{
    /// <summary>How long a read waits; a write or a sync waits for the models and the remote, as long as they take.</summary>
    public static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(30);

    private HttpClient? _http;
    private int _port;

    private HttpClient Http
    {
        get
        {
            if (_http is null)
            {
                _port = readPort();
                _http = new HttpClient(new SocketsHttpHandler
                {
                    ConnectTimeout = TimeSpan.FromSeconds(5),
                    // Loopback never needs a proxy; skipping default proxy lookup avoids Windows registry/WinINet startup cost.
                    UseProxy = false,
                })
                {
                    BaseAddress = new Uri($"http://127.0.0.1:{_port}/api/"),
                    Timeout = Timeout.InfiniteTimeSpan,
                };
            }
            return _http;
        }
    }

    public Task<ServiceReply> GetAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, path), cancellationToken, ReadLimit);

    public Task<ServiceReply> SendAsync<T>(HttpMethod method, string path, T body, CancellationToken cancellationToken) =>
        SendAsync(new HttpRequestMessage(method, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, TacitApi.Json.For<T>()), Encoding.UTF8, "application/json"),
        }, cancellationToken);

    /// <summary>A POST that sends nothing: the API still takes only JSON.</summary>
    public Task<ServiceReply> PostAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }, cancellationToken);

    /// <summary>
    /// The service's answer. An <see cref="ApiFailure"/> is thrown as a <see cref="ServiceException"/>; a write's own
    /// result, written or not, is returned whatever its status.
    /// </summary>
    private async Task<ServiceReply> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken, TimeSpan? limit = null)
    {
        using (request)
        {
            var http = Http;
            var port = _port;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (limit is { } wait)
                deadline.CancelAfter(wait);
            string text;
            HttpStatusCode status;
            try
            {
                using var response = await http.SendAsync(request, deadline.Token);
                status = response.StatusCode;
                text = await response.Content.ReadAsStringAsync(deadline.Token);
            }
            catch (HttpRequestException)
            {
                throw new ServiceException($"tacit serve is not running on 127.0.0.1:{port}. Start it with `tacit serve`.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ServiceException($"Port {port} took a connection but did not answer within {limit?.TotalSeconds:0} seconds.");
            }

            using var doc = TryDocument(text);
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root)
                throw new ServiceException($"Port {port} answered, but not as tacit serve (HTTP {(int)status}).");
            if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null && Parse<ApiFailure>(text) is { } failure)
                throw new ServiceException(failure.Message);
            if (!IsSuccess(status) && (!root.TryGetProperty("status", out var replyStatus) || replyStatus.ValueKind == JsonValueKind.Null))
                throw new ServiceException($"Port {port} answered, but not as tacit serve (HTTP {(int)status}).");
            return new ServiceReply(status, text);
        }
    }

    private static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;

    private static JsonDocument? TryDocument(string text)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static T? Parse<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, TacitApi.Json.For<T>());
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public void Dispose() => _http?.Dispose();
}

/// <summary>The service is not there, or refused the call; the message says which, for the user.</summary>
internal sealed class ServiceException(string message) : Exception(message);
