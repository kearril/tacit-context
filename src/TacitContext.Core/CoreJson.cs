using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using TacitContext.Core.Models;

namespace TacitContext.Core;

// Source-generated JSON contracts for Core so serialization never relies on reflection under trimming.
[JsonSerializable(typeof(List<Sync.JournalEntry>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(EmbeddingModel.Request), TypeInfoPropertyName = "EmbeddingRequest")]
[JsonSerializable(typeof(EmbeddingModel.Response), TypeInfoPropertyName = "EmbeddingResponse")]
[JsonSerializable(typeof(CloudflareEnvelope<JsonObject>))]
[JsonSerializable(typeof(JsonObject))]
internal sealed partial class CoreJson : JsonSerializerContext;

internal static class JsonContracts
{
    public static JsonTypeInfo<T> For<T>(this JsonSerializerOptions options) => (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
}
