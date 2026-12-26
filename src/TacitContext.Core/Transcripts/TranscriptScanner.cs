using System.Text;
using System.Text.Json;
using TacitContext.Core.Index;
using TacitContext.Core.Service;

namespace TacitContext.Core.Transcripts;

/// <summary>1-based inclusive physical line span of one logical conversation turn.</summary>
internal readonly record struct TurnSpan(int LineFrom, int LineTo);

/// <summary>
/// Fast, zero-DOM UTF-8 scanner over normalized raw/*.jsonl transcripts for deterministic session outlines
/// and turn-aware neighborhood expansion.
/// </summary>
internal static class TranscriptScanner
{
    public const int OutlinePreviewLength = 120;

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static ReadOnlySpan<byte> PropRole => "role"u8;
    private static ReadOnlySpan<byte> PropTs => "ts"u8;
    private static ReadOnlySpan<byte> PropText => "text"u8;
    private static ReadOnlySpan<byte> PropTitle => "title"u8;
    private static ReadOnlySpan<byte> PropCwd => "cwd"u8;
    private static ReadOnlySpan<byte> RoleMeta => "meta"u8;
    private static ReadOnlySpan<byte> RoleUser => "user"u8;
    private static ReadOnlySpan<byte> RoleAssistant => "assistant"u8;
    private static ReadOnlySpan<byte> RoleTool => "tool"u8;

    private enum LineRole
    {
        Other,
        Meta,
        User,
        Assistant,
        Tool,
    }

    /// <summary>
    /// Scans all logical turns of a transcript without allocating a JsonDocument DOM.
    /// Each `user` entry starts a new turn that spans all subsequent `tool` and `assistant` entries until the next `user`.
    /// </summary>
    public static RawOutline ScanOutline(string id, ReadOnlySpan<byte> utf8Bytes)
    {
        var data = StripBom(utf8Bytes);
        string? metaTitle = null;
        string? firstUserTitle = null;
        string? cwd = null;

        var turns = new List<RawOutlineTurn>();
        var hasOpenTurn = false;
        var turnFrom = 0;
        var turnTo = 0;
        string? turnTs = null;
        string? turnUserPreview = null;
        string? turnAssistantPreview = null;
        var turnAssistantChars = 0;
        var turnToolCount = 0;

        void FlushTurn()
        {
            if (!hasOpenTurn)
                return;
            turns.Add(new RawOutlineTurn(
                turns.Count + 1,
                turnFrom,
                turnTo,
                turnTs,
                turnUserPreview,
                turnAssistantPreview,
                turnAssistantChars,
                turnToolCount));
            hasOpenTurn = false;
        }

        var lineNumber = 0;
        var offset = 0;
        while (offset < data.Length)
        {
            var line = NextLine(data, ref offset);
            lineNumber++;
            if (line.IsEmpty)
                continue;

            var parsed = ParseOutlineFields(line, needHeaderTitle: metaTitle is null, needHeaderCwd: cwd is null);
            if (parsed.Role == LineRole.Meta)
            {
                if (metaTitle is null && !string.IsNullOrWhiteSpace(parsed.Title))
                    metaTitle = TranscriptFiles.Cut(parsed.Title);
                if (cwd is null && !string.IsNullOrWhiteSpace(parsed.Cwd))
                    cwd = parsed.Cwd.Replace('\\', '/').Trim();
                continue;
            }
            if (parsed.Role == LineRole.Other)
                continue;

            if (parsed.Role == LineRole.User)
            {
                FlushTurn();
                hasOpenTurn = true;
                turnFrom = lineNumber;
                turnTo = lineNumber;
                turnTs = TranscriptCollector.NormalizeTimestamp(parsed.Ts);
                turnUserPreview = PreviewFirstLine(parsed.Text, OutlinePreviewLength);
                turnAssistantPreview = null;
                turnAssistantChars = 0;
                turnToolCount = 0;

                if (metaTitle is null && firstUserTitle is null && !string.IsNullOrWhiteSpace(parsed.Text))
                    firstUserTitle = TranscriptFiles.Cut(parsed.Text);
                continue;
            }

            if (!hasOpenTurn)
            {
                hasOpenTurn = true;
                turnFrom = lineNumber;
                turnTo = lineNumber;
                turnTs = TranscriptCollector.NormalizeTimestamp(parsed.Ts);
                turnUserPreview = null;
                turnAssistantPreview = null;
                turnAssistantChars = 0;
                turnToolCount = 0;
            }
            else
            {
                turnTo = lineNumber;
                turnTs ??= TranscriptCollector.NormalizeTimestamp(parsed.Ts);
            }

            if (parsed.Role == LineRole.Tool)
            {
                turnToolCount++;
            }
            else if (parsed.Role == LineRole.Assistant && parsed.Text is { } rawText)
            {
                var trimmed = rawText.AsSpan().Trim();
                if (!trimmed.IsEmpty)
                {
                    turnAssistantChars += trimmed.Length;
                    if (PreviewFirstLine(trimmed, OutlinePreviewLength) is { } preview)
                        turnAssistantPreview = preview;
                }
            }
        }

        FlushTurn();
        return new RawOutline(id, lineNumber, turns.Count, metaTitle ?? firstUserTitle, cwd, turns);
    }

