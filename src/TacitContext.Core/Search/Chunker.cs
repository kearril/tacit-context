using System.Text;
using System.Text.Json;
using TacitContext.Core.Documents;
using TacitContext.Core.Index;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Search;

/// <summary>
/// A piece of a page or transcript as it is searched and returned. Lines are 1-based source file lines.
/// For raw transcripts, <see cref="Text"/> carries folded tool placeholders for display/decision,
/// <see cref="EmbedText"/> holds pure dialogue for vector embeddings, <see cref="ToolText"/> holds
/// deduplicated, bounded tool summaries for FTS5 and inline tool-hit display, and <see cref="TsFrom"/>/<see cref="TsTo"/>
/// record exact chunk-level UTC timestamps.
/// </summary>
internal sealed record Chunk(
    string Text,
    int? LineFrom = null,
    int? LineTo = null,
    string? EmbedText = null,
    string? ToolText = null,
    string? TsFrom = null,
    string? TsTo = null);

/// <summary>One deterministic logical conversation exchange (user -> tools -> assistant) stored in raw_exchanges.</summary>
internal sealed record RawExchange(
    int Turn,
    int LineFrom,
    int LineTo,
    string Ts,
    string? UserPreview,
    string? AssistantPreview,
    int AssistantChars,
    int ToolCount);

/// <summary>Chunks and deterministic exchange metadata produced from one transcript.</summary>
internal sealed record TranscriptChunkResult(
    List<Chunk> Chunks,
    List<RawExchange> Exchanges);

/// <summary>
/// Cuts pages and transcripts into the pieces search returns whole. A short page is one piece; a long one is cut at its
/// sections, and a long section at paragraph or line boundaries while preserving 1-based original file line numbers. A
/// transcript is grouped into deterministic user -> tools -> assistant exchanges, packed into exchange-aware windows
/// (1,200 target / 1,600 hard cap), and oversized exchanges carry a bounded user anchor and explicit role labels on
/// every continuation piece.
/// </summary>
internal static class Chunker
{
    private const int WholePage = 2000;
    private const int MaxPiece = 1500;
    private const int TranscriptWindow = 1200;
    private const int MaxTranscriptChunk = 1600;
    private const int MaxUserAnchorLength = 240;
    private const int UserAnchorHeadLength = 118;
    private const int UserAnchorTailLength = 118;
    private const int ShortFollowUpMaxChars = 60;
    private const int ShortFollowUpCarryLength = 160;
    internal const int MaxToolFtsLength = 1500;

    public static List<Chunk> Page(string text)
    {
        var lines = Markdown.Lines(text);
        var lineCount = Markdown.LineCount(lines);
        var start = Markdown.ReadFrontMatter(lines).BodyStart;
        if (TrimRange(lines, start, lineCount) is not { } whole)
            return [];

        var body = JoinSlice(lines, whole.From, whole.To);
        if (body.Length <= WholePage)
            return [new Chunk(body, whole.From + 1, whole.To)];

        var sections = Markdown.Sections(lines, start, lineCount, level: 2);
        var chunks = new List<Chunk>();
        var preambleEnd = sections.Count > 0 ? sections[0].Line : lineCount;
        AppendSegment(chunks, lines, start, preambleEnd);
        foreach (var section in sections)
            AppendSegment(chunks, lines, section.Line, section.To);
        return chunks;
    }

    private static void AppendSegment(List<Chunk> chunks, string[] lines, int from, int to)
    {
        if (TrimRange(lines, from, to) is not { } range)
            return;
        var text = JoinSlice(lines, range.From, range.To);
        if (text.Length <= MaxPiece)
        {
            chunks.Add(new Chunk(text, range.From + 1, range.To));
            return;
        }

        chunks.AddRange(SplitWithLines(lines, range.From, range.To, MaxPiece));
    }

