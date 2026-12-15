namespace TacitContext.Core.Settings;

/// <summary>A known client, ready to add with its usual context file.</summary>
internal sealed record ClientPreset(string Name, string Label, string ContextFile);

internal static class ClientPresets
{
    private static readonly ClientPreset[] Known =
    [
        new("claude", "Claude Code", "~/.claude/CLAUDE.md"),
        new("codex", "Codex", "~/.codex/AGENTS.md"),
        new("opencode", "OpenCode", "~/.config/opencode/AGENTS.md"),
        new("pi", "Pi", "~/.pi/agent/AGENTS.md"),
        new("omp", "Oh My Pi", "~/.omp/agent/AGENTS.md"),
        new("agy", "Antigravity", "~/.gemini/config/AGENTS.md"),
        new("dsh", "DeepSeek Harness", "~/.dsh/AGENTS.md"),
        new("hermes", "Hermes", "~/.hermes/SOUL.md"),
    ];

    /// <summary>Whether a tag names a built-in known client (including the "antigravity" alias for "agy").</summary>
    public static bool IsKnownClient(string tag) =>
        Known.Any(preset => preset.Name.Equals(tag, StringComparison.OrdinalIgnoreCase))
        || tag.Equals("antigravity", StringComparison.OrdinalIgnoreCase);

    /// <summary>The presets with their context file paths made absolute for this machine's home folder.</summary>
    public static IReadOnlyList<ClientPreset> For(string userHome) =>
        Known.Select(preset => preset with
        {
            ContextFile = Configuration.HomePaths.Expand(preset.ContextFile, userHome),
        }).ToList();
}