    /// <summary>
    /// Extracts 1-based inclusive line spans for every logical turn without decoding message bodies.
    /// </summary>
    public static (IReadOnlyList<TurnSpan> Turns, int TotalLines) ScanTurnBounds(ReadOnlySpan<byte> utf8Bytes)
    {
        var data = StripBom(utf8Bytes);
        var turns = new List<TurnSpan>();
        var hasOpenTurn = false;
        var turnFrom = 0;
        var turnTo = 0;

        var lineNumber = 0;
        var offset = 0;
        while (offset < data.Length)
        {
            var line = NextLine(data, ref offset);
            lineNumber++;
            if (line.IsEmpty)
                continue;

            var role = ReadRoleOnly(line);
            if (role is LineRole.Meta or LineRole.Other)
                continue;

            if (role == LineRole.User)
            {
                if (hasOpenTurn)
                    turns.Add(new TurnSpan(turnFrom, turnTo));
                hasOpenTurn = true;
                turnFrom = lineNumber;
                turnTo = lineNumber;
                continue;
            }

            if (!hasOpenTurn)
            {
                hasOpenTurn = true;
                turnFrom = lineNumber;
            }
            turnTo = lineNumber;
        }

        if (hasOpenTurn)
            turns.Add(new TurnSpan(turnFrom, turnTo));

        return (turns, lineNumber);
    }

    /// <summary>Fast check for whether a single JSONL line has <c>"role": "tool"</c>.</summary>
    public static bool IsToolLine(string line)
    {
        if (line.Length == 0 || !line.Contains("\"tool\"", StringComparison.Ordinal))
            return false;
        return ReadRoleOnly(Encoding.UTF8.GetBytes(line)) == LineRole.Tool;
    }

    /// <summary>
    /// Returns the first non-blank line of <paramref name="text"/> with whitespace collapsed, safely truncated to
    /// <paramref name="maxLength"/> UTF-16 code units without splitting surrogate pairs.
    /// </summary>
    internal static string? PreviewFirstLine(string? text, int maxLength) =>
        string.IsNullOrWhiteSpace(text) ? null : PreviewFirstLine(text.AsSpan(), maxLength);

    internal static string? PreviewFirstLine(ReadOnlySpan<char> text, int maxLength)
    {
        if (text.IsWhiteSpace())
            return null;

        while (!text.IsEmpty)
        {
            var end = text.IndexOfAny('\r', '\n');
            var slice = end < 0 ? text : text[..end];
            if (!slice.IsWhiteSpace())
                return CollapseAndTruncate(slice, maxLength);
            if (end < 0)
                break;
            text = text[(end + 1)..];
        }

        return null;
    }

    private static string? CollapseAndTruncate(ReadOnlySpan<char> slice, int maxLength)
    {
        Span<char> buffer = maxLength <= 256 ? stackalloc char[maxLength + 1] : new char[maxLength + 1];
        var len = 0;
        var pendingSpace = false;

        foreach (var c in slice)
        {
            if (char.IsWhiteSpace(c))
            {
                if (len > 0)
                    pendingSpace = true;
                continue;
            }

            if (pendingSpace)
            {
                if (len == maxLength)
                    return TruncateBuffer(buffer, maxLength);
                buffer[len++] = ' ';
                pendingSpace = false;
            }

            if (len == maxLength)
                return TruncateBuffer(buffer, maxLength);
            buffer[len++] = c;
        }

        return len == 0 ? null : new string(buffer[..len]);
    }