    private static (int From, int To)? TrimRange(IReadOnlyList<string> lines, int from, int to)
    {
        while (from < to && lines[from].Trim().Length == 0)
            from++;
        while (to > from && lines[to - 1].Trim().Length == 0)
            to--;
        return from < to ? (from, to) : null;
    }

    private static string JoinSlice(IReadOnlyList<string> lines, int from, int to) =>
        string.Join('\n', lines.Skip(from).Take(to - from).Select(line => line.TrimEnd())).Trim();

    private static IEnumerable<Chunk> SplitWithLines(IReadOnlyList<string> lines, int from, int to, int max)
    {
        var current = new List<string>();
        var length = 0;
        var lineFrom = 0;
        var lineTo = 0;

        foreach (var unit in LineUnits(lines, from, to, max))
        {
            var separator = current.Count == 0 ? 0 : unit.Separator.Length;
            if (current.Count > 0 && length + separator + unit.Text.Length > max)
            {
                yield return new Chunk(string.Concat(current).Trim(), lineFrom, lineTo);
                current.Clear();
                length = 0;
                separator = 0;
            }

            if (current.Count == 0)
                lineFrom = unit.LineFrom;
            lineTo = unit.LineTo;
            current.Add(current.Count == 0 ? unit.Text : unit.Separator + unit.Text);
            length += separator + unit.Text.Length;
        }

        if (current.Count > 0)
            yield return new Chunk(string.Concat(current).Trim(), lineFrom, lineTo);
    }

    private static IEnumerable<(string Text, string Separator, int LineFrom, int LineTo)> LineUnits(
        IReadOnlyList<string> lines, int from, int to, int max)
    {
        var i = from;
        while (i < to)
        {
            while (i < to && lines[i].Trim().Length == 0)
                i++;
            if (i >= to)
                break;
            var pFrom = i;
            while (i < to && lines[i].Trim().Length > 0)
                i++;
            var pTo = i;

            var paragraph = string.Join('\n', lines.Skip(pFrom).Take(pTo - pFrom).Select(line => line.TrimEnd()));
            if (paragraph.Length <= max)
            {
                yield return (paragraph, "\n\n", pFrom + 1, pTo);
                continue;
            }

            var first = true;
            for (var lineIndex = pFrom; lineIndex < pTo; lineIndex++)
            {
                foreach (var piece in Cut(lines[lineIndex].TrimEnd(), max))
                {
                    yield return (piece, first ? "\n\n" : "\n", lineIndex + 1, lineIndex + 1);
                    first = false;
                }
            }
        }
    }

    private sealed record ParsedEntry(string Role, int LineNumber, string? Ts, string Text);

    private sealed record ExchangeItem(
        bool IsTool,
        string Role,
        int FirstLine,
        int LastLine,
        string? TsFrom,
        string? TsTo,
        string RawText,
        string DisplayText,
        List<string>? ToolSummaries);

    private sealed class ExchangeGroup
    {
        public List<ParsedEntry> Entries { get; } = [];
        public bool HasDialogue { get; set; }
        public string? UserText { get; set; }
        public string? LastDialogueRole { get; set; }
        public string? LastDialogueText { get; set; }
        public List<ExchangeItem> Items { get; } = [];
        public int DisplayLength { get; set; }
        public string? TailSummary { get; set; }
    }

