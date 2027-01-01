using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dapper;

namespace TacitContext.Core.Search;

/// <summary>
/// Pre-normalized unit-vector math (4-way unrolled SIMD dot product), lightweight in-memory chunk metadata cache for
/// zero-JOIN FTS5 / pre-load pool selection, and 1 MB slab + free-list vector index with bounded per-session Top-K
/// selection. All access happens inside <see cref="RawIndex"/>'s lock.
/// </summary>
// SIMPLIFIED: single-process in-memory caches under RawIndex._gate; revisit if multiple processes write index.db/vectors.db concurrently.
internal sealed partial class RawIndex
{
    private const int VectorSlabCapacity = 256;

    private readonly InMemorySearchCache _searchCache = new();

    internal int VectorCacheLoadCount
    {
        get
        {
            lock (_gate)
                return _searchCache.VectorLoadCount;
        }
    }

    internal (int ActiveSlots, int TotalSlots, int FreeSlots) VectorCacheSlotStats
    {
        get
        {
            lock (_gate)
                return _searchCache.VectorSlotStats();
        }
    }

    /// <summary>
    /// Writes the L2-normalized unit vector of <paramref name="source"/> into <paramref name="destination"/>.
    /// Zero or non-finite vectors normalize to all zeros so dot products yield 0, matching exact cosine semantics.
    /// </summary>
    internal static void NormalizeUnit(ReadOnlySpan<float> source, Span<float> destination)
    {
        var normSq = DotProduct(source, source);
        if (normSq <= 0.0 || !double.IsFinite(normSq))
        {
            destination.Clear();
            return;
        }

        var invNorm = (float)(1.0 / Math.Sqrt(normSq));
        if (!float.IsFinite(invNorm))
        {
            destination.Clear();
            return;
        }

        var length = source.Length;
        var width = Vector<float>.Count;
        var scale = new Vector<float>(invNorm);
        var i = 0;
        for (; i <= length - width; i += width)
            (new Vector<float>(source.Slice(i, width)) * scale).CopyTo(destination.Slice(i, width));
        for (; i < length; i++)
            destination[i] = source[i] * invNorm;
    }

    internal static float[] NormalizeUnit(ReadOnlySpan<float> source)
    {
        var unit = new float[source.Length];
        NormalizeUnit(source, unit);
        return unit;
    }

    /// <summary>4-way unrolled SIMD dot product of two equal-length vectors.</summary>
    internal static double DotProduct(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var length = a.Length;
        var width = Vector<float>.Count;
        var stride = width * 4;
        ref var refA = ref MemoryMarshal.GetReference(a);
        ref var refB = ref MemoryMarshal.GetReference(b);
        var dot0 = Vector<float>.Zero;
        var dot1 = Vector<float>.Zero;
        var dot2 = Vector<float>.Zero;
        var dot3 = Vector<float>.Zero;
        nuint i = 0;
        var uLength = (nuint)length;
        var uWidth = (nuint)width;
        var uStride = (nuint)stride;

        if (uLength >= uStride)
        {
            var limit = uLength - uStride;
            for (; i <= limit; i += uStride)
            {
                dot0 += Vector.LoadUnsafe(ref refA, i) * Vector.LoadUnsafe(ref refB, i);
                dot1 += Vector.LoadUnsafe(ref refA, i + uWidth) * Vector.LoadUnsafe(ref refB, i + uWidth);
                dot2 += Vector.LoadUnsafe(ref refA, i + uWidth * 2) * Vector.LoadUnsafe(ref refB, i + uWidth * 2);
                dot3 += Vector.LoadUnsafe(ref refA, i + uWidth * 3) * Vector.LoadUnsafe(ref refB, i + uWidth * 3);
            }
        }

        var sumVec = (dot0 + dot1) + (dot2 + dot3);
        if (uLength >= uWidth)
        {
            var limit = uLength - uWidth;
            for (; i <= limit; i += uWidth)
                sumVec += Vector.LoadUnsafe(ref refA, i) * Vector.LoadUnsafe(ref refB, i);
        }

        double total = Vector.Sum(sumVec);
        for (; i < uLength; i++)
            total += (double)Unsafe.Add(ref refA, i) * Unsafe.Add(ref refB, i);
        return total;
    }

