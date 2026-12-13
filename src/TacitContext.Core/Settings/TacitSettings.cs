namespace TacitContext.Core.Settings;

/// <summary>A client of this machine: its context file gets the managed block; its sessions are captured when a capture plugin command is configured.</summary>
internal sealed record ClientSettings(string Name, string ContextFile, string? SessionsDir, IReadOnlyList<string>? Capture);

/// <summary>
/// The v2 config.yaml of one machine, with defaults filled in and paths made absolute. Remotes are not here: each
/// repository's own git origin is the only source.
/// </summary>
internal sealed record TacitSettings
{
    public required string TacitHome { get; init; }

    /// <summary>The hash of the config.yaml text these settings were read from, to tell whether the file changed since.</summary>
    public required string ConfigHash { get; init; }

    public required int Port { get; init; }

    public IReadOnlyList<string> AllowedHosts { get; init; } = [];

    public required MachineConfig Machine { get; init; }

    public required string ContextPath { get; init; }

    public required string RawPath { get; init; }

    public required int ScanMinutes { get; init; }

    public required int IdleMinutes { get; init; }

    public required int PullMinutes { get; init; }

    public required IReadOnlyList<ClientSettings> Clients { get; init; }

    /// <summary>Null when config.yaml does not set it: searches and writes are then refused.</summary>
    public ModelConfig? Embedding { get; init; }

    /// <summary>Null when config.yaml does not set it: searches and writes are then refused.</summary>
    public ModelConfig? Decision { get; init; }

    public required int TopK { get; init; }

    public required double AbstainThreshold { get; init; }

    public string IndexPath => Path.Combine(TacitHome, "cache", "index.db");

    public string StatePath => Path.Combine(TacitHome, "state");

    public string LogsPath => Path.Combine(TacitHome, "logs");
}