    public static TranscriptChunkResult TranscriptWithExchanges(IReadOnlyList<string> jsonl)
    {
        var (rawGroups, exchanges) = ParseExchangeGroups(jsonl);
        var dialogueGroups = MergeToolOnlyGroups(rawGroups);
        if (dialogueGroups.Count == 0)
            return new TranscriptChunkResult([], exchanges);

        foreach (var group in dialogueGroups)
            BuildExchangeItems(group);

        var chunks = new List<Chunk>();
        var window = new List<ExchangeGroup>();
        var windowLength = 0;
        string? windowCarryPrefix = null;
        string? prevExchangeTail = null;

        void FlushWindow()
        {
            if (window.Count == 0)
                return;
            chunks.Add(BuildChunkFromItems(window.SelectMany(g => g.Items), windowCarryPrefix));
            prevExchangeTail = window[^1].TailSummary;
            window.Clear();
            windowLength = 0;
            windowCarryPrefix = null;
        }

        foreach (var group in dialogueGroups)
        {
            if (group.DisplayLength > MaxTranscriptChunk)
            {
                FlushWindow();
                var carry = ShouldCarryPrevious(group, prevExchangeTail) ? prevExchangeTail : null;
                EmitOversizedExchange(group, carry, chunks);
                prevExchangeTail = group.TailSummary;
                continue;
            }

            if (window.Count > 0 && windowLength + 1 + group.DisplayLength > TranscriptWindow)
                FlushWindow();

            if (window.Count == 0)
            {
                var carry = ShouldCarryPrevious(group, prevExchangeTail) ? prevExchangeTail : null;
                if (carry is not null && carry.Length + 1 + group.DisplayLength <= MaxTranscriptChunk)
                {
                    windowCarryPrefix = carry;
                    windowLength = carry.Length + 1;
                }

                if (windowLength + group.DisplayLength > TranscriptWindow)
                {
                    window.Add(group);
                    windowLength += group.DisplayLength;
                    FlushWindow();
                    continue;
                }
            }

            if (window.Count > 0)
                windowLength += 1;
            window.Add(group);
            windowLength += group.DisplayLength;
        }

        FlushWindow();
        return new TranscriptChunkResult(chunks, exchanges);
    }

    private static bool ShouldCarryPrevious(ExchangeGroup group, string? prevTail) =>
        prevTail is { Length: > 0 }
        && group.UserText is { Length: > 0 and <= ShortFollowUpMaxChars };

    private static (List<ExchangeGroup> Groups, List<RawExchange> Exchanges) ParseExchangeGroups(IReadOnlyList<string> jsonl)
    {
        var groups = new List<ExchangeGroup>();
        var exchanges = new List<RawExchange>();

        ExchangeGroup? current = null;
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
            exchanges.Add(new RawExchange(
                exchanges.Count + 1,
                turnFrom,
                turnTo,
                turnTs ?? "",
                turnUserPreview,
                turnAssistantPreview,
                turnAssistantChars,
                turnToolCount));
            hasOpenTurn = false;
        }

        var lineNumber = 0;
        for (var i = 0; i < jsonl.Count; i++)
        {
            var rawLine = jsonl[i];
            if (rawLine.Length == 0)
                continue;
            lineNumber++;

            if (ParseLine(rawLine) is not { } parsed)
                continue;

            if (parsed.Role == "user")
            {
                FlushTurn();
                hasOpenTurn = true;
                turnFrom = lineNumber;
                turnTo = lineNumber;
                turnTs = parsed.Ts;
                turnUserPreview = TranscriptScanner.PreviewFirstLine(parsed.Text, TranscriptScanner.OutlinePreviewLength);
                turnAssistantPreview = null;
                turnAssistantChars = 0;
                turnToolCount = 0;

                current = new ExchangeGroup();
                groups.Add(current);
                if (parsed.Text.Length > 0)
                {
                    current.Entries.Add(new ParsedEntry("user", lineNumber, parsed.Ts, parsed.Text));
                    current.HasDialogue = true;
                    current.UserText = parsed.Text;
                    current.LastDialogueRole = "user";
                    current.LastDialogueText = parsed.Text;
                }
                continue;
            }

            if (parsed.Role is "user" or "assistant" or "tool")
            {
                if (!hasOpenTurn)
                {
                    hasOpenTurn = true;
                    turnFrom = lineNumber;
                    turnTo = lineNumber;
                    turnTs = parsed.Ts;
                    turnUserPreview = null;
                    turnAssistantPreview = null;
                    turnAssistantChars = 0;
                    turnToolCount = 0;
                }
                else
                {
                    turnTo = lineNumber;
                    turnTs ??= parsed.Ts;
                }
            }

            if (current is null)
            {
                current = new ExchangeGroup();
                groups.Add(current);
            }

            if (parsed.Role == "tool")
            {
                turnToolCount++;
                if (parsed.Text.Length > 0)
                    current.Entries.Add(new ParsedEntry("tool", lineNumber, parsed.Ts, parsed.Text));
            }
            else if (parsed.Role == "assistant")
            {
                if (parsed.Text.Length > 0)
                {
                    turnAssistantChars += parsed.Text.Length;
                    if (TranscriptScanner.PreviewFirstLine(parsed.Text, TranscriptScanner.OutlinePreviewLength) is { } preview)
                        turnAssistantPreview = preview;
                    current.Entries.Add(new ParsedEntry("assistant", lineNumber, parsed.Ts, parsed.Text));
                    current.HasDialogue = true;
                    current.LastDialogueRole = "assistant";
                    current.LastDialogueText = parsed.Text;
                }
            }
            else if (parsed.Text.Length > 0)
            {
                // Non-standard speaker roles (e.g. named participants in multi-party transcripts) stay indexed in chunks
                // without creating turns in raw_exchanges, keeping raw_exchanges aligned with TranscriptScanner.
                current.Entries.Add(new ParsedEntry(parsed.Role, lineNumber, parsed.Ts, parsed.Text));
                current.HasDialogue = true;
                current.LastDialogueRole = parsed.Role;
                current.LastDialogueText = parsed.Text;
            }
        }

