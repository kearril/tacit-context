namespace TacitContext.Core.Injection;

internal static class ContextFile
{
    public static bool Put(string path, string block)
    {
        var (text, hasBom) = ReadOrRefuse(path);
        var newline = TextFile.NewlineOf(text);
        var rendered = block.Replace("\n", newline, StringComparison.Ordinal);

        string updated;
        if (FindBlock(path, text) is var (start, end))
            updated = string.Concat(text.AsSpan(0, start), rendered, text.AsSpan(end));
        else if (text.Length == 0)
            updated = rendered + newline;
        else if (text.EndsWith('\n'))
            updated = text + newline + rendered + newline;
        else
            updated = text + newline + newline + rendered;

        if (updated == text)
            return false;
        TextFile.Write(path, updated, hasBom);
        return true;
    }

    private static (string Text, bool HasBom) ReadOrRefuse(string path) =>
        TextFile.Read(path) ?? throw new TacitException(TacitError.FileNotUtf8, $"{path} is not UTF-8 encoded and was left alone.");

    internal static (int Start, int End)? FindBlock(string path, string text)
    {
        var begins = new List<(int Line, int Offset)>();
        var ends = new List<(int Line, int Offset)>();
        var offset = 0;
        var lineNumber = 1;
        foreach (var line in text.Split('\n'))
        {
            var content = line.TrimEnd('\r');
            if (content.TrimStart().StartsWith(ResidentBlock.BeginMarkerPrefix, StringComparison.Ordinal))
                begins.Add((lineNumber, offset));
            else if (content.Trim() == ResidentBlock.EndMarker)
                ends.Add((lineNumber, offset + content.Length));
            offset += line.Length + 1;
            lineNumber++;
        }

        if (begins.Count == 0 && ends.Count == 0)
            return null;
        if (begins.Count == 1 && ends.Count == 1 && begins[0].Offset < ends[0].Offset)
            return (begins[0].Offset, ends[0].Offset);

        var lines = string.Join(", ", begins.Concat(ends).Select(marker => marker.Line).Order());
        throw new TacitException(TacitError.MarkersBroken, $"The resident block markers in {path} are incomplete or repeated (line {lines}); the file was left alone. Fix the markers by hand and try again.");
    }
}
