using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace TacitContext.Core.Models;

internal sealed class EmbeddingModel(ModelClient client, ModelConfig config)
{
    public const int BatchSize = 32;

    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);

    public static Task<ProbeResult> ProbeAsync(ModelProbe probe, ModelConfig settings, CancellationToken cancellationToken) =>
        probe.SendAsync(
            ModelRole.Embedding,
            settings.Model,
            () => ModelRequest.Post(settings, new Request(settings.Model, [ProbeInputs.Sentence])),
            (response, token) => ReadVectorsAsync(response, 1, token),
            cancellationToken);

    public async Task<float[][]?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (texts.Count == 0)
            return [];
        var vectors = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(BatchSize))
        {
            var answer = await client.SendAsync(
                ModelRole.Embedding,
                AttemptTimeout,
                () => ModelRequest.Post(config, new Request(config.Model, batch)),
                (response, token) => ReadVectorsAsync(response, batch.Length, token),
                cancellationToken);
            if (answer is null)
                return null;
            vectors.AddRange(answer);
        }

        // Vectors of different lengths cannot be compared with each other.
        if (vectors.Any(vector => vector.Length != vectors[0].Length))
        {
            client.Unusable(ModelRole.Embedding, "answered vectors of different lengths");
            return null;
        }
        return [.. vectors];
    }

    private static async Task<List<float[]>?> ReadVectorsAsync(HttpResponseMessage response, int count, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadFromJsonAsync(ModelRequest.Json.For<Response>(), cancellationToken);
        var data = body?.Data?.OrderBy(item => item.Index).Select(item => item.Embedding).ToList();
        if (data is null || data.Count != count || data.Any(vector => vector is not { Length: > 0 } || vector.Length != data[0]!.Length))
            return null;
        return data!;
    }

    internal sealed record Request(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] IReadOnlyList<string> Input);

    internal sealed record Response([property: JsonPropertyName("data")] IReadOnlyList<EmbeddingItem>? Data);

    internal sealed record EmbeddingItem(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("embedding")] float[]? Embedding);
}
