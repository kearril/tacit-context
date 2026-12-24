using System.Text.RegularExpressions;

namespace TacitContext.Core.Transcripts;

/// <summary>
/// Masks credentials before a transcript reaches the raw repository. There is deliberately no generic long-base64 rule:
/// it would also mask commit hashes, long paths and ordinary IDs.
/// </summary>
internal static partial class Redaction
{
    public const string Mask = "[REDACTED]";

    public static string Apply(string text, ref int count) => Apply(text, ref count, Assignment());

    internal static string Apply(string text, ref int count, Regex assignmentPattern)
    {
        var hits = 0;
        try
        {
            text = PemKey().Replace(text, _ => Hit(ref hits, Mask));
            text = AuthHeader().Replace(text, match => Hit(ref hits, match.Groups["keep"].Value + Mask));
            text = UrlCredentials().Replace(text, match => Hit(ref hits, match.Groups[1].Value + Mask + "@"));
            text = Jwt().Replace(text, _ => Hit(ref hits, Mask));
            text = KeyPrefix().Replace(text, _ => Hit(ref hits, Mask));
            text = assignmentPattern.Replace(text, match => Hit(ref hits, match.Groups["head"].Value + Mask));
        }
        catch (RegexMatchTimeoutException)
        {
            count += hits + 1;
            return Mask;
        }

        count += hits;
        return text;
    }

    private static string Hit(ref int hits, string replacement)
    {
        hits++;
        return replacement;
    }

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY-----|$)")]
    private static partial Regex PemKey();

    // An Authorization header in any case, or a capitalized scheme with a long token, so prose such as "Use Bearer
    // authentication" or "a basic understanding" stays.
    [GeneratedRegex(@"(?<keep>(?i:\bAuthorization\s*:\s*(?:Bearer|Basic|Token)\s+))[A-Za-z0-9._~+/=-]{8,}|(?<keep>\b(?:Bearer|Basic) +)[A-Za-z0-9._~+/=-]{20,}")]
    private static partial Regex AuthHeader();

    // The password may itself hold an '@': the match runs to the last one before the host.
    [GeneratedRegex(@"\b([a-z][a-z0-9+.-]*://)[^\s/:@]+:[^\s/]+@", RegexOptions.IgnoreCase)]
    private static partial Regex UrlCredentials();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?<![\w-])(?:sk-[A-Za-z0-9_-]{16,}|sk_(?:live|test)_[A-Za-z0-9]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AIza[0-9A-Za-z_-]{35,}|AKIA[0-9A-Z]{16}|xox[baprs]-[A-Za-z0-9-]{10,}|glpat-[A-Za-z0-9_-]{20,})")]
    private static partial Regex KeyPrefix();

    // A key ending in a secret's name (DB_PASSWORD, x-api-key, aws_secret_access_key) assigned a value. max_tokens or
    // token_count do not end in one; type names and environment lookups, as in "token: string" or
    // "apiKey: process.env.API_KEY", are code rather than values. A value does not end in a bracket, so "f(token=abc1)"
    // keeps its ")".
    [GeneratedRegex(@"(?<head>(?<![A-Za-z0-9_.-])[A-Za-z0-9_.-]*?(?:PASSWORD|PASSWD|TOKEN|SECRET|API[_-]?KEY|ACCESS[_-]?KEY|SECRET[_-]?KEY|PRIVATE[_-]?KEY)\b[""']?\s*[:=]\s*[""']?)(?!\[REDACTED\])(?!(?:string|str|int|bool|boolean|number|any|object|None|null|nil|true|false|undefined|process\.env|os\.environ|env)\b)[^\s""'`,;{}<>]{3,}[^\s""'`,;{}<>()\[\]]", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 2000)]
    private static partial Regex Assignment();
}
