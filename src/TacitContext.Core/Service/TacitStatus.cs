using TacitContext.Core.Sync;

namespace TacitContext.Core.Service;

/// <summary>A model as configured, null when it is not; <see cref="Key"/> says where its API key comes from, never the key.</summary>
internal sealed record ModelStatus(string Url, string Model, SecretSource? Key);

/// <summary>A client of this machine: whether its context file carries the managed block, and whether its sessions are captured.</summary>
internal sealed record ClientStatus(string Name, string ContextFile, bool Injected, bool Captured);

/// <summary>Where the service keeps its files on this machine: TACIT_HOME, config.yaml in it, and the service log folder.</summary>
internal sealed record TacitFiles(string Home, string Config, string Logs);

/// <summary>Counts of context items and search index embedding coverage.</summary>
internal sealed record ContextStatus(
    int Pages,
    int ActiveWorkstreams,
    int TotalWorkstreams,
    int TotalTranscripts,
    int EmbeddedChunks,
    int TotalChunks);

internal sealed record TacitStatus(
    string Version,
    TacitFiles Files,
    string Machine,
    string? Description,
    IReadOnlyList<RepoStatus> Repos,
    ModelStatus? Embedding,
    ModelStatus? Decision,
    int Transcripts,
    ContextStatus Context,
    IReadOnlyList<ClientStatus> Clients,
    string? Listener,
    bool RestartNeeded,
    string? RestartProblem,
    int Generation);
