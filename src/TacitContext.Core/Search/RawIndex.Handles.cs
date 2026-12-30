using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using TacitContext.Core.Configuration;
using TacitContext.Core.Service;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Search;

internal readonly record struct ParsedRawTarget(string BareId, int? LineFrom, int? LineTo)
{
    public bool HasLineRange => LineFrom.HasValue;

    public bool IsSingleLine => LineFrom.HasValue && LineTo.HasValue && LineFrom.Value == LineTo.Value;
}

internal sealed record RawIdCandidate(string CanonicalId, string ShortId, string? Date, string? Title);

internal enum RawIdResolutionKind
{
    Found,
    NotFound,
    Ambiguous,
    Invalid,
}

internal sealed record RawIdResolution(
    RawIdResolutionKind Kind,
    string? CanonicalId = null,
    IReadOnlyList<RawIdCandidate>? Candidates = null);

/// <summary>Short-id SHA-256 prefix resolution, disambiguation and raw_exchanges outline/turn-bound caches.</summary>
internal sealed partial class RawIndex
{
    internal const int DefaultShortIdLength = 8;
    internal const int MinShortIdPrefixLength = 6;

    /// <summary>Whether <paramref name="bare"/> is a hex short-id prefix of length 6..64.</summary>
    public static bool IsShortHexPrefix(string bare)
    {
        if (bare.Length is < MinShortIdPrefixLength or > 64)
            return false;
        foreach (var c in bare)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Validates and parses a raw transcript target ([raw:]machine/client/YYYY-MM/session or 6+ hex prefix),
    /// with optional <c>#L&lt;from&gt;[-&lt;to&gt;]</c> line range when <paramref name="allowLineRange"/> is true.
    /// </summary>
    public static bool TryParseRawTarget(
        string? input,
        bool allowLineRange,
        out ParsedRawTarget target,
        [NotNullWhen(false)] out string? error,
        string? lineRangeSubject = null)
    {
        target = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "The transcript id is empty.";
            return false;
        }

        var bare = input.Trim();
        if (bare.StartsWith("raw:", StringComparison.Ordinal))
            bare = bare[4..];

        int? lineFrom = null;
        int? lineTo = null;
        var hash = bare.IndexOf('#');
        if (hash >= 0)
        {
            if (!allowLineRange)
            {
                error = $"{lineRangeSubject ?? "This command"} does not accept a #L line range.";
                return false;
            }

            var fragment = bare[hash..];
            bare = bare[..hash];
            var match = LineRangeFragment().Match(fragment);
            if (!match.Success
                || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                || start < 1)
            {
                error = $"\"{fragment}\" is not a valid line range (use #L<from> or #L<from>-<to>).";
                return false;
            }

            var end = start;
            if (match.Groups[2].Success)
            {
                if (!int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out end) || end < start)
                {
                    error = $"\"{fragment}\" is not a valid line range (end must be >= start).";
                    return false;
                }
            }

            lineFrom = start;
            lineTo = end;
        }

        if (bare.Length == 0 || (!ContextReads.IsSafeRawId(bare) && !IsShortHexPrefix(bare)))
        {
            error = $"\"{input}\" is not a valid transcript id (expected [raw:]machine/client/YYYY-MM/session or a hex prefix of at least 6 characters).";
            return false;
        }

