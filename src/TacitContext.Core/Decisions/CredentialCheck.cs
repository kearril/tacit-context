using System.Text.RegularExpressions;

namespace TacitContext.Core.Decisions;

internal sealed record WrittenText(string Where, string Text);

// Local regex checks only so candidate text never leaves the machine.
internal static partial class CredentialCheck
{
    private const int ShownLength = 6;

    // Distinct token/key formats safe to flag in `tacit check` without noisy false positives on ordinary technical notes.
    private static readonly (string Kind, Regex Pattern)[] HighConfidencePatterns =
    [
        ("API key", ApiKey()),
        ("GitHub token", GitHubToken()),
        ("AWS access key", AwsKey()),
        ("service token", ServiceToken()),
        ("JWT", Jwt()),
        ("private key", PrivateKey()),
        ("credentials in a URL", UrlCredentials()),
        ("bearer token", Bearer()),
    ];

    private static readonly (string Kind, Regex Pattern)[] Patterns =
    [
        .. HighConfidencePatterns,
        ("password", Password()),
        ("assigned secret", AssignedSecret()),
        ("long base64 value", Base64()),
    ];

    internal static List<string> Find(IReadOnlyList<WrittenText> texts)
    {
        var found = new List<string>();
        foreach (var text in texts)
        {
            foreach (var finding in Scan(text.Text, Patterns,
                (kind, value) => $"Possible {kind} in {text.Where}: {Mask(value)}",
                kind => $"Credential check timed out on {text.Where} ({kind}); review the text or pass --confirm-no-secret."))
            {
                if (!found.Contains(finding))
                    found.Add(finding);
            }
        }

        return found;
    }

    internal static List<string> FindHighConfidence(string text)
    {
        var found = new List<string>();
        foreach (var finding in Scan(text, HighConfidencePatterns,
            (kind, value) => $"possible {kind}: {Mask(value)}",
            kind => $"credential check timed out ({kind}); review the file."))
        {
            if (!found.Contains(finding))
                found.Add(finding);
        }

        return found;
    }

    internal static List<string> Scan(
        string text,
        (string Kind, Regex Pattern)[] patterns,
        Func<string, string, string> onMatch,
        Func<string, string> onTimeout)
    {
        var results = new List<string>();
        var covered = new List<(int Start, int End)>();
        foreach (var (kind, pattern) in patterns)
        {
            try
            {
                foreach (Match match in pattern.Matches(text))
                {
                    var end = match.Index + match.Length;
                    if (covered.Any(span => match.Index < span.End && span.Start < end))
                        continue;
                    covered.Add((match.Index, end));
                    results.Add(onMatch(kind, match.Value));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                results.Add(onTimeout(kind));
            }
        }

        return results;
    }

    private static string Mask(string fragment) =>
        $"{fragment[..Math.Min(ShownLength, fragment.Length)]}… ({fragment.Length} characters)";

    [GeneratedRegex(@"\bsk-[A-Za-z0-9_-]{20,}")]
    private static partial Regex ApiKey();

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,})")]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")]
    private static partial Regex AwsKey();

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----")]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"\b(?:xox[abprs]-[A-Za-z0-9-]{10,}|glpat-[A-Za-z0-9_-]{20,}|AIza[A-Za-z0-9_-]{35}|LTAI[A-Za-z0-9]{12,}|SG\.[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}|dckr_pat_[A-Za-z0-9_-]{20,}|secret_[A-Za-z0-9]{30,}|[rs]k_live_[A-Za-z0-9]{20,})")]
    private static partial Regex ServiceToken();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"\b[A-Za-z][A-Za-z0-9+.-]*://[^\s:/@]+:(?![<{$%*])[^\s/@]+@")]
    private static partial Regex UrlCredentials();

    [GeneratedRegex(@"(?i)\bbearer[\s:：]+(?![<{$%*])(?=[A-Za-z0-9._~+/=-]*\d)[A-Za-z0-9._~+/=-]{8,}")]
    private static partial Regex Bearer();

    [GeneratedRegex(@"(?i)\b(?:password|passwd|pwd)\s*=\s*['""]?(?![<{$%*])[^\s'""]+")]
    private static partial Regex Password();

    [GeneratedRegex(@"(?<![A-Za-z0-9_.-])(?:[A-Za-z0-9]+[_.-])*(?:[A-Za-z0-9]*[a-z](?=[A-Z]))?(?i:password|passwd|pass|pwd|token|secret|api[_-]?key|access[_-]?key|session)['""]?\s*[=:：]\s*['""]?(?![<{$%*]|(?i:x{4}|your))(?=[^\s'""`;,，。]*\d)[^\s'""`;,，。]{6,}", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex AssignedSecret();

    [GeneratedRegex(@"(?<![A-Za-z0-9+/_-])(?=(?:[A-Za-z0-9+/_-]*[A-Z]){3})(?=(?:[A-Za-z0-9+/_-]*[a-z]){3})(?=(?:[A-Za-z0-9+/_-]*[0-9]){3})[A-Za-z0-9+/_-]{40,}={0,2}")]
    private static partial Regex Base64();
}
