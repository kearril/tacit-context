namespace TacitContext.Core;

internal sealed record LatestRelease(string LatestVersion, string ReleaseUrl, DateTimeOffset CheckedAt);