        target = new ParsedRawTarget(bare, lineFrom, lineTo);
        error = null;
        return true;
    }

    [GeneratedRegex(@"^#L(\d+)(?:-(\d+))?$")]
    private static partial Regex LineRangeFragment();

    /// <summary>
    /// Resolves a raw transcript identifier: 4-segment canonical paths pass through without consulting the index,
    /// while hex prefixes of length >= 6 are matched against raw_sessions.id_hash.
    /// </summary>
    public RawIdResolution ResolveRawId(string input, TimeZoneInfo zone)
    {
        var bare = input.Trim();
        if (bare.StartsWith("raw:", StringComparison.Ordinal))
            bare = bare[4..];
        if (bare.Length == 0)
            return new RawIdResolution(RawIdResolutionKind.Invalid);

        if (bare.Contains('/', StringComparison.Ordinal))
            return ContextReads.IsSafeRawId(bare)
                ? new RawIdResolution(RawIdResolutionKind.Found, bare)
                : new RawIdResolution(RawIdResolutionKind.Invalid);

        if (!IsShortHexPrefix(bare))
            return new RawIdResolution(RawIdResolutionKind.Invalid);

        var prefix = bare.ToLowerInvariant();
        lock (_gate)
        {
            var matches = new List<(string Id, string IdHash, string Started, string Ended, string Title)>();
            using (var reader = _connection.ExecuteReader(
                "SELECT id, id_hash, started, ended, title FROM raw_sessions WHERE id_hash >= @lo AND id_hash <= @hi ORDER BY ended DESC, id ASC",
                new { lo = prefix, hi = prefix + "z" }))
            {
                while (reader.Read())
                {
                    matches.Add((
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        reader.GetString(4)));
                }
            }

            if (matches.Count == 0)
                return new RawIdResolution(RawIdResolutionKind.NotFound);
            if (matches.Count == 1)
                return new RawIdResolution(RawIdResolutionKind.Found, matches[0].Id);

            var hashes = matches.Select(m => m.IdHash).ToList();
            var candidates = matches
                .Select(m => new RawIdCandidate(
                    m.Id,
                    ShortestUniquePrefix(m.IdHash, hashes, DefaultShortIdLength),
                    RawTimeRange.FormatSessionDate(m.Started, m.Ended, zone),
                    m.Title.Length > 0 ? m.Title : null))
                .ToList();
            return new RawIdResolution(RawIdResolutionKind.Ambiguous, Candidates: candidates);
        }
    }

    public static string FormatAmbiguousIdMessage(string input, IReadOnlyList<RawIdCandidate> candidates)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Ambiguous transcript prefix \"{input}\" matches {candidates.Count} sessions:\n");
        foreach (var candidate in candidates)
        {
            text.Append("  raw:").Append(candidate.ShortId);
            if (candidate.Date is { Length: > 0 } date)
                text.Append("  ").Append(date);
            if (candidate.Title is { Length: > 0 } title)
                text.Append("  ").Append(title);
            text.Append('\n');
        }
        text.Append("Use a longer prefix or the full canonical id.");
        return text.ToString();
    }

    /// <summary>Shortest unique lowercase hex prefix (>= 8 chars) for a single canonical transcript id.</summary>
    public string ShortIdOf(string canonicalId)
    {
        lock (_gate)
            return ShortIdOfLocked(canonicalId);
    }

    /// <summary>Shortest unique lowercase hex prefixes (>= 8 chars) for a batch of canonical transcript ids.</summary>
    public Dictionary<string, string> ShortIds(IReadOnlyCollection<string> canonicalIds)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (canonicalIds.Count == 0)
            return result;

        var unique = new List<(string Id, string Hash)>(canonicalIds.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in canonicalIds)
        {
            if (seen.Add(id))
                unique.Add((id, ContentHash.Of(id)));
        }

        lock (_gate)
        {
            if (unique.Count > 16)
            {
                // Single covering-index scan avoids N+1 SQLite round-trips when listing large transcript libraries.
                var allHashes = new List<string>();
                using (var reader = _connection.ExecuteReader("SELECT id_hash FROM raw_sessions ORDER BY id_hash"))
                {
                    while (reader.Read())
                        allHashes.Add(reader.GetString(0));
                }

                foreach (var (id, hash) in unique)
                    result[id] = ShortestUniquePrefixInSorted(hash, allHashes, DefaultShortIdLength);
                return result;
            }

            var buckets = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (id, hash) in unique)
            {
                var p8 = hash[..DefaultShortIdLength];
                if (!buckets.TryGetValue(p8, out var peerHashes))
                {
                    peerHashes = QueryHashBucketLocked(p8);
                    buckets[p8] = peerHashes;
                }
                result[id] = ShortestUniquePrefix(hash, peerHashes, DefaultShortIdLength);
            }
            return result;
        }
    }

    private static string ShortestUniquePrefixInSorted(string hash, List<string> sortedHashes, int minLength)
    {
        if (sortedHashes.Count == 0)
            return hash[..Math.Min(hash.Length, minLength)];

        var idx = sortedHashes.BinarySearch(hash, StringComparer.Ordinal);
        var required = minLength;

        var left = idx >= 0 ? idx - 1 : (~idx) - 1;
        while (left >= 0 && string.Equals(sortedHashes[left], hash, StringComparison.Ordinal))
            left--;
        if (left >= 0)
            required = Math.Max(required, CommonPrefixLength(hash, sortedHashes[left]) + 1);

        var right = idx >= 0 ? idx + 1 : ~idx;
        while (right < sortedHashes.Count && string.Equals(sortedHashes[right], hash, StringComparison.Ordinal))
            right++;
        if (right < sortedHashes.Count)
            required = Math.Max(required, CommonPrefixLength(hash, sortedHashes[right]) + 1);

        return hash[..Math.Min(hash.Length, required)];
    }

    private static int CommonPrefixLength(string a, string b)
    {
        var max = Math.Min(a.Length, b.Length);
        var common = 0;
        while (common < max && a[common] == b[common])
            common++;
        return common;
    }

    private string ShortIdOfLocked(string canonicalId)
    {
        var hash = ContentHash.Of(canonicalId);
        var peerHashes = QueryHashBucketLocked(hash[..DefaultShortIdLength]);
        return ShortestUniquePrefix(hash, peerHashes, DefaultShortIdLength);
    }

    private List<string> QueryHashBucketLocked(string prefix8)
    {
        var list = new List<string>();
        using var reader = _connection.ExecuteReader(
            "SELECT id_hash FROM raw_sessions WHERE id_hash >= @lo AND id_hash <= @hi",
            new { lo = prefix8, hi = prefix8 + "z" });
        while (reader.Read())
            list.Add(reader.GetString(0));
        return list;
    }

    private static string ShortestUniquePrefix(string hash, IReadOnlyList<string> peers, int minLength)
    {
        var required = minLength;
        foreach (var other in peers)
        {
            if (string.Equals(other, hash, StringComparison.Ordinal))
                continue;
            var common = 0;
            var max = Math.Min(hash.Length, other.Length);
            while (common < max && hash[common] == other[common])
                common++;
            if (common + 1 > required)
                required = common + 1;
        }
        return hash[..Math.Min(hash.Length, required)];
    }

    /// <summary>
    /// Returns the cached outline from raw_sessions + raw_exchanges when the file content hash matches the indexed
    /// snapshot; otherwise returns null so the caller falls back to direct JSONL scanning.
    /// </summary>
    public RawOutline? TryGetRawOutline(string canonicalId, string contentHash)
    {
        lock (_gate)
        {
            var indexedHash = _connection.ExecuteScalar<string?>(
                "SELECT hash FROM raw_sessions WHERE id = @id",
                new { id = canonicalId });
            if (!string.Equals(indexedHash, contentHash, StringComparison.Ordinal))
                return null;

            RawSessionRow? session = null;
            using (var reader = _connection.ExecuteReader(
                "SELECT id, id_hash, machine, client, cwd, title, started, ended, entries FROM raw_sessions WHERE id = @id",
                new { id = canonicalId }))
            {
                if (reader.Read())
                    session = ReadRawSessionRow(reader);
            }
            if (session is null)
                return null;

            var turns = new List<RawOutlineTurn>();
            using (var reader = _connection.ExecuteReader(
                """
                SELECT turn, line_from, line_to, ts, user_preview, assistant_preview, assistant_chars, tool_count
                FROM raw_exchanges
                WHERE source = @id
                ORDER BY turn ASC
                """,
                new { id = canonicalId }))
            {
                while (reader.Read())
                {
                    var ts = reader.GetString(3);
                    turns.Add(new RawOutlineTurn(
                        reader.GetInt32(0),
                        reader.GetInt32(1),
                        reader.GetInt32(2),
                        ts.Length > 0 ? ts : null,
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5),
                        reader.GetInt32(6),
                        reader.GetInt32(7)));
                }
            }

            return new RawOutline(
                canonicalId,
                session.Entries,
                turns.Count,
                session.Title.Length > 0 ? session.Title : null,
                session.Cwd.Length > 0 ? session.Cwd : null,
                turns,
                ShortIdOfLocked(canonicalId));
        }
    }

    /// <summary>
    /// Returns cached 1-based turn spans from raw_exchanges when the file content hash matches the indexed snapshot;
    /// otherwise returns null so the caller falls back to direct JSONL scanning.
    /// </summary>
    public IReadOnlyList<TurnSpan>? TryGetRawTurnBounds(string canonicalId, string contentHash)
    {
        lock (_gate)
        {
            var indexedHash = _connection.ExecuteScalar<string?>(
                "SELECT hash FROM raw_sessions WHERE id = @id",
                new { id = canonicalId });
            if (!string.Equals(indexedHash, contentHash, StringComparison.Ordinal))
                return null;

            var spans = new List<TurnSpan>();
            using (var reader = _connection.ExecuteReader(
                "SELECT line_from, line_to FROM raw_exchanges WHERE source = @id ORDER BY turn ASC",
                new { id = canonicalId }))
            {
                while (reader.Read())
                    spans.Add(new TurnSpan(reader.GetInt32(0), reader.GetInt32(1)));
            }
            return spans;
        }
    }
}
