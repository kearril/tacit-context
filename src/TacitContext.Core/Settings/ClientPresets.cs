namespace TacitContext.Core.Settings;

/// <summary>A known client, ready to add: its usual context file and, when applicable, its default sessions folder.</summary>
internal sealed record ClientPreset(string Name, string Label, string ContextFile, string? SessionsDir);

internal static class ClientPresets
{
    private static readonly ClientPreset[] Known =
    [
        new("claude", "Claude Code", "~/.claude/CLAUDE.md", "~/.claude/projects"),
        new("codex", "Codex", "~/.codex/AGENTS.md", null),
        new("opencode", "OpenCode", "~/.config/opencode/AGENTS.md", null),
        new("pi", "Pi", "~/.pi/agent/AGENTS.md", null),
        new("omp", "Oh My Pi", "~/.omp/agent/AGENTS.md", "~/.omp/agent/sessions"),
        new("agy", "Antigravity", "~/.gemini/config/AGENTS.md", "~/.gemini/antigravity-cli/brain"),
        new("dsh", "DeepSeek Harness", "~/.dsh/AGENTS.md", null),
        new("hermes", "Hermes", "~/.hermes/SOUL.md", null),
    ];

    /// <summary>Whether a tag names a built-in known client (including the "antigravity" alias for "agy").</summary>
    public static bool IsKnownClient(string tag) =>
        Known.Any(preset => preset.Name.Equals(tag, StringComparison.OrdinalIgnoreCase))
        || tag.Equals("antigravity", StringComparison.OrdinalIgnoreCase);

    /// <summary>The presets with their paths made absolute for this machine's home folder.</summary>
    public static IReadOnlyList<ClientPreset> For(string userHome) =>
        Known.Select(preset => preset with
        {
            ContextFile = Configuration.HomePaths.Expand(preset.ContextFile, userHome),
            SessionsDir = preset.SessionsDir is null ? null : Configuration.HomePaths.Expand(preset.SessionsDir, userHome),
        }).ToList();
}