        FlushTurn();
        return (groups, exchanges);
    }

    private static List<ExchangeGroup> MergeToolOnlyGroups(List<ExchangeGroup> rawGroups)
    {
        var result = new List<ExchangeGroup>();
        List<ParsedEntry>? leadingTools = null;

        foreach (var group in rawGroups)
        {
            if (group.Entries.Count == 0)
                continue;

            if (!group.HasDialogue)
            {
                if (result.Count > 0)
                {
                    result[^1].Entries.AddRange(group.Entries);
                }
                else
                {
                    leadingTools ??= [];
                    leadingTools.AddRange(group.Entries);
                }
                continue;
            }

            if (leadingTools is not null)
            {
                group.Entries.InsertRange(0, leadingTools);
                leadingTools = null;
            }
            result.Add(group);
        }

        return result;
    }

    private static void BuildExchangeItems(ExchangeGroup group)
    {
        List<string>? toolRun = null;
        var toolFirstLine = 0;
        var toolLastLine = 0;
        string? toolTsFrom = null;
        string? toolTsTo = null;

        void FlushTools()
        {
            if (toolRun is not { Count: > 0 })
                return;
            var label = toolRun.Count == 1 ? "[1 tool]" : $"[{toolRun.Count} tools]";
            group.Items.Add(new ExchangeItem(
                IsTool: true,
                Role: "tool",
                FirstLine: toolFirstLine,
                LastLine: toolLastLine,
                TsFrom: toolTsFrom,
                TsTo: toolTsTo,
                RawText: label,
                DisplayText: label,
                ToolSummaries: toolRun));
            toolRun = null;
            toolTsFrom = null;
            toolTsTo = null;
        }

        foreach (var entry in group.Entries)
        {
            if (entry.Role == "tool")
            {
                if (toolRun is null)
                {
                    toolRun = [];
                    toolFirstLine = entry.LineNumber;
                }
                toolRun.Add(entry.Text);
                toolLastLine = entry.LineNumber;
                MergeTimestamp(ref toolTsFrom, ref toolTsTo, entry.Ts);
            }
            else
            {
                FlushTools();
                var display = $"{entry.Role}: {entry.Text}";
                group.Items.Add(new ExchangeItem(
                    IsTool: false,
                    Role: entry.Role,
                    FirstLine: entry.LineNumber,
                    LastLine: entry.LineNumber,
                    TsFrom: entry.Ts,
                    TsTo: entry.Ts,
                    RawText: entry.Text,
                    DisplayText: display,
                    ToolSummaries: null));
            }
        }

        FlushTools();

        var totalLen = 0;
        for (var i = 0; i < group.Items.Count; i++)
        {
            if (i > 0)
                totalLen++;
            totalLen += group.Items[i].DisplayText.Length;
        }
        group.DisplayLength = totalLen;

        if (group.LastDialogueText is { Length: > 0 } tailText)
        {
            var compactTail = FormatCompactTail(tailText, ShortFollowUpCarryLength);
            group.TailSummary = $"{group.LastDialogueRole ?? "assistant"}: {compactTail}";
        }
    }

    private static void EmitOversizedExchange(ExchangeGroup group, string? prevCarryPrefix, List<Chunk> chunks)
    {
        var userAnchorLine = group.UserText is { Length: > 0 } u
            ? "user: " + FormatUserAnchor(u)
            : null;

        // First sub-chunk can use up to TranscriptWindow (or MaxTranscriptChunk); continuation sub-chunks reserve space for userAnchorLine.
        var continuationOverhead = userAnchorLine is not null ? userAnchorLine.Length + 1 : 0;
        var continuationTarget = Math.Max(400, TranscriptWindow - continuationOverhead);

        // Expand any individual dialogue item that is too large to fit on its own.
        // Keep leading items that fit intact within TranscriptWindow whole for sub-chunk 0; track source item index so
        // pre-split pieces of the same item never merge back together into a single sub-chunk.
        var expanded = new List<(ExchangeItem Item, int SourceIndex, bool WasSplit)>();
        var firstChunkUsed = 0;
        var stillInFirstChunk = true;
        for (var idx = 0; idx < group.Items.Count; idx++)
        {
            var item = group.Items[idx];
            if (item.IsTool)
            {
                expanded.Add((item, idx, false));
                if (stillInFirstChunk)
                    firstChunkUsed += (firstChunkUsed > 0 ? 1 : 0) + item.DisplayText.Length;
                continue;
            }

            var fitsIntactInFirstChunk = stillInFirstChunk
                && firstChunkUsed + (firstChunkUsed > 0 ? 1 : 0) + item.DisplayText.Length <= TranscriptWindow;
            if (fitsIntactInFirstChunk || item.DisplayText.Length <= continuationTarget)
            {
                expanded.Add((item, idx, false));
                if (stillInFirstChunk)
                {
                    var nextUsed = firstChunkUsed + (firstChunkUsed > 0 ? 1 : 0) + item.DisplayText.Length;
                    if (nextUsed <= TranscriptWindow)
                        firstChunkUsed = nextUsed;
                    else
                        stillInFirstChunk = false;
                }
                continue;
            }

            stillInFirstChunk = false;
            var rolePrefix = $"{item.Role}: ";
            var maxBody = Math.Max(200, continuationTarget - rolePrefix.Length);
            foreach (var piece in Split(item.RawText, maxBody))
            {
                expanded.Add((new ExchangeItem(
                    IsTool: false,
                    Role: item.Role,
                    FirstLine: item.FirstLine,
                    LastLine: item.LastLine,
                    TsFrom: item.TsFrom,
                    TsTo: item.TsTo,
                    RawText: piece,
                    DisplayText: rolePrefix + piece,
                    ToolSummaries: null), idx, true));
            }
        }

        var subItems = new List<ExchangeItem>();
        var subHasDialogue = false;
        var subLen = 0;
        var subIndex = 0;
        var lastSplitSourceIndex = -1;
        ExchangeItem? pendingTool = null;

        string? PrefixForSubChunk(int index, List<ExchangeItem> items)
        {
            if (index == 0)
                return prevCarryPrefix;
            if (userAnchorLine is null)
                return null;
            var firstDialogue = items.FirstOrDefault(item => !item.IsTool);
            return firstDialogue is { Role: "user" } ? null : userAnchorLine;
        }

        void FlushSub()
        {
            if (!subHasDialogue || subItems.Count == 0)
                return;
            var prefix = PrefixForSubChunk(subIndex, subItems);
            if (prefix is not null && prefix.Length + 1 + subLen > MaxTranscriptChunk && subIndex == 0)
                prefix = null;
            chunks.Add(BuildChunkFromItems(subItems, prefix));
            subItems.Clear();
            subHasDialogue = false;
            subLen = 0;
            lastSplitSourceIndex = -1;
            subIndex++;
        }

        for (var i = 0; i < expanded.Count; i++)
        {
            var (item, sourceIndex, wasSplit) = expanded[i];
            var targetBudget = subIndex == 0 ? TranscriptWindow : continuationTarget;

            if (item.IsTool)
            {
                var hasLaterDialogue = false;
                for (var j = i + 1; j < expanded.Count; j++)
                {
                    if (!expanded[j].Item.IsTool)
                    {
                        hasLaterDialogue = true;
                        break;
                    }
                }

                if (!subHasDialogue || !hasLaterDialogue || subLen + 1 + item.DisplayText.Length <= targetBudget)
                {
                    if (subItems.Count > 0)
                        subLen++;
                    subItems.Add(item);
                    subLen += item.DisplayText.Length;
                }
                else
                {
                    pendingTool = item;
                }
                continue;
            }

            var addedLen = (subItems.Count > 0 ? 1 : 0) + item.DisplayText.Length;
            var sameSplitSource = wasSplit && lastSplitSourceIndex == sourceIndex;
            if (subHasDialogue && (sameSplitSource || subLen + addedLen > targetBudget))
            {
                FlushSub();
                if (pendingTool is not null)
                {
                    subItems.Add(pendingTool);
                    subLen = pendingTool.DisplayText.Length;
                    pendingTool = null;
                }
            }
            else if (pendingTool is not null)
            {
                if (subItems.Count > 0)
                    subLen++;
                subItems.Add(pendingTool);
                subLen += pendingTool.DisplayText.Length;
                pendingTool = null;
            }

            if (subItems.Count > 0)
                subLen++;
            subItems.Add(item);
            subHasDialogue = true;
            subLen += item.DisplayText.Length;
            if (wasSplit)
                lastSplitSourceIndex = sourceIndex;
        }

        if (pendingTool is not null && subHasDialogue)
            subItems.Add(pendingTool);
        FlushSub();
    }

    private static Chunk BuildChunkFromItems(IEnumerable<ExchangeItem> items, string? syntheticPrefix)
    {
        var list = items as IList<ExchangeItem> ?? items.ToList();
        var displayBuilder = new StringBuilder();
        var embedBuilder = new StringBuilder();

        if (syntheticPrefix is { Length: > 0 })
        {
            displayBuilder.Append(syntheticPrefix);
            embedBuilder.Append(syntheticPrefix);
        }

        var lineFrom = int.MaxValue;
        var lineTo = 0;
        string? tsFrom = null;
        string? tsTo = null;
        var toolSummaries = new List<string>();

        foreach (var item in list)
        {
            if (displayBuilder.Length > 0)
                displayBuilder.Append('\n');
            displayBuilder.Append(item.DisplayText);

            if (!item.IsTool)
            {
                if (embedBuilder.Length > 0)
                    embedBuilder.Append('\n');
                embedBuilder.Append(item.DisplayText);
            }
            else if (item.ToolSummaries is { Count: > 0 })
            {
                toolSummaries.AddRange(item.ToolSummaries);
            }

            if (item.FirstLine < lineFrom)
                lineFrom = item.FirstLine;
            if (item.LastLine > lineTo)
                lineTo = item.LastLine;
            MergeTimestamp(ref tsFrom, ref tsTo, item.TsFrom);
            MergeTimestamp(ref tsFrom, ref tsTo, item.TsTo);
        }

        var toolText = BuildToolText(toolSummaries);
        return new Chunk(
            displayBuilder.ToString(),
            lineFrom == int.MaxValue ? null : lineFrom,
            lineTo == 0 ? null : lineTo,
            embedBuilder.ToString(),
            toolText,
            tsFrom,
            tsTo);
    }

    /// <summary>
    /// Formats a bounded user prompt anchor (<= 240 chars): keeps the full collapsed text when short, or head 118 +
    /// " … " + tail 118 chars with UTF-16 surrogate pair safety when longer.
    /// </summary>
    internal static string FormatUserAnchor(string userText)
    {
        var collapsed = IndexText.CollapseWhitespace(userText);
        if (collapsed.Length <= MaxUserAnchorLength)
            return collapsed;

        var headLen = UserAnchorHeadLength;
        if (headLen > 0 && char.IsHighSurrogate(collapsed[headLen - 1]))
            headLen--;

        var tailStart = collapsed.Length - UserAnchorTailLength;
        if (tailStart < collapsed.Length && char.IsLowSurrogate(collapsed[tailStart]))
            tailStart++;

        return collapsed[..headLen].TrimEnd() + " … " + collapsed[tailStart..].TrimStart();
    }

    private static string FormatCompactTail(string text, int maxLength)
    {
        var collapsed = IndexText.CollapseWhitespace(text);
        if (collapsed.Length <= maxLength)
            return collapsed;

        var start = collapsed.Length - (maxLength - 1);
        if (start < collapsed.Length && char.IsLowSurrogate(collapsed[start]))
            start++;
        var space = collapsed.IndexOf(' ', start, Math.Min(16, collapsed.Length - start));
        if (space > start && space + 1 < collapsed.Length)
            start = space + 1;
        return "…" + collapsed[start..];
    }

    /// <summary>
    /// Deduplicates tool summaries and caps at <see cref="MaxToolFtsLength"/> characters (joined by '\n').
    /// When the deduplicated list exceeds the budget, deterministically round-robins across distinct tool-type
    /// prefixes (before ':') in first-appearance order so long runs of one tool do not crowd out others.
    /// </summary>
    internal static string? BuildToolText(IReadOnlyList<string> rawSummaries)
    {
        if (rawSummaries.Count == 0)
            return null;

        var deduped = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totalLength = 0;
        foreach (var summary in rawSummaries)
        {
            if (!seen.Add(summary))
                continue;
            if (deduped.Count > 0)
                totalLength++;
            deduped.Add(summary);
            totalLength += summary.Length;
        }

        if (deduped.Count == 0)
            return null;
        if (totalLength <= MaxToolFtsLength)
            return string.Join('\n', deduped);

        // Group indices by tool type (prefix before ':') in first-appearance order.
        var groupOrder = new List<string>();
        var queues = new Dictionary<string, Queue<int>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < deduped.Count; i++)
        {
            var type = ToolTypeOf(deduped[i]);
            if (!queues.TryGetValue(type, out var queue))
            {
                queue = new Queue<int>();
                queues[type] = queue;
                groupOrder.Add(type);
            }
            queue.Enqueue(i);
        }

        var selectedIndices = new List<int>();
        var usedChars = 0;
        var progressed = true;
        while (progressed)
        {
            progressed = false;
            foreach (var type in groupOrder)
            {
                var queue = queues[type];
                if (queue.Count == 0)
                    continue;
                var idx = queue.Dequeue();
                var text = deduped[idx];
                var needed = (selectedIndices.Count > 0 ? 1 : 0) + text.Length;
                if (usedChars + needed <= MaxToolFtsLength)
                {
                    selectedIndices.Add(idx);
                    usedChars += needed;
                    progressed = true;
                }
                else if (selectedIndices.Count == 0)
                {
                    return Truncate(text, MaxToolFtsLength);
                }
            }
        }

        selectedIndices.Sort();
        return string.Join('\n', selectedIndices.Select(i => deduped[i]));
    }

    private static string ToolTypeOf(string summary)
    {
        var colon = summary.IndexOf(':');
        return colon > 0 && colon <= 24 ? summary[..colon].Trim() : "";
    }

    private static void MergeTimestamp(ref string? tsFrom, ref string? tsTo, string? candidate)
    {
        if (string.IsNullOrEmpty(candidate))
            return;
        if (tsFrom is null || string.CompareOrdinal(candidate, tsFrom) < 0)
            tsFrom = candidate;
        if (tsTo is null || string.CompareOrdinal(candidate, tsTo) > 0)
            tsTo = candidate;
    }

    private static string Truncate(string text, int max)
    {
        if (text.Length <= max)
            return text;
        var cut = max;
        if (char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return text[..cut].TrimEnd();
    }

    private static (string Role, string? Ts, string Text)? ParseLine(string line)
    {
        if (line.Trim().Length == 0)
            return null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var record = document.RootElement;
            if (record.ValueKind != JsonValueKind.Object)
                return null;
            var role = record.TryGetProperty("role", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            if (role is null or "meta")
                return null;
            var ts = record.TryGetProperty("ts", out var t) && t.ValueKind == JsonValueKind.String
                ? TranscriptCollector.NormalizeTimestamp(t.GetString())
                : null;
            if (role == "tool")
            {
                var summary = record.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()?.Trim() ?? "" : "";
                return ("tool", ts, summary);
            }
            if (role is "user" or "assistant")
            {
                var words = record.TryGetProperty("text", out var said) && said.ValueKind == JsonValueKind.String
                    ? said.GetString()?.Trim() ?? ""
                    : "";
                return (role, ts, words);
            }
            if (role.Length > 0 && record.TryGetProperty("text", out var otherText) && otherText.ValueKind == JsonValueKind.String)
            {
                var words = otherText.GetString()?.Trim() ?? "";
                return (role, ts, words);
            }
            return null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Packs paragraphs, then lines, into pieces of at most <paramref name="max"/> characters; cuts a longer line.</summary>
    private static IEnumerable<string> Split(string text, int max)
    {
        if (text.Length <= max)
        {
            yield return text;
            yield break;
        }

        var current = new List<string>();
        var length = 0;
        foreach (var unit in Units(text, max))
        {
            var separator = current.Count == 0 ? 0 : unit.Separator.Length;
            if (current.Count > 0 && length + separator + unit.Text.Length > max)
            {
                yield return string.Concat(current).Trim();
                current.Clear();
                length = 0;
                separator = 0;
            }

            current.Add(current.Count == 0 ? unit.Text : unit.Separator + unit.Text);
            length += separator + unit.Text.Length;
        }

        if (current.Count > 0)
            yield return string.Concat(current).Trim();
    }

    private static IEnumerable<(string Text, string Separator)> Units(string text, int max)
    {
        foreach (var paragraph in text.Split("\n\n"))
        {
            if (paragraph.Length <= max)
            {
                yield return (paragraph, "\n\n");
                continue;
            }

            var first = true;
            foreach (var line in paragraph.Split('\n'))
            {
                foreach (var piece in Cut(line, max))
                {
                    yield return (piece, first ? "\n\n" : "\n");
                    first = false;
                }
            }
        }
    }

    // A line longer than a piece is cut into near-equal parts, so no tiny tail is left alone: each cut goes at the last
    // space before its target, or at the target, moved back off a surrogate pair.
    private static IEnumerable<string> Cut(string line, int max)
    {
        var start = 0;
        while (line.Length - start > max)
        {
            var remaining = line.Length - start;
            var target = start + (int)Math.Ceiling(remaining / Math.Ceiling(remaining / (double)max));
            var space = line.LastIndexOf(' ', target - 1, Math.Min(max / 4, target - start));
            var end = space > start ? space : target;
            if (char.IsHighSurrogate(line[end - 1]))
                end--;
            yield return line[start..end];
            start = end;
            while (start < line.Length && line[start] == ' ')
                start++;
        }

        if (start < line.Length)
            yield return line[start..];
    }
}
