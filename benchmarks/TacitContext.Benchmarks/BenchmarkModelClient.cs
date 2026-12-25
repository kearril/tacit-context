using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using TacitContext.Core;

namespace TacitContext.Benchmarks;

/// <summary>
/// The embedding and decision (System One) endpoints of the retrieval regression, with every answer cached in
/// <c>model-cache.db</c> so a rerun, such as another abstain threshold, makes no model calls. A failed call throws.
/// </summary>
internal sealed class BenchmarkModelClient : IDisposable
{
    private const string QuestionId = "q";

    // As the service: a decision attempt gets 15 s, so a slow answer counts as unanswered here too.
    private static readonly TimeSpan DecisionTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan EmbeddingTimeout = TimeSpan.FromSeconds(60);

    private readonly ModelEndpoint _embedding;
    private readonly ModelEndpoint _decision;
    private readonly string _embeddingEndpointKey;
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SqliteConnection? _db;
    private readonly Lock _dbGate = new();
    private int? _liveEmbeddingDimensions;

    public BenchmarkModelClient(ModelEndpoint embedding, ModelEndpoint decision, string cacheDir, bool noCache)
    {
        _embedding = embedding;
        _decision = decision;
        _embeddingEndpointKey = NormalizeEndpointUrl(embedding.Url);
        if (noCache)
            return;

        Directory.CreateDirectory(cacheDir);
        _db = new SqliteConnection($"Data Source={Path.Combine(cacheDir, "model-cache.db")};Pooling=False");
        _db.Open();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS embedding_cache (cache_key TEXT PRIMARY KEY, vector BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS choice_cache (cache_key TEXT PRIMARY KEY, probabilities_json TEXT NOT NULL);
            """;
        cmd.ExecuteNonQuery();
    }

    public int EmbeddingHits { get; private set; }
    public int EmbeddingMisses { get; private set; }
    public int DecisionHits { get; private set; }
    public int DecisionMisses { get; private set; }

    /// <summary>The time the decision calls that missed the cache took, retries included.</summary>
    public double DecisionMilliseconds { get; private set; }

    public void Dispose()
    {
        _http.Dispose();
        lock (_dbGate)
            _db?.Dispose();
    }

    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (texts.Count == 0)
            return [];

        var vectors = new float[texts.Count][];
        var cachedIndices = new List<int>();
        var missed = new List<string>();
        var missedSet = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < texts.Count; i++)
        {
            var key = EmbeddingCacheKey(texts[i]);
            if (TryReadCachedVector(key) is { } cached && (_liveEmbeddingDimensions is null || cached.Length == _liveEmbeddingDimensions))
            {
                vectors[i] = cached;
                cachedIndices.Add(i);
            }
            else if (missedSet.Add(texts[i]))
            {
                missed.Add(texts[i]);
            }
        }

        // If cached entries in one call disagree on dimension, invalidate and re-fetch them all.
        if (cachedIndices.Count > 1)
        {
            var firstDim = vectors[cachedIndices[0]].Length;
            if (cachedIndices.Any(idx => vectors[idx].Length != firstDim))
            {
                foreach (var idx in cachedIndices)
                {
                    DeleteEmbedding(EmbeddingCacheKey(texts[idx]));
                    vectors[idx] = null!;
                    if (missedSet.Add(texts[idx]))
                        missed.Add(texts[idx]);
                }
                cachedIndices.Clear();
            }
        }

        var fetched = new Dictionary<string, float[]>(StringComparer.Ordinal);
        if (missed.Count > 0)
            await FetchAndStoreBatchesAsync(missed, fetched, cancellationToken);

        // If the live endpoint returned a different dimension than cached hits in this batch, invalidate and re-fetch those hits.
        if (_liveEmbeddingDimensions is { } expectedDim && cachedIndices.Count > 0)
        {
            var staleTexts = new List<string>();
            var staleSet = new HashSet<string>(StringComparer.Ordinal);
            var validHits = new List<int>(cachedIndices.Count);
            foreach (var idx in cachedIndices)
            {
                if (vectors[idx].Length != expectedDim)
                {
                    DeleteEmbedding(EmbeddingCacheKey(texts[idx]));
                    vectors[idx] = null!;
                    if (staleSet.Add(texts[idx]))
                        staleTexts.Add(texts[idx]);
                }
                else
                {
                    validHits.Add(idx);
                }
            }
            cachedIndices = validHits;
            if (staleTexts.Count > 0)
                await FetchAndStoreBatchesAsync(staleTexts, fetched, cancellationToken);
        }

        EmbeddingHits += cachedIndices.Count;
        for (var i = 0; i < texts.Count; i++)
            vectors[i] ??= fetched[texts[i]];
        return vectors;
    }

    private async Task FetchAndStoreBatchesAsync(
        List<string> texts,
        Dictionary<string, float[]> fetched,
        CancellationToken cancellationToken)
    {
        foreach (var batch in texts.Chunk(128))
        {
            var answer = await FetchEmbeddingsAsync(batch, cancellationToken);
            var dim = answer[0].Length;
            if (dim == 0 || answer.Any(vector => vector.Length != dim))
                throw new InvalidOperationException("The embedding model answered vectors with empty or mismatched dimensions.");
            _liveEmbeddingDimensions = dim;
            for (var i = 0; i < batch.Length; i++)
            {
                fetched[batch[i]] = answer[i];
                Store(EmbeddingCacheKey(batch[i]), MemoryMarshal.AsBytes(answer[i].AsSpan()).ToArray());
            }
            EmbeddingMisses += batch.Length;
        }
    }

    private float[]? TryReadCachedVector(string key)
    {
        if (Cached(key) is not byte[] bytes || bytes.Length == 0 || bytes.Length % sizeof(float) != 0)
            return null;
        return MemoryMarshal.Cast<byte, float>(bytes.AsSpan()).ToArray();
    }

    private void DeleteEmbedding(string key)
    {
        lock (_dbGate)
        {
            if (_db is null)
                return;
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "DELETE FROM embedding_cache WHERE cache_key = $key";
            cmd.Parameters.AddWithValue("$key", key);
            cmd.ExecuteNonQuery();
        }
    }

    private string EmbeddingCacheKey(string text) => CacheKey(_embeddingEndpointKey, _embedding.Model, text);

    internal static string NormalizeEndpointUrl(Uri url)
    {
        var builder = new UriBuilder(url) { Fragment = "" };
        builder.Scheme = builder.Scheme.ToLowerInvariant();
        builder.Host = builder.Host.ToLowerInvariant();
        builder.Path = builder.Path.TrimEnd('/');
        return builder.Uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);
    }

    /// <summary>One choice question: the probability of each option key.</summary>
    public async Task<IReadOnlyDictionary<string, double>> ChooseAsync(
        string state, string instructions, IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken)
    {
        var criteria = new JsonObject();
        foreach (var (key, text) in options)
            criteria[key] = text;
        var payload = new JsonObject
        {
            ["model"] = _decision.Model,
            ["state"] = state,
            ["questions"] = new JsonObject
            {
                [QuestionId] = new JsonObject { ["type"] = "choice", ["instructions"] = instructions, ["criteria"] = criteria },
            },
        }.ToJsonString();
        var cacheKey = CacheKey(_decision.Model, _decision.Url.ToString(), payload);
        if (Cached(cacheKey, json: true) is string cached)
        {
            DecisionHits++;
            return JsonSerializer.Deserialize<Dictionary<string, double>>(cached)!;
        }

        DecisionMisses++;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var root = await PostAsync(_decision, payload, DecisionTimeout, cancellationToken);
        DecisionMilliseconds += watch.Elapsed.TotalMilliseconds;
        var answer = (_decision.Provider == ModelProvider.Cloudflare ? root["result"] ?? root : root)["answers"]?[QuestionId]?["probabilities"] as JsonObject
            ?? throw new InvalidOperationException($"The decision model's answer has no probabilities: {Clip(root.ToJsonString())}");
        var probabilities = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in options.Keys)
            probabilities[key] = answer[key] is JsonValue value && value.TryGetValue<double>(out var probability)
                ? probability
                : throw new InvalidOperationException($"The decision model's answer has no probability for option {key}.");
        Store(cacheKey, JsonSerializer.Serialize(probabilities));
        return probabilities;
    }

    private async Task<float[][]> FetchEmbeddingsAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var payload = new JsonObject
        {
            ["model"] = _embedding.Model,
            ["input"] = new JsonArray(texts.Select(text => (JsonNode)JsonValue.Create(text)).ToArray()),
        }.ToJsonString();
        var data = (await PostAsync(_embedding, payload, EmbeddingTimeout, cancellationToken))["data"]?.AsArray();
        if (data is null || data.Count != texts.Count)
            throw new InvalidOperationException($"The embedding model answered {data?.Count ?? 0} vectors for {texts.Count} texts.");
        var result = new float[texts.Count][];
        foreach (var item in data)
            result[item!["index"]!.GetValue<int>()] = item["embedding"]!.AsArray().Select(value => value!.GetValue<float>()).ToArray();
        return result;
    }

    /// <summary>Posts with up to three retries on a network failure, 429 or 5xx; a timeout or any other failure throws.</summary>
    private async Task<JsonObject> PostAsync(ModelEndpoint endpoint, string json, TimeSpan timeout, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, endpoint.Url) { Content = new StringContent(json, new UTF8Encoding(false), "application/json") };
            if (!string.IsNullOrEmpty(endpoint.ApiKey))
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.ApiKey);
            string? failure;
            using var attemptToken = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptToken.CancelAfter(timeout);
            try
            {
                using var response = await _http.SendAsync(message, attemptToken.Token);
                var body = await response.Content.ReadAsStringAsync(attemptToken.Token);
                if (response.IsSuccessStatusCode)
                    return JsonNode.Parse(body) as JsonObject ?? throw new InvalidOperationException($"{endpoint.Url} answered no JSON object: {Clip(body)}");
                failure = $"HTTP {(int)response.StatusCode}: {Clip(body)}";
                if ((int)response.StatusCode is not (429 or >= 500))
                    throw new InvalidOperationException($"{endpoint.Url} answered {failure}");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException($"{endpoint.Url} did not answer within {timeout.TotalSeconds:F0} s.");
            }
            catch (HttpRequestException e)
            {
                failure = e.Message;
            }

            if (attempt == 4)
                throw new InvalidOperationException($"{endpoint.Url} failed after {attempt} attempts: {failure}");
            await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), cancellationToken);
        }
    }

    private object? Cached(string key, bool json = false)
    {
        lock (_dbGate)
        {
            if (_db is null)
                return null;
            using var cmd = _db.CreateCommand();
            cmd.CommandText = json
                ? "SELECT probabilities_json FROM choice_cache WHERE cache_key = $key"
                : "SELECT vector FROM embedding_cache WHERE cache_key = $key";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar();
        }
    }

    private void Store(string key, object value)
    {
        lock (_dbGate)
        {
            if (_db is null)
                return;
            using var cmd = _db.CreateCommand();
            cmd.CommandText = value is string
                ? "INSERT OR REPLACE INTO choice_cache (cache_key, probabilities_json) VALUES ($key, $value)"
                : "INSERT OR REPLACE INTO embedding_cache (cache_key, vector) VALUES ($key, $value)";
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$value", value);
            cmd.ExecuteNonQuery();
        }
    }

    private static string Clip(string text) => text[..Math.Min(text.Length, 400)];

    private static string CacheKey(params string[] parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', parts))));
}
