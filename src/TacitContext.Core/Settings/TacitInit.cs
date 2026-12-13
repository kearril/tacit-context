using System.Text;
using TacitContext.Core.Configuration;
using TacitContext.Core.Git;
using TacitContext.Core.Injection;
using YamlDotNet.RepresentationModel;

namespace TacitContext.Core.Settings;

/// <summary>What `tacit init` asks for: repository locations, and remotes to clone or point origin at.</summary>
internal sealed record InitTargets(string? Context = null, string? Raw = null, string? ContextRemote = null, string? RawRemote = null);

/// <summary>
/// `tacit init`: makes ~/.tacit with a config.yaml, and the context and raw repositories. A folder that is
/// already a repository is used as it is; init writes only what is missing, so running it again changes nothing.
/// </summary>
internal static class TacitInit
{
    public const string ContextAttributes = "* text=auto eol=lf\n";

    public const string RawAttributes = "* text=auto eol=lf\n";

    private const string PersonaTemplate = "## Must\n\n## Defaults\n\n## About me\n\n## Capabilities\n";

    public static async Task<string> RunAsync(TacitOptions options, InitTargets request, CancellationToken cancellationToken)
    {
        var configPath = Path.Combine(options.TacitHome, "config.yaml");
        var configured = File.Exists(configPath) ? ConfiguredPaths(configPath, options) : null;
        var context = Choose("context", "--context", request.Context, configured, configured?.Context, Path.Combine(options.TacitHome, "context"), configPath);
        var raw = Choose("raw", "--raw", request.Raw, configured, configured?.Raw, Path.Combine(options.TacitHome, "raw"), configPath);
        if (SamePath(context, raw))
            throw new TacitException(TacitError.ConflictsWithConfig, $"The context and raw repositories need two folders, but both are {context}.");

        var report = new StringBuilder();
        // The repositories come first, so a clone that fails leaves no config naming them.
        report.AppendLine(await RepositoryAsync("context", context, request.ContextRemote, ContextAttributes,
            [("persona.md", PersonaTemplate)], cancellationToken));
        report.AppendLine(await RepositoryAsync("raw", raw, request.RawRemote, RawAttributes, [], cancellationToken));
        foreach (var folder in new[] { "cache", "state", "logs" })
            Directory.CreateDirectory(Path.Combine(options.TacitHome, folder));

        if (configured is null)
        {
            TextFile.Write(configPath, Template(request.Context is null ? null : context, request.Raw is null ? null : raw), hasBom: false);
            report.AppendLine($"Created {configPath}.");
        }
        else
            report.AppendLine($"Kept {configPath}.");
        report.Append($"Next: configure models in {configPath} (or on the web settings page after running `tacit serve`), then verify with `tacit probe` and `tacit status`.");
        return report.ToString();
    }

    // Once config.yaml exists it names the repository, by its path or by leaving the default; init never rewrites it.
    private static string Choose(string key, string option, string? given, Paths? config, string? configured, string fallback, string configPath)
    {
        var current = config is null ? null : configured ?? fallback;
        var path = given is null ? null : Path.GetFullPath(given);
        if (path is not null && current is not null && !SamePath(path, current))
            throw new TacitException(TacitError.ConflictsWithConfig, $"{option} {path} differs from {key}.path {current} in {configPath}: change one of them.");
        return path ?? current ?? fallback;
    }

    private static async Task<string> RepositoryAsync(
        string name, string path, string? remote, string attributes, IReadOnlyList<(string File, string Text)> skeleton, CancellationToken cancellationToken)
    {
        var git = new GitCli(path);
        string outcome;
        if (git.IsRepositoryRoot())
        {
            outcome = $"Kept the {name} repository at {path}.";
            if (remote is not null)
            {
                var (code, origin, _) = await git.TryRunAsync(cancellationToken, "remote", "get-url", "origin");
                if (code != 0)
                {
                    await git.RunAsync(cancellationToken, "remote", "add", "origin", remote);
                    outcome = $"Kept the {name} repository at {path} and set its origin to {remote}.";
                }
                else if (origin.Trim() != remote)
                    throw new TacitException(TacitError.ConflictsWithConfig, $"{path} already has the origin {origin.Trim()}, not {remote}.");
            }
        }
        else
        {
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                throw new TacitException(TacitError.ContextDirectoryNotEmpty, $"{path} has files but is not a git repository: empty it, or make it one.");
            Directory.CreateDirectory(path);
            if (remote is not null && (await git.RunRemoteAsync(cancellationToken, "ls-remote", "--heads", remote)).Trim().Length > 0)
            {
                try
                {
                    await git.RunRemoteAsync(GitCli.CloneTimeout, cancellationToken, "clone", "--quiet", "--origin", "origin", remote, ".");
                }
                catch
                {
                    // The folder was empty: a clone cut short must not stay behind as a repository the next init keeps.
                    Directory.Delete(path, recursive: true);
                    throw;
                }
                outcome = $"Cloned the {name} repository from {remote} to {path}.";
            }
            else
            {
                await git.RunAsync(cancellationToken, "init", "--quiet");
                if (remote is not null)
                    await git.RunAsync(cancellationToken, "remote", "add", "origin", remote);
                outcome = remote is null
                    ? $"Created the {name} repository at {path}."
                    : $"Created the {name} repository at {path}; its origin {remote} is empty.";
            }
        }

        var added = new List<string>();
        foreach (var (file, text) in skeleton.Prepend((".gitattributes", attributes)))
        {
            var full = Path.Combine(path, file);
            if (File.Exists(full))
                continue;
            TextFile.Write(full, text, hasBom: false);
            added.Add(file);
        }
        if (added.Count > 0)
        {
            await git.RunAsync(cancellationToken, ["add", "--", .. added]);
            await git.RunAsync(cancellationToken, ["commit", "--quiet", "--message", $"init: add {string.Join(", ", added)}", "--", .. added]);
        }
        return outcome;
    }

    // Only what init was told: everything else keeps its default, and the web interface's settings page explains each one.
    private static string Template(string? context, string? raw) => new ConfigFile { ContextPath = context, RawPath = raw }.Render();

    private sealed record Paths(string? Context, string? Raw);

    // Only the two paths are read, so a config whose models are not filled in yet still names its repositories.
    private static Paths ConfiguredPaths(string configPath, TacitOptions options)
    {
        var yaml = new YamlStream();
        try
        {
            using var reader = new StreamReader(configPath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            yaml.Load(reader);
        }
        catch (YamlDotNet.Core.YamlException e)
        {
            throw new TacitException(TacitError.ConfigInvalid, $"{configPath} line {e.Start.Line}: {(e.InnerException ?? e).Message}", e);
        }

        var root = yaml.Documents.FirstOrDefault()?.RootNode as YamlMappingNode;
        string? PathOf(string section) =>
            root is not null && root.Children.TryGetValue(new YamlScalarNode(section), out var node) && node is YamlMappingNode map
            && map.Children.TryGetValue(new YamlScalarNode("path"), out var value) && value is YamlScalarNode { Value: { Length: > 0 } text }
                ? Path.GetFullPath(HomePaths.Expand(text.Trim(), options.UserHome))
                : null;
        return new Paths(PathOf("context"), PathOf("raw"));
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
}