    private static string TruncateBuffer(Span<char> buffer, int maxLength)
    {
        var cut = Math.Max(1, maxLength - 1);
        if (cut > 0 && char.IsHighSurrogate(buffer[cut - 1]))
            cut--;
        buffer[cut] = '…';
        return new string(buffer[..(cut + 1)]);
    }

    /// <summary>Splits transcript text into 1-based physical lines, stripping only a single trailing line-break slot.</summary>
    public static string[] SplitPhysicalLines(string text)
    {
        if (text.Length == 0)
            return [];
        var lines = text.Split('\n');
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    internal static string SafeTruncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;
        var cut = Math.Max(1, maxLength - 1);
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return text[..cut] + "…";
    }

    private static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> data) =>
        data.StartsWith(Utf8Bom) ? data[Utf8Bom.Length..] : data;

    private static ReadOnlySpan<byte> NextLine(ReadOnlySpan<byte> data, ref int offset)
    {
        var remaining = data[offset..];
        var nl = remaining.IndexOf((byte)'\n');
        ReadOnlySpan<byte> line;
        if (nl < 0)
        {
            line = remaining;
            offset = data.Length;
        }
        else
        {
            line = remaining[..nl];
            offset += nl + 1;
        }

        return line;
    }

    private readonly record struct OutlineLineFields(LineRole Role, string? Ts, string? Text, string? Title, string? Cwd);

    private static OutlineLineFields ParseOutlineFields(ReadOnlySpan<byte> line, bool needHeaderTitle, bool needHeaderCwd)
    {
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return default;

            var role = LineRole.Other;
            string? ts = null;
            string? text = null;
            string? title = null;
            string? cwd = null;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                    break;
                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;

                if (reader.ValueTextEquals(PropRole))
                {
                    if (!reader.Read())
                        break;
                    if (reader.TokenType == JsonTokenType.String)
                        role = MatchRole(ref reader);
                    else
                        reader.Skip();
                }
                else if (reader.ValueTextEquals(PropTs))
                {
                    if (!reader.Read())
                        break;
                    if (reader.TokenType == JsonTokenType.String)
                        ts = reader.GetString();
                    else
                        reader.Skip();
                }
                else if (reader.ValueTextEquals(PropText))
                {
                    if (!reader.Read())
                        break;
                    // Only decode text when this line could be user or assistant (or role not yet seen).
                    if (reader.TokenType == JsonTokenType.String && role is LineRole.Other or LineRole.User or LineRole.Assistant)
                        text = reader.GetString();
                    else
                        reader.Skip();
                }
                else if (needHeaderTitle && reader.ValueTextEquals(PropTitle))
                {
                    if (!reader.Read())
                        break;
                    if (reader.TokenType == JsonTokenType.String)
                        title = reader.GetString();
                    else
                        reader.Skip();
                }
                else if (needHeaderCwd && reader.ValueTextEquals(PropCwd))
                {
                    if (!reader.Read())
                        break;
                    if (reader.TokenType == JsonTokenType.String)
                        cwd = reader.GetString();
                    else
                        reader.Skip();
                }
                else
                {
                    if (!reader.Read())
                        break;
                    reader.Skip();
                }
            }

            return new OutlineLineFields(role, ts, text, title, cwd);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return default;
        }
    }

    private static LineRole ReadRoleOnly(ReadOnlySpan<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return LineRole.Other;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                    break;
                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;

                if (reader.ValueTextEquals(PropRole))
                {
                    if (!reader.Read())
                        break;
                    return reader.TokenType == JsonTokenType.String ? MatchRole(ref reader) : LineRole.Other;
                }

                if (!reader.Read())
                    break;
                reader.Skip();
            }

            return LineRole.Other;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return LineRole.Other;
        }
    }

    private static LineRole MatchRole(ref Utf8JsonReader reader)
    {
        if (reader.ValueTextEquals(RoleUser))
            return LineRole.User;
        if (reader.ValueTextEquals(RoleAssistant))
            return LineRole.Assistant;
        if (reader.ValueTextEquals(RoleTool))
            return LineRole.Tool;
        if (reader.ValueTextEquals(RoleMeta))
            return LineRole.Meta;
        return LineRole.Other;
    }
}
