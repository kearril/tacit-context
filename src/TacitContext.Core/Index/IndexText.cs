using System.Globalization;
using System.Text;

namespace TacitContext.Core.Index;

// FTS5 unicode61 treats a CJK run as one token; split into overlapping bigrams plus trailing char so single-char prefix queries match.
internal static class IndexText
{
    public static string ForIndex(string text)
    {
        var output = new StringBuilder(text.Length * 3);
        foreach (var (run, isCjk) in Runs(text))
        {
            output.Append(' ').Append(isCjk ? string.Join(' ', Bigrams(run)) : run).Append(' ');
            if (isCjk && run.Length > 1)
                output.Append(run[^1]).Append(' ');
        }

        return output.ToString();
    }

    public static string? ForQuery(string query)
    {
        var terms = new List<string>();
        foreach (var (run, isCjk) in Runs(query))
        {
            if (isCjk)
                terms.AddRange(run.Length > 1 ? Bigrams(run).Select(Phrase) : [Phrase(run) + "*"]);
            else
                terms.AddRange(run.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(word => word.Any(char.IsLetterOrDigit)).Select(Phrase));
        }

        return terms.Count == 0 ? null : string.Join(" OR ", terms.Distinct(StringComparer.Ordinal));
    }

    private static string Phrase(string term) => $"\"{term.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static IEnumerable<string> Bigrams(string run)
    {
        if (run.Length == 1)
        {
            yield return run;
            yield break;
        }

        for (var i = 0; i + 1 < run.Length; i++)
            yield return run.Substring(i, 2);
    }

    private static List<(string Text, bool IsCjk)> Runs(string text)
    {
        var runs = new List<(string, bool)>();
        var current = new StringBuilder();
        var currentIsCjk = false;
        foreach (var c in text)
        {
            var isCjk = IsCjk(c);
            if (current.Length > 0 && isCjk != currentIsCjk)
            {
                runs.Add((current.ToString(), currentIsCjk));
                current.Clear();
            }

            currentIsCjk = isCjk;
            current.Append(c);
        }

        if (current.Length > 0)
            runs.Add((current.ToString(), currentIsCjk));
        return runs;
    }

    public static bool IsCjk(char c) =>
        CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter
        && c is (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uAC00' and <= '\uD7AF') or (>= '\uF900' and <= '\uFAFF');
}
