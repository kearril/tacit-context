using System.Net;
using System.Text.RegularExpressions;

namespace TacitContext.Core.Updates;

/// <summary>
/// Finds the latest stable release from where GitHub's latest-release page redirects: that page is not subject to the REST
/// API's 60 requests an hour per address. The last success is kept for every caller of the service.
/// </summary>
internal sealed partial class ReleaseCheck(Uri address, TimeProvider time) : IDisposable
{
    public static readonly Uri GitHubLatest = new("https://github.com/kearril/tacit-context/releases/latest");

    private const string TagPrefix = "https://github.com/kearril/tacit-context/releases/tag/";

    public static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(5);

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    // The redirect is read, not followed. The default handler takes the system proxy (HTTPS_PROXY and the like).
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    private LatestRelease? _last;

    /// <summary>
    /// The cached release while it is fresh; otherwise asks GitHub. When asking fails, the last success is answered unless
    /// <paramref name="refresh"/> asks for GitHub's answer only; the cache is changed by successes only.
    /// </summary>
    public async Task<LatestRelease> LatestAsync(bool refresh, CancellationToken cancellationToken)
    {
        var last = Volatile.Read(ref _last);
        if (!refresh && last is not null && time.GetUtcNow() - last.CheckedAt < CacheLifetime)
            return last;
        try
        {
            var fetched = await FetchAsync(cancellationToken);
            Volatile.Write(ref _last, fetched);
            return fetched;
        }
        catch (TacitException) when (!refresh && last is not null)
        {
            return last;
        }
    }

    private async Task<LatestRelease> FetchAsync(CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var request = new HttpRequestMessage(HttpMethod.Head, address);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, linked.Token);
        }
        // A proxy refusal, a TLS failure and a DNS failure all land here; the innermost exception names which, where the
        // outer one may only say "see inner exception".
        catch (HttpRequestException e)
        {
            throw new TacitException(TacitError.UpdateCheckUnreachable, $"Could not reach GitHub to check for updates: {e.GetBaseException().Message}", e);
        }
        catch (OperationCanceledException e) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TacitException(
                TacitError.UpdateCheckUnreachable, "Could not reach GitHub to check for updates: no answer within 10 seconds.", e);
        }

        using (response)
        {
            if (response.StatusCode != HttpStatusCode.Found)
                throw new TacitException(TacitError.UpdateCheckRefused, $"GitHub refused the update check (HTTP {(int)response.StatusCode}); access may be limited. Try again later.");
            return ReleaseAt(response.Headers.Location)
                ?? throw new TacitException(TacitError.UpdateCheckUnrecognized, "The latest version could not be recognized in GitHub's answer.");
        }
    }

    private LatestRelease? ReleaseAt(Uri? location)
    {
        if (location is null || !location.IsAbsoluteUri)
            return null;
        var url = location.AbsoluteUri;
        if (!url.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var tag = Uri.UnescapeDataString(url[TagPrefix.Length..]);
        if (!Semver().IsMatch(tag))
            return null;
        return new LatestRelease(tag.StartsWith('v') ? tag[1..] : tag, url, time.GetUtcNow());
    }

    public void Dispose() => _http.Dispose();

    // Every version this accepts also parses in the web interface, which compares it with the running one.
    [GeneratedRegex(@"^v?\d+\.\d+\.\d+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z.-]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Semver();
}
