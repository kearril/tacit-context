using System.Text.Json.Serialization;

namespace TacitContext.Cli;

internal sealed record CheckReply(
    string Path,
    bool Ok,
    IReadOnlyList<string> ConfigProblems,
    IReadOnlyList<string> Problems);

internal sealed record CliRestartReply(
    bool Restarted,
    string Message,
    string? Problem);

// Source-generated JSON contracts for CLI-local --json outputs so PublishTrimmed never relies on reflection.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CheckReply))]
[JsonSerializable(typeof(CliRestartReply))]
internal sealed partial class CliJson : JsonSerializerContext;
