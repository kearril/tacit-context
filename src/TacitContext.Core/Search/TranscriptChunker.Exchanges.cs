using System.Globalization;
using System.Text;
using System.Text.Json;
using TacitContext.Core.Index;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Search;

/// <summary>
/// Transcript chunking: groups raw JSONL entries into deterministic user -> tools -> assistant exchanges, packs them
/// into exchange-aware windows (1,200 target / 1,600 hard cap) with 1-hour idle boundaries, attaches bounded user
/// anchors and CJK-weighted short follow-up context on continuation pieces, and builds bounded head-tail sampled tool
/// summaries for FTS5.
/// </summary>
internal static partial class TranscriptChunker
{
    private const int TranscriptWindow = 1200;
    private const int MaxTranscriptChunk = 1600;
    private const int MaxUserAnchorLength = 240;
    private const int UserAnchorHeadLength = 118;
    private const int UserAnchorTailLength = 118;
    private const int ShortFollowUpMaxWeightedLength = 120;
    private const int ShortFollowUpCarryLength = 160;
    private static readonly TimeSpan IdleChunkGap = TimeSpan.FromHours(1);
    internal const int MaxToolFtsLength = 3000;

    internal sealed record ParsedTranscriptLine(int LineNumber, string Role, string? Ts, string Text);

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
        public List<ParsedTranscriptLine> Entries { get; } = [];
        public bool HasDialogue { get; set; }
        public string? UserText { get; set; }
        public string? LastDialogueRole { get; set; }
        public string? LastDialogueText { get; set; }
        public List<ExchangeItem> Items { get; } = [];
        public int DisplayLength { get; set; }
        public string? TailSummary { get; set; }
        public string? TsFrom { get; set; }
        public string? TsTo { get; set; }
    }

    public static TranscriptChunkResult TranscriptWithExchanges(IReadOnlyList<string> jsonl)
    {
        var parsedLines = new List<ParsedTranscriptLine>(jsonl.Count);
        for (var i = 0; i < jsonl.Count; i++)
        {
            if (ParseLine(jsonl[i], i + 1) is { } parsed)
                parsedLines.Add(parsed);
        }

        return TranscriptWithExchanges(parsedLines);
    }

    internal static TranscriptChunkResult TranscriptWithExchanges(IReadOnlyList<ParsedTranscriptLine> parsedLines)
    {
        var (rawGroups, exchanges) = ParseExchangeGroups(parsedLines);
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
        string? prevExchangeLastTs = null;

        void FlushWindow()
        {
            if (window.Count == 0)
                return;
            chunks.Add(BuildChunkFromItems(window.SelectMany(g => g.Items), windowCarryPrefix));
            prevExchangeTail = window[^1].TailSummary;
            prevExchangeLastTs = window[^1].TsTo;
            window.Clear();
            windowLength = 0;
            windowCarryPrefix = null;
        }

        foreach (var group in dialogueGroups)
        {
            var lastTs = window.Count > 0 ? window[^1].TsTo : prevExchangeLastTs;
            if (ExceedsIdleGap(lastTs, group.TsFrom))
            {
                FlushWindow();
                prevExchangeTail = null;
            }

            if (group.DisplayLength > MaxTranscriptChunk)
            {
                FlushWindow();
                var carry = ShouldCarryPrevious(group, prevExchangeTail) ? prevExchangeTail : null;
                EmitOversizedExchange(group, carry, chunks);
                prevExchangeTail = group.TailSummary;
                prevExchangeLastTs = group.TsTo;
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
        prevTail is { Length: > 0 } && IsShortFollowUp(group.UserText);

    internal static bool IsShortFollowUp(string? userText)
    {
        if (string.IsNullOrEmpty(userText))
            return false;
        var collapsed = IndexText.CollapseWhitespace(userText);
        if (collapsed.Length == 0)
            return false;

        var weighted = 0;
        foreach (var c in collapsed)
        {
            weighted += IndexText.IsCjk(c) ? 5 : 2;
            if (weighted > ShortFollowUpMaxWeightedLength)
                return false;
        }
        return true;
    }

    private static bool ExceedsIdleGap(string? prevLastTs, string? curFirstTs)
    {
        if (string.IsNullOrEmpty(prevLastTs) || string.IsNullOrEmpty(curFirstTs))
            return false;
        if (!DateTimeOffset.TryParse(prevLastTs, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var prev)
            || !DateTimeOffset.TryParse(curFirstTs, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var cur))
            return false;
        // Signed difference: clock rollback never triggers a spurious idle boundary.
        return cur - prev >= IdleChunkGap;
    }

    private static (List<ExchangeGroup> Groups, List<RawExchange> Exchanges) ParseExchangeGroups(IReadOnlyList<ParsedTranscriptLine> parsedLines)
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

        foreach (var parsed in parsedLines)
        {
            var lineNumber = parsed.LineNumber;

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
                    current.Entries.Add(parsed);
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
                    current.Entries.Add(parsed);
            }
            else if (parsed.Role == "assistant")
            {
                if (parsed.Text.Length > 0)
                {
                    turnAssistantChars += parsed.Text.Length;
                    if (TranscriptScanner.PreviewFirstLine(parsed.Text, TranscriptScanner.OutlinePreviewLength) is { } preview)
                        turnAssistantPreview = preview;
                    current.Entries.Add(parsed);
                    current.HasDialogue = true;
                    current.LastDialogueRole = "assistant";
                    current.LastDialogueText = parsed.Text;
                }
            }
            else if (parsed.Text.Length > 0)
            {
                // Non-standard speaker roles (e.g. named participants in multi-party transcripts) stay indexed in chunks
                // without creating turns in raw_exchanges, keeping raw_exchanges aligned with TranscriptScanner.
                current.Entries.Add(parsed);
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
        List<ParsedTranscriptLine>? leadingTools = null;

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
        string? tsFrom = null;
        string? tsTo = null;
        for (var i = 0; i < group.Items.Count; i++)
        {
            if (i > 0)
                totalLen++;
            var item = group.Items[i];
            totalLen += item.DisplayText.Length;
            MergeTimestamp(ref tsFrom, ref tsTo, item.TsFrom);
            MergeTimestamp(ref tsFrom, ref tsTo, item.TsTo);
        }
        group.DisplayLength = totalLen;
        group.TsFrom = tsFrom;
        group.TsTo = tsTo;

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
        var continuationAnchor = prevCarryPrefix is { Length: > 0 } && userAnchorLine is not null
            ? prevCarryPrefix + "\n" + userAnchorLine
            : userAnchorLine;

        // First sub-chunk can use up to TranscriptWindow (or MaxTranscriptChunk); continuation sub-chunks reserve space for continuationAnchor.
        var continuationOverhead = continuationAnchor is not null ? continuationAnchor.Length + 1 : 0;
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
            if (continuationAnchor is null)
                return null;
            var firstDialogue = items.FirstOrDefault(item => !item.IsTool);
            return firstDialogue is { Role: "user" } ? null : continuationAnchor;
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
        var dialogueBuilder = new StringBuilder();
        var ftsDialogueBuilder = new StringBuilder();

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
                if (dialogueBuilder.Length > 0)
                    dialogueBuilder.Append('\n');
                dialogueBuilder.Append(item.DisplayText);

                if (ftsDialogueBuilder.Length > 0)
                    ftsDialogueBuilder.Append('\n');
                // Strip synthetic "user:" / "assistant:" role prefixes from FTS5 while preserving non-standard speaker names.
                ftsDialogueBuilder.Append(item.Role is "user" or "assistant" ? item.RawText : item.DisplayText);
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
        var contextPrefix = string.IsNullOrEmpty(syntheticPrefix) ? null : syntheticPrefix;
        return new Chunk(
            displayBuilder.ToString(),
            lineFrom == int.MaxValue ? null : lineFrom,
            lineTo == 0 ? null : lineTo,
            dialogueBuilder.ToString(),
            toolText,
            tsFrom,
            tsTo,
            contextPrefix,
            ftsDialogueBuilder.ToString());
    }

    /// <summary>
    /// Strips leading synthetic <c>user: </c> and <c>assistant: </c> prefixes per line for FTS5 indexing while leaving
    /// non-standard multi-party speaker names untouched.
    /// </summary>
    internal static string StripStandardRolePrefixes(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        if (!text.Contains("user: ", StringComparison.Ordinal) && !text.Contains("assistant: ", StringComparison.Ordinal))
            return text;

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("user: ", StringComparison.Ordinal))
                lines[i] = line["user: ".Length..];
            else if (line.StartsWith("assistant: ", StringComparison.Ordinal))
                lines[i] = line["assistant: ".Length..];
        }
        return string.Join('\n', lines);
    }

    /// <summary>
    /// Formats a bounded user prompt anchor (&lt;= 240 chars): keeps the full collapsed text when short, or head 118 +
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
        start = RawSearch.SnapStart(collapsed, start, Math.Min(collapsed.Length - 1, start + 24));
        while (start < collapsed.Length && collapsed[start] == ' ')
            start++;
        return "…" + collapsed[start..];
    }

    private sealed class ToolIndexDeque
    {
        private readonly List<int> _indices = [];
        private int _head;
        private int _tail = -1;
        private bool _takeHead = true;

        public bool HasMore => _head <= _tail;

        public void Add(int index)
        {
            _indices.Add(index);
            _tail = _indices.Count - 1;
        }

        public int PopAlternating()
        {
            var idx = _takeHead ? _indices[_head++] : _indices[_tail--];
            _takeHead = !_takeHead;
            return idx;
        }
    }

    /// <summary>
    /// Deduplicates tool summaries and caps at <see cref="MaxToolFtsLength"/> characters (joined by '\n').
    /// When the deduplicated list exceeds the budget, deterministically round-robins across distinct tool-type
    /// prefixes (before ':') in first-appearance order, sampling head and tail alternately within each type so both
    /// initial investigation and final verification commands survive truncation.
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
        var deques = new Dictionary<string, ToolIndexDeque>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < deduped.Count; i++)
        {
            var type = ToolTypeOf(deduped[i]);
            if (!deques.TryGetValue(type, out var deque))
            {
                deque = new ToolIndexDeque();
                deques[type] = deque;
                groupOrder.Add(type);
            }
            deque.Add(i);
        }

        var selectedIndices = new List<int>();
        var usedChars = 0;
        var anyPopped = true;
        while (anyPopped)
        {
            anyPopped = false;
            foreach (var type in groupOrder)
            {
                var deque = deques[type];
                if (!deque.HasMore)
                    continue;
                anyPopped = true;
                var idx = deque.PopAlternating();
                var text = deduped[idx];
                var needed = (selectedIndices.Count > 0 ? 1 : 0) + text.Length;
                if (usedChars + needed <= MaxToolFtsLength)
                {
                    selectedIndices.Add(idx);
                    usedChars += needed;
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

    internal static ParsedTranscriptLine? ToParsedLine(JsonElement record, int lineNumber, string? role, string? normalizedTs)
    {
        if (record.ValueKind != JsonValueKind.Object || role is null or "meta")
            return null;
        if (role == "tool")
        {
            var summary = record.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()?.Trim() ?? "" : "";
            return new ParsedTranscriptLine(lineNumber, "tool", normalizedTs, summary);
        }
        if (role is "user" or "assistant")
        {
            var words = record.TryGetProperty("text", out var said) && said.ValueKind == JsonValueKind.String
                ? said.GetString()?.Trim() ?? ""
                : "";
            return new ParsedTranscriptLine(lineNumber, role, normalizedTs, words);
        }
        if (role.Length > 0 && record.TryGetProperty("text", out var otherText) && otherText.ValueKind == JsonValueKind.String)
        {
            var words = otherText.GetString()?.Trim() ?? "";
            return new ParsedTranscriptLine(lineNumber, role, normalizedTs, words);
        }
        return null;
    }

    private static ParsedTranscriptLine? ParseLine(string line, int lineNumber)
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
            return ToParsedLine(record, lineNumber, role, ts);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
