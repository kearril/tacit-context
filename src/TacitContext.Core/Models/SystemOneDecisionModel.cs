using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace TacitContext.Core.Models;

internal sealed class SystemOneDecisionModel(ModelClient client, ModelConfig config)
{
    private const string QuestionId = "q";

    // A choice over sixteen whole chunks takes the model a while to read.
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(15);

    public Task<IReadOnlyDictionary<string, double>?> ChooseAsync(
        string state, string instructions, IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken) =>
        client.SendAsync(
            ModelRole.Decision,
            AttemptTimeout,
            () => ModelRequest.Post(config, Body(config, state, instructions, options)),
            (response, token) => ReadAnswerAsync(config.Provider, response, answer => ReadChoice(answer, options.Keys), token),
            cancellationToken);

    public static Task<ProbeResult> ProbeAsync(ModelProbe probe, ModelConfig settings, CancellationToken cancellationToken) =>
        probe.SendAsync(
            ModelRole.Decision,
            settings.Model,
            () => ModelRequest.Post(settings, Body(settings, ProbeInputs.DecisionState, ProbeInputs.DecisionInstructions, ProbeInputs.DecisionOptions)),
            (response, token) => ReadAnswerAsync(settings.Provider, response, answer => ReadChoice(answer, ProbeInputs.DecisionOptions.Keys), token),
            cancellationToken);

    private static JsonObject Body(ModelConfig settings, string state, string instructions, IReadOnlyDictionary<string, string> options)
    {
        var criteria = new JsonObject();
        foreach (var (key, text) in options)
            criteria[key] = text;
        return new JsonObject
        {
            ["model"] = settings.Model,
            ["state"] = state,
            ["questions"] = new JsonObject
            {
                [QuestionId] = new JsonObject { ["type"] = "choice", ["instructions"] = instructions, ["criteria"] = criteria },
            },
        };
    }

    private static async Task<IReadOnlyDictionary<string, double>?> ReadAnswerAsync(
        ModelProvider provider, HttpResponseMessage response, Func<JsonObject, IReadOnlyDictionary<string, double>?> read, CancellationToken cancellationToken)
    {
        var reply = provider == ModelProvider.Cloudflare
            ? (await response.Content.ReadFromJsonAsync(ModelRequest.Json.For<CloudflareEnvelope<JsonObject>>(), cancellationToken))?.Answer
            : await response.Content.ReadFromJsonAsync(ModelRequest.Json.For<JsonObject>(), cancellationToken);
        return reply?["answers"]?[QuestionId] is JsonObject answer ? read(answer) : null;
    }

    private static IReadOnlyDictionary<string, double>? ReadChoice(JsonObject answer, IEnumerable<string> keys)
    {
        if (answer["probabilities"] is not JsonObject probabilities)
            return null;
        var result = new Dictionary<string, double>();
        foreach (var key in keys)
        {
            if (probabilities[key] is not JsonValue value || !value.TryGetValue<double>(out var probability))
                return null;
            result[key] = probability;
        }
        return result;
    }
}