    private void EnsureChunkMetaLoadedLocked()
    {
        if (_searchCache.ChunkMetaLoaded)
            return;

        _searchCache.BeginChunkMetaLoad();
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT id, source, ordinal, line_from, line_to FROM chunks";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            _searchCache.UpsertChunkMeta(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4));
        }
        _searchCache.FinishChunkMetaLoad();
    }

    private void EnsureVectorCacheLoadedLocked()
    {
        if (_searchCache.VectorsLoaded)
            return;

        _searchCache.BeginVectorLoad();
        var dimText = VecMeta("embedding_dimensions");
        if (dimText is null || !int.TryParse(dimText, System.Globalization.CultureInfo.InvariantCulture, out var expectedDim) || expectedDim <= 0)
        {
            _searchCache.FinishVectorLoad();
            return;
        }

        var expectedBytes = expectedDim * sizeof(float);
        var byteBuffer = new byte[expectedBytes];
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT c.id, c.source, c.ordinal, c.line_from, c.line_to, v.vector FROM chunks c JOIN vec.vectors v ON v.hash = c.embed_hash";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var blobLength = reader.GetBytes(5, 0, null, 0, 0);
            if (blobLength != expectedBytes)
                continue;
            reader.GetBytes(5, 0, byteBuffer, 0, expectedBytes);
            _searchCache.UpsertVector(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                MemoryMarshal.Cast<byte, float>(byteBuffer));
        }

        _searchCache.FinishVectorLoad();
    }

    private void SyncSessionInSearchCacheLocked(
        string source,
        IReadOnlyList<(long ChunkId, int Ordinal, int? LineFrom, int? LineTo)> insertedChunks)
    {
        if (_searchCache.ChunkMetaLoaded)
        {
            _searchCache.RemoveChunkMetaSource(source);
            for (var i = 0; i < insertedChunks.Count; i++)
            {
                var c = insertedChunks[i];
                _searchCache.UpsertChunkMeta(c.ChunkId, source, c.Ordinal, c.LineFrom, c.LineTo);
            }
        }

        if (!_searchCache.VectorsLoaded)
            return;

        _searchCache.RemoveVectorSource(source);

        var dimText = VecMeta("embedding_dimensions");
        if (dimText is null || !int.TryParse(dimText, System.Globalization.CultureInfo.InvariantCulture, out var expectedDim) || expectedDim <= 0)
            return;

        var expectedBytes = expectedDim * sizeof(float);
        var byteBuffer = new byte[expectedBytes];
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT c.id, c.ordinal, c.line_from, c.line_to, v.vector FROM chunks c JOIN vec.vectors v ON v.hash = c.embed_hash WHERE c.source = @source";
        command.Parameters.AddWithValue("@source", source);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var blobLength = reader.GetBytes(4, 0, null, 0, 0);
            if (blobLength != expectedBytes)
                continue;
            reader.GetBytes(4, 0, byteBuffer, 0, expectedBytes);
            _searchCache.UpsertVector(
                reader.GetInt64(0),
                source,
                reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                MemoryMarshal.Cast<byte, float>(byteBuffer));
        }
    }

    private void UpsertStoredVectorsInCacheLocked(IReadOnlyList<(string Hash, float[] UnitVector)> unitVectors)
    {
        if (!_searchCache.VectorsLoaded || unitVectors.Count == 0)
            return;

        var byHash = new Dictionary<string, float[]>(unitVectors.Count, StringComparer.Ordinal);
        foreach (var (hash, vec) in unitVectors)
            byHash[hash] = vec;

        using var reader = _connection.ExecuteReader(
            "SELECT id, source, ordinal, line_from, line_to, embed_hash FROM chunks WHERE embed_hash IN @hashes",
            new { hashes = byHash.Keys.ToArray() });
        while (reader.Read())
        {
            var hash = reader.GetString(5);
            if (byHash.TryGetValue(hash, out var unitVector))
            {
                _searchCache.UpsertVector(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    unitVector);
            }
        }
    }

    internal readonly record struct ChunkMetaEntry(int SourceId, int Ordinal, int? LineFrom, int? LineTo);

    private sealed class InMemorySearchCache
    {
        private struct VectorSlotMeta
        {
            public long ChunkId;
            public int SourceId;
            public int Ordinal;
            public int SingleLine;
            public bool Active;
        }

        private readonly record struct ScoredCandidate(long ChunkId, int SourceId, int Ordinal, int SingleLine, double Score);

        private struct Top3SessionBucket
        {
            public int Generation;
            public int Count;
            public ScoredCandidate Best0;
            public ScoredCandidate Best1;
            public ScoredCandidate Best2;
        }

        // Shared source interning table.
        private readonly List<string> _sources = [];
        private readonly Dictionary<string, int> _sourceIds = new(StringComparer.Ordinal);

        // Lightweight chunk metadata for zero-JOIN FTS5 ranking and pre-load pool selection.
        private readonly Dictionary<long, ChunkMetaEntry> _chunkMeta = new();
        private readonly List<List<long>> _chunkIdsBySource = [];

        // 1 MB paged unit-vector slabs + free list.
        private int _dimensions;
        private readonly List<float[]> _slabs = [];
        private readonly List<VectorSlotMeta> _slots = [];
        private readonly Stack<int> _freeSlots = new();
        private readonly List<List<int>> _vectorSlotsBySource = [];
        private readonly HashSet<long> _vectorChunkIds = [];

        // Reusable query scratch buffers (protected by RawIndex._gate).
        private float[] _queryUnit = [];
        private int[] _sourceFilterGen = [];
        private int _filterGeneration;
        private Top3SessionBucket[] _top3Buckets = [];
        private int _searchGeneration;
        private readonly List<int> _touchedSources = [];
        private ScoredCandidate[] _heap = [];
        private long[] _topKIds = [];

        public bool ChunkMetaLoaded { get; private set; }

        public bool VectorsLoaded { get; private set; }

        public int VectorLoadCount { get; private set; }

        public (int ActiveSlots, int TotalSlots, int FreeSlots) VectorSlotStats() =>
            (_vectorChunkIds.Count, _slots.Count, _freeSlots.Count);

        public string SourceOf(int sourceId) => _sources[sourceId];

        public bool TryGetChunkMeta(long chunkId, out ChunkMetaEntry meta) => _chunkMeta.TryGetValue(chunkId, out meta);

        public void BeginChunkMetaLoad()
        {
            _chunkMeta.Clear();
            for (var i = 0; i < _chunkIdsBySource.Count; i++)
                _chunkIdsBySource[i].Clear();
        }

        public void FinishChunkMetaLoad() => ChunkMetaLoaded = true;

        public void BeginVectorLoad()
        {
            ClearVectorStorage();
            VectorLoadCount++;
        }

        public void FinishVectorLoad() => VectorsLoaded = true;

        public void InvalidateVectors()
        {
            VectorsLoaded = false;
            ClearVectorStorage();
        }

        public void InvalidateAll()
        {
            ChunkMetaLoaded = false;
            VectorsLoaded = false;
            _chunkMeta.Clear();
            _chunkIdsBySource.Clear();
            ClearVectorStorage();
            _sources.Clear();
            _sourceIds.Clear();
        }

        private void ClearVectorStorage()
        {
            _dimensions = 0;
            _slabs.Clear();
            _slots.Clear();
            _freeSlots.Clear();
            for (var i = 0; i < _vectorSlotsBySource.Count; i++)
                _vectorSlotsBySource[i].Clear();
            _vectorChunkIds.Clear();
        }

        private int InternSource(string source)
        {
            if (_sourceIds.TryGetValue(source, out var sourceId))
                return sourceId;
            sourceId = _sources.Count;
            _sources.Add(source);
            _sourceIds[source] = sourceId;
            _chunkIdsBySource.Add([]);
            _vectorSlotsBySource.Add([]);
            return sourceId;
        }

        public void UpsertChunkMeta(long chunkId, string source, int ordinal, int? lineFrom, int? lineTo)
        {
            var sourceId = InternSource(source);
            if (!_chunkMeta.ContainsKey(chunkId))
                _chunkIdsBySource[sourceId].Add(chunkId);
            _chunkMeta[chunkId] = new ChunkMetaEntry(sourceId, ordinal, lineFrom, lineTo);
        }

        public void RemoveChunkMetaSource(string source)
        {
            if (!_sourceIds.TryGetValue(source, out var sourceId))
                return;
            var list = _chunkIdsBySource[sourceId];
            for (var i = 0; i < list.Count; i++)
                _chunkMeta.Remove(list[i]);
            list.Clear();
        }

        public void RemoveVectorSource(string source)
        {
            if (!_sourceIds.TryGetValue(source, out var sourceId))
                return;
            var list = _vectorSlotsBySource[sourceId];
            for (var i = 0; i < list.Count; i++)
            {
                var slotIndex = list[i];
                var meta = _slots[slotIndex];
                if (!meta.Active)
                    continue;
                _vectorChunkIds.Remove(meta.ChunkId);
                meta.Active = false;
                _slots[slotIndex] = meta;
                _freeSlots.Push(slotIndex);
            }
            list.Clear();
        }

        private static int SingleLineKey(int? lineFrom, int? lineTo) =>
            lineFrom is { } line and > 0 && lineTo == line ? line : 0;

        public void UpsertVector(long chunkId, string source, int ordinal, int? lineFrom, int? lineTo, ReadOnlySpan<float> unitVector)
        {
            if (unitVector.Length == 0)
                return;

            if (_dimensions == 0)
                _dimensions = unitVector.Length;
            else if (_dimensions != unitVector.Length)
            {
                InvalidateVectors();
                return;
            }

            if (!_vectorChunkIds.Add(chunkId))
                return;

            var sourceId = InternSource(source);
            var singleLine = SingleLineKey(lineFrom, lineTo);

            int slotIndex;
            if (_freeSlots.Count > 0)
            {
                slotIndex = _freeSlots.Pop();
                _slots[slotIndex] = new VectorSlotMeta
                {
                    ChunkId = chunkId,
                    SourceId = sourceId,
                    Ordinal = ordinal,
                    SingleLine = singleLine,
                    Active = true,
                };
            }
            else
            {
                slotIndex = _slots.Count;
                var slabIndex = slotIndex / VectorSlabCapacity;
                if (slabIndex >= _slabs.Count)
                    _slabs.Add(new float[VectorSlabCapacity * _dimensions]);
                _slots.Add(new VectorSlotMeta
                {
                    ChunkId = chunkId,
                    SourceId = sourceId,
                    Ordinal = ordinal,
                    SingleLine = singleLine,
                    Active = true,
                });
            }

            var targetSlab = _slabs[slotIndex / VectorSlabCapacity];
            var offset = (slotIndex % VectorSlabCapacity) * _dimensions;
            unitVector.CopyTo(targetSlab.AsSpan(offset, _dimensions));
            _vectorSlotsBySource[sourceId].Add(slotIndex);
        }

        public (bool UseFilter, int FilterGen, bool MatchedAny) PrepareFilter(HashSet<string>? allowedSources)
        {
            if (allowedSources is null)
                return (false, 0, true);
            if (allowedSources.Count == 0 || _sources.Count == 0)
                return (true, 0, false);

            EnsureCapacity(ref _sourceFilterGen, _sources.Count);
            var gen = NextGeneration(ref _filterGeneration, _sourceFilterGen);
            var matchedAny = false;
            foreach (var source in allowedSources)
            {
                if (_sourceIds.TryGetValue(source, out var sid))
                {
                    _sourceFilterGen[sid] = gen;
                    matchedAny = true;
                }
            }
            return (true, gen, matchedAny);
        }

        public bool IsSourceAllowed(int sourceId, bool useFilter, int filterGen) =>
            !useFilter || (sourceId < _sourceFilterGen.Length && _sourceFilterGen[sourceId] == filterGen);

        public void BeginChannelTopK()
        {
            EnsureCapacity(ref _top3Buckets, _sources.Count);
            if (++_searchGeneration == int.MaxValue)
            {
                Array.Clear(_top3Buckets);
                _searchGeneration = 1;
            }
            _touchedSources.Clear();
        }

        public void ConsiderChannelHit(long chunkId, int sourceId, int ordinal, int? lineFrom, int? lineTo, double score) =>
            ConsiderChannelHit(chunkId, sourceId, ordinal, SingleLineKey(lineFrom, lineTo), score);

        private void ConsiderChannelHit(long chunkId, int sourceId, int ordinal, int singleLine, double score)
        {
            var cand = new ScoredCandidate(chunkId, sourceId, ordinal, singleLine, score);
            ref var bucket = ref _top3Buckets[sourceId];
            if (bucket.Generation != _searchGeneration)
            {
                bucket.Generation = _searchGeneration;
                bucket.Count = 1;
                bucket.Best0 = cand;
                _touchedSources.Add(sourceId);
                return;
            }

            InsertTop3(ref bucket, cand);
        }

        public ReadOnlySpan<long> FinishChannelTopK(int count)
        {
            if (count <= 0 || _touchedSources.Count == 0)
                return [];

            if (_heap.Length < count)
                _heap = new ScoredCandidate[count];
            var heapCount = 0;

            for (var i = 0; i < _touchedSources.Count; i++)
            {
                ref readonly var bucket = ref _top3Buckets[_touchedSources[i]];
                PushTopKHeap(ref heapCount, count, bucket.Best0);
                if (bucket.Count >= 2)
                    PushTopKHeap(ref heapCount, count, bucket.Best1);
                if (bucket.Count >= 3)
                    PushTopKHeap(ref heapCount, count, bucket.Best2);
            }

            return ExtractSortedIds(heapCount);
        }

        public ReadOnlySpan<long> SearchVectorsTopK(float[] query, bool useFilter, int filterGen, int count)
        {
            if (count <= 0 || _dimensions == 0 || _dimensions != query.Length || _vectorChunkIds.Count == 0)
                return [];

            if (_queryUnit.Length != _dimensions)
                _queryUnit = new float[_dimensions];
            NormalizeUnit(query, _queryUnit);
            var querySpan = _queryUnit.AsSpan();

            BeginChannelTopK();

            var dim = _dimensions;
            var slotsSpan = CollectionsMarshal.AsSpan(_slots);
            var totalSlots = slotsSpan.Length;
            for (var slabIdx = 0; slabIdx < _slabs.Count; slabIdx++)
            {
                var slabSpan = _slabs[slabIdx].AsSpan();
                var baseSlot = slabIdx * VectorSlabCapacity;
                var limit = Math.Min(VectorSlabCapacity, totalSlots - baseSlot);
                for (var local = 0; local < limit; local++)
                {
                    ref readonly var slot = ref slotsSpan[baseSlot + local];
                    if (!slot.Active)
                        continue;
                    if (useFilter && _sourceFilterGen[slot.SourceId] != filterGen)
                        continue;

                    var sim = DotProduct(slabSpan.Slice(local * dim, dim), querySpan);
                    ConsiderChannelHit(slot.ChunkId, slot.SourceId, slot.Ordinal, slot.SingleLine, sim);
                }
            }

            return FinishChannelTopK(count);
        }

        private static void InsertTop3(ref Top3SessionBucket bucket, ScoredCandidate cand)
        {
            // Continuations split from one oversized line share [L, L]; compete in-place on a single slot so they
            // cannot consume all 3 per-session channel slots and evict other turns.
            if (cand.SingleLine > 0)
            {
                if (bucket.Best0.SingleLine == cand.SingleLine)
                {
                    if (IsBetterSameSource(cand, bucket.Best0))
                        bucket.Best0 = cand;
                    return;
                }
                if (bucket.Count >= 2 && bucket.Best1.SingleLine == cand.SingleLine)
                {
                    if (IsBetterSameSource(cand, bucket.Best1))
                    {
                        bucket.Best1 = cand;
                        if (IsBetterSameSource(bucket.Best1, bucket.Best0))
                            (bucket.Best0, bucket.Best1) = (bucket.Best1, bucket.Best0);
                    }
                    return;
                }
                if (bucket.Count >= 3 && bucket.Best2.SingleLine == cand.SingleLine)
                {
                    if (IsBetterSameSource(cand, bucket.Best2))
                    {
                        bucket.Best2 = cand;
                        if (IsBetterSameSource(bucket.Best2, bucket.Best1))
                            (bucket.Best1, bucket.Best2) = (bucket.Best2, bucket.Best1);
                        if (IsBetterSameSource(bucket.Best1, bucket.Best0))
                            (bucket.Best0, bucket.Best1) = (bucket.Best1, bucket.Best0);
                    }
                    return;
                }
            }

            if (bucket.Count == 1)
            {
                if (IsBetterSameSource(cand, bucket.Best0))
                {
                    bucket.Best1 = bucket.Best0;
                    bucket.Best0 = cand;
                }
                else
                {
                    bucket.Best1 = cand;
                }
                bucket.Count = 2;
                return;
            }

            if (bucket.Count == 2)
            {
                if (IsBetterSameSource(cand, bucket.Best0))
                {
                    bucket.Best2 = bucket.Best1;
                    bucket.Best1 = bucket.Best0;
                    bucket.Best0 = cand;
                }
                else if (IsBetterSameSource(cand, bucket.Best1))
                {
                    bucket.Best2 = bucket.Best1;
                    bucket.Best1 = cand;
                }
                else
                {
                    bucket.Best2 = cand;
                }
                bucket.Count = 3;
                return;
            }

            if (!IsBetterSameSource(cand, bucket.Best2))
                return;

            if (IsBetterSameSource(cand, bucket.Best0))
            {
                bucket.Best2 = bucket.Best1;
                bucket.Best1 = bucket.Best0;
                bucket.Best0 = cand;
            }
            else if (IsBetterSameSource(cand, bucket.Best1))
            {
                bucket.Best2 = bucket.Best1;
                bucket.Best1 = cand;
            }
            else
            {
                bucket.Best2 = cand;
            }
        }

        // Min-heap of the top `capacity` best candidates: root (_heap[0]) is the WORST among kept items.
        private void PushTopKHeap(ref int heapCount, int capacity, ScoredCandidate cand)
        {
            if (heapCount < capacity)
            {
                var idx = heapCount++;
                _heap[idx] = cand;
                SiftUpWorst(idx);
                return;
            }

            if (IsBetter(cand, _heap[0]))
            {
                _heap[0] = cand;
                SiftDownWorst(0, heapCount);
            }
        }

        private ReadOnlySpan<long> ExtractSortedIds(int heapCount)
        {
            if (heapCount == 0)
                return [];

            if (_topKIds.Length < heapCount)
                _topKIds = new long[heapCount];
            var remaining = heapCount;
            for (var outIdx = heapCount - 1; outIdx >= 0; outIdx--)
            {
                _topKIds[outIdx] = _heap[0].ChunkId;
                remaining--;
                if (remaining > 0)
                {
                    _heap[0] = _heap[remaining];
                    SiftDownWorst(0, remaining);
                }
            }
            return _topKIds.AsSpan(0, heapCount);
        }

        private void SiftUpWorst(int idx)
        {
            while (idx > 0)
            {
                var parent = (idx - 1) >> 1;
                if (!IsWorse(_heap[idx], _heap[parent]))
                    break;
                (_heap[idx], _heap[parent]) = (_heap[parent], _heap[idx]);
                idx = parent;
            }
        }

        private void SiftDownWorst(int idx, int heapCount)
        {
            while (true)
            {
                var left = (idx << 1) + 1;
                if (left >= heapCount)
                    break;
                var right = left + 1;
                var worst = right < heapCount && IsWorse(_heap[right], _heap[left]) ? right : left;
                if (!IsWorse(_heap[worst], _heap[idx]))
                    break;
                (_heap[idx], _heap[worst]) = (_heap[worst], _heap[idx]);
                idx = worst;
            }
        }

        private static bool IsBetterSameSource(ScoredCandidate a, ScoredCandidate b) =>
            a.Score > b.Score || (a.Score == b.Score && a.Ordinal < b.Ordinal);

        private bool IsBetter(ScoredCandidate a, ScoredCandidate b)
        {
            if (a.Score != b.Score)
                return a.Score > b.Score;
            if (a.SourceId != b.SourceId)
                return string.CompareOrdinal(_sources[a.SourceId], _sources[b.SourceId]) < 0;
            return a.Ordinal < b.Ordinal;
        }

        private bool IsWorse(ScoredCandidate a, ScoredCandidate b) => IsBetter(b, a);

        private static void EnsureCapacity<T>(ref T[] array, int required)
        {
            if (array.Length >= required)
                return;
            var next = Math.Max(required, Math.Max(16, array.Length * 2));
            Array.Resize(ref array, next);
        }

        private static int NextGeneration(ref int generation, int[] array)
        {
            if (++generation == int.MaxValue)
            {
                Array.Clear(array);
                generation = 1;
            }
            return generation;
        }
    }
}
