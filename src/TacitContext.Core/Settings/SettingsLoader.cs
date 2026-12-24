using System.Globalization;
using System.Text;
using TacitContext.Core.Configuration;
using TacitContext.Core.Injection;
using TacitContext.Core.Search;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace TacitContext.Core.Settings;

/// <summary>
/// Reads config.yaml. Every problem is reported with its key path at once; any unknown key is a problem.
/// The models may be left out: the service then starts, but refuses searches until they are set.
/// </summary>
internal static class SettingsLoader
{
    public const int DefaultPort = 18888;
    public const int DefaultScanMinutes = 15;
    public const int DefaultIdleMinutes = 5;
    public const int DefaultPullMinutes = 5;
    public const int DefaultTopK = 5;
    public const string EmbeddingKeyVariable = "TACIT_EMBEDDING_API_KEY";
    public const string DecisionKeyVariable = "TACIT_DECISION_API_KEY";

    public static TacitSettings Load(TacitOptions options)
    {
        var path = PathOf(options.TacitHome);
        return Read(options, path, Text(path));
    }

    public static string PathOf(string tacitHome) => Path.Combine(tacitHome, "config.yaml");

    /// <summary>config.yaml as written; refused when there is none.</summary>
    public static string Text(string path) =>
        File.Exists(path) ? File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        : throw new TacitException(TacitError.NotInitialized, $"No config at {path}. Run `tacit init` first.");

    /// <summary>Whether the environment holds the model's key, which then wins over config.yaml.</summary>
    public static bool KeyFromEnvironment(TacitOptions options, string variable) =>
        options.Secrets.TryGetValue(variable, out var key) && !string.IsNullOrWhiteSpace(key);

    /// <summary>
    /// Normalizes an optional embedding query prefix: blank strings mean unset, while non-blank values keep leading and
    /// trailing whitespace intact (templates like <c>query: </c> or <c>Instruct: ...\nQuery: </c> depend on it) with LF line breaks.
    /// </summary>
    public static string? NormalizeQueryPrefix(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>
    /// The port the CLI calls: only server.port is read, so a config with a problem elsewhere still lets the CLI say
    /// that the service is not running.
    /// </summary>
    public static int Port(TacitOptions options)
    {
        var path = PathOf(options.TacitHome);
        var reader = new Reader();
        var server = reader.Mapping(Parse(Text(path), path), "", "server");
        var port = reader.Integer(server, "server", "port", DefaultPort, 1, 65535);
        return reader.Problems.Count == 0 ? port
            : throw new TacitException(TacitError.ConfigInvalid, $"{path} has problems:\n" + string.Join('\n', reader.Problems.Select(problem => "- " + problem)));
    }

    /// <summary>The context folder alone, so `tacit check` can still locate context/ beside a config with other errors.</summary>
    public static string ContextPath(TacitOptions options)
    {
        var path = PathOf(options.TacitHome);
        var reader = new Reader();
        var context = reader.Mapping(Parse(Text(path), path), "", "context");
        var configured = reader.Text(context, "context", "path");
        return reader.Problems.Count == 0 ? Expand(configured, options, "context")
            : throw new TacitException(TacitError.ConfigInvalid, $"{path} has problems:\n" + string.Join('\n', reader.Problems.Select(problem => "- " + problem)));
    }

    /// <summary>
    /// Validates config.yaml and returns the resolved context path along with individual problems.
    /// Throws <see cref="TacitError.NotInitialized"/> if config.yaml is missing; falls back to the default
    /// context path when YAML parsing itself fails.
    /// </summary>
    public static (string ContextPath, IReadOnlyList<string> Problems) CheckConfig(TacitOptions options)
    {
        var path = PathOf(options.TacitHome);
        var text = Text(path);
        YamlMappingNode root;
        try
        {
            root = Parse(text, path);
        }
        catch (TacitException e) when (e.Error == TacitError.ConfigInvalid)
        {
            return (Path.Combine(options.TacitHome, "context"), [e.Message]);
        }

        var (settings, problems) = ParseSettings(options, text, root);
        return (settings.ContextPath, problems);
    }

    public static TacitSettings Read(TacitOptions options, string path, string text)
    {
        var root = Parse(text, path);
        var (settings, problems) = ParseSettings(options, text, root);
        if (problems.Count > 0)
            throw new TacitException(TacitError.ConfigInvalid, $"{path} has problems:\n" + string.Join('\n', problems.Select(problem => "- " + problem)));
        return settings;
    }

    private static (TacitSettings Settings, IReadOnlyList<string> Problems) ParseSettings(TacitOptions options, string text, YamlMappingNode root)
    {
        var reader = new Reader();
        reader.OnlyKnown(root, "", "server", "machine", "context", "raw", "sync", "clients", "models", "retrieval");

        var server = reader.Mapping(root, "", "server");
        reader.OnlyKnown(server, "server", "port", "allowedHosts");
        var port = reader.Integer(server, "server", "port", DefaultPort, 1, 65535);
        var allowedHosts = ReadAllowedHosts(reader, server);

        var machineMap = reader.Mapping(root, "", "machine");
        reader.OnlyKnown(machineMap, "machine", "name", "description");
        var name = reader.Text(machineMap, "machine", "name");
        if (name is not null && !MachineName.IsValid(name))
            reader.Error("machine.name", $"\"{name}\" is not a machine name: use 1-32 of a-z, 0-9 and '-'.");
        var description = reader.Text(machineMap, "machine", "description");
        if (description is not null && description.IndexOfAny(TextFile.LineBreaks) >= 0)
            reader.Error("machine.description", "Must be one line.");
        var machine = new MachineConfig(name is not null && MachineName.IsValid(name) ? name : MachineName.FromHost(options.HostName), description);

        var context = reader.Mapping(root, "", "context");
        reader.OnlyKnown(context, "context", "path");
        var contextPath = Expand(reader.Text(context, "context", "path"), options, "context");

        var raw = reader.Mapping(root, "", "raw");
        reader.OnlyKnown(raw, "raw", "path", "scanMinutes", "idleMinutes");
        var rawPath = Expand(reader.Text(raw, "raw", "path"), options, "raw");
        if (PathsOverlap(contextPath, rawPath))
            reader.Error("raw.path", "Must not be the same folder as or nested with context.path.");
        var scanMinutes = reader.Integer(raw, "raw", "scanMinutes", DefaultScanMinutes, 0, 1440);
        var idleMinutes = reader.Integer(raw, "raw", "idleMinutes", DefaultIdleMinutes, 1, 1440);

        var sync = reader.Mapping(root, "", "sync");
        reader.OnlyKnown(sync, "sync", "pullMinutes");
        var pullMinutes = reader.Integer(sync, "sync", "pullMinutes", DefaultPullMinutes, 0, 1440);

        var clients = ReadClients(reader, root, options);

        var models = reader.Mapping(root, "", "models");
        reader.OnlyKnown(models, "models", "embedding", "decision");
        var embedding = ReadModel(reader, models, "embedding", EmbeddingKeyVariable, options.Secrets, withProvider: false);
        var decision = ReadModel(reader, models, "decision", DecisionKeyVariable, options.Secrets, withProvider: true);

        var retrieval = reader.Mapping(root, "", "retrieval");
        reader.OnlyKnown(retrieval, "retrieval", "topK", "abstainThreshold");
        var topK = reader.Integer(retrieval, "retrieval", "topK", DefaultTopK, 1, 16);
        var abstain = reader.Probability(retrieval, "retrieval", "abstainThreshold", ContextSearch.DefaultAbstain);

        var settings = new TacitSettings
        {
            TacitHome = options.TacitHome,
            ConfigHash = ContentHash.Of(text),
            Port = port,
            AllowedHosts = allowedHosts,
            Machine = machine,
            ContextPath = contextPath,
            RawPath = rawPath,
            ScanMinutes = scanMinutes,
            IdleMinutes = idleMinutes,
            PullMinutes = pullMinutes,
            Clients = clients,
            Embedding = embedding,
            Decision = decision,
            TopK = topK,
            AbstainThreshold = abstain,
        };
        return (settings, reader.Problems);
    }

    /// <summary>A repository folder: the configured path, or the default under TACIT_HOME.</summary>
    public static string Expand(string? configured, TacitOptions options, string fallback) =>
        configured is null ? Path.Combine(options.TacitHome, fallback) : HomePaths.Expand(configured, options.UserHome);

    private static bool PathsOverlap(string first, string second)
    {
        var a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        var b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(a, b, comparison))
            return true;
        var aPrefix = a.EndsWith(Path.DirectorySeparatorChar) ? a : a + Path.DirectorySeparatorChar;
        var bPrefix = b.EndsWith(Path.DirectorySeparatorChar) ? b : b + Path.DirectorySeparatorChar;
        return a.StartsWith(bPrefix, comparison) || b.StartsWith(aPrefix, comparison);
    }

    private static IReadOnlyList<ClientSettings> ReadClients(Reader reader, YamlMappingNode root, TacitOptions options)
    {
        if (!root.Children.TryGetValue(new YamlScalarNode("clients"), out var node) || node is YamlScalarNode { Value: null or "" })
            return [];
        if (node is not YamlSequenceNode list)
        {
            reader.Error("clients", "Must be a list.");
            return [];
        }

        var clients = new List<ClientSettings>();
        for (var i = 0; i < list.Children.Count; i++)
        {
            var path = $"clients[{i}]";
            if (list.Children[i] is not YamlMappingNode map)
            {
                reader.Error(path, "Must be a mapping with name and contextFile.");
                continue;
            }

            reader.OnlyKnown(map, path, "name", "contextFile", "capture");
            var name = reader.Text(map, path, "name", required: true);
            if (name is not null && !MachineName.IsValid(name))
                reader.Error(path + ".name", $"\"{name}\" is not a client name: use 1-32 of a-z, 0-9 and '-'.");
            var contextFile = reader.Text(map, path, "contextFile", required: true);
            var capture = ReadCapture(reader, map, path, options);
            if (name is null || contextFile is null)
                continue;
            clients.Add(new ClientSettings(
                name,
                HomePaths.Expand(contextFile, options.UserHome),
                capture));
        }

        foreach (var shared in clients.GroupBy(client => client.ContextFile, OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
            reader.Error("clients", $"Clients {string.Join(", ", shared.Select(client => client.Name))} share the context file {shared.Key}; each needs its own.");
        foreach (var named in clients.GroupBy(client => client.Name).Where(group => group.Count() > 1))
            reader.Error("clients", $"Client {named.Key} is listed more than once.");
        return clients;
    }

    private static IReadOnlyList<string>? ReadCapture(Reader reader, YamlMappingNode map, string clientPath, TacitOptions options)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode("capture"), out var node)
            || node is YamlScalarNode { Style: ScalarStyle.Plain, Value: null or "" or "~" or "null" or "Null" or "NULL" })
            return null;
        var path = clientPath + ".capture";
        if (node is not YamlSequenceNode list)
        {
            reader.Error(path, "Must be a non-empty list of command arguments.");
            return null;
        }

        if (list.Children.Count == 0)
        {
            reader.Error(path, "Must be a non-empty list of command arguments.");
            return null;
        }

        var args = new List<string>(list.Children.Count);
        var valid = true;
        for (var j = 0; j < list.Children.Count; j++)
        {
            var itemPath = $"{path}[{j}]";
            if (list.Children[j] is not YamlScalarNode { Value: { } raw }
                || (list.Children[j] is YamlScalarNode { Style: ScalarStyle.Plain } && raw is "~" or "null" or "Null" or "NULL")
                || string.IsNullOrWhiteSpace(raw))
            {
                reader.Error(itemPath, "Must be a non-empty command argument.");
                valid = false;
                continue;
            }

            args.Add(HomePaths.ExpandHomePrefix(raw.Trim(), options.UserHome));
        }

        return valid ? args : null;
    }

    // A model left out is not configured; one that is written needs both its url and its model.
    private static ModelConfig? ReadModel(
        Reader reader, YamlMappingNode? models, string key, string variable, IReadOnlyDictionary<string, string> secrets, bool withProvider)
    {
        var path = "models." + key;
        var map = reader.Mapping(models, "models", key);
        if (map is null)
            return null;
        if (withProvider)
            reader.OnlyKnown(map, path, "provider", "url", "model", "apiKey");
        else
            reader.OnlyKnown(map, path, "url", "model", "apiKey", "queryPrefix");
        var provider = ModelProvider.Generic;
        if (withProvider && reader.Text(map, path, "provider") is { } providerText)
        {
            if (string.Equals(providerText, "cloudflare", StringComparison.OrdinalIgnoreCase))
                provider = ModelProvider.Cloudflare;
            else
                reader.Error(path + ".provider", $"\"{providerText}\" is not a provider: leave it out, or use cloudflare.");
        }
        var url = reader.Url(map, path, "url");
        var model = reader.Text(map, path, "model", required: true);
        var configured = reader.Text(map, path, "apiKey");
        var queryPrefix = withProvider ? null : NormalizeQueryPrefix(reader.RawText(map, path, "queryPrefix"));
        var apiKey = secrets.TryGetValue(variable, out var fromEnvironment) && !string.IsNullOrWhiteSpace(fromEnvironment)
            ? new SecretValue(fromEnvironment.Trim(), SecretSource.Environment)
            : configured is null ? null : new SecretValue(configured, SecretSource.ConfigFile);
        return url is null || model is null ? null : new ModelConfig(url, model, apiKey, provider, queryPrefix);
    }

    private static IReadOnlyList<string> ReadAllowedHosts(Reader reader, YamlMappingNode? server)
    {
        if (server is null || !server.Children.TryGetValue(new YamlScalarNode("allowedHosts"), out var node) || node is YamlScalarNode { Value: null or "" })
            return [];
        if (node is not YamlSequenceNode list)
        {
            reader.Error("server.allowedHosts", "Must be a list of hostnames.");
            return [];
        }

        var hosts = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < list.Children.Count; i++)
        {
            var path = $"server.allowedHosts[{i}]";
            if (list.Children[i] is not YamlScalarNode { Value: { } raw } || string.IsNullOrWhiteSpace(raw))
            {
                reader.Error(path, "Must be a hostname without a scheme or port.");
                continue;
            }

            var value = raw.Trim().ToLowerInvariant();
            if (Uri.CheckHostName(value) != UriHostNameType.Dns || value.StartsWith('.') || value.EndsWith('.'))
            {
                reader.Error(path, $"\"{raw}\" is not a hostname without a scheme or port.");
                continue;
            }

            if (seen.Add(value))
                hosts.Add(value);
        }

        return hosts;
    }

    private static YamlMappingNode Parse(string text, string path)
    {
        var yaml = new YamlStream();
        try
        {
            yaml.Load(new StringReader(text));
        }
        catch (YamlDotNet.Core.YamlException e)
        {
            throw new TacitException(TacitError.ConfigInvalid, $"{path} line {e.Start.Line}, column {e.Start.Column}: {(e.InnerException ?? e).Message}", e);
        }

        if (yaml.Documents.Count > 1)
            throw new TacitException(TacitError.ConfigInvalid, $"{path} must hold one YAML document.");
        return yaml.Documents.FirstOrDefault()?.RootNode switch
        {
            null or YamlScalarNode { Value: null or "" } => new YamlMappingNode(),
            YamlMappingNode mapping => mapping,
            _ => throw new TacitException(TacitError.ConfigInvalid, $"{path} must be a YAML mapping."),
        };
    }

    private sealed class Reader
    {
        public List<string> Problems { get; } = [];

        public void Error(string path, string message) => Problems.Add($"{path}: {message}");

        private static string Join(string path, string key) => path.Length == 0 ? key : $"{path}.{key}";

        public void OnlyKnown(YamlMappingNode? map, string path, params string[] known)
        {
            foreach (var key in map?.Children.Keys ?? [])
            {
                var name = (key as YamlScalarNode)?.Value ?? key.ToString();
                if (!known.Contains(name, StringComparer.Ordinal))
                    Error(Join(path, name), "Unknown key.");
            }
        }

        private static YamlNode? Value(YamlMappingNode? map, string key) =>
            map is not null && map.Children.TryGetValue(new YamlScalarNode(key), out var node)
            && node is not YamlScalarNode { Style: YamlDotNet.Core.ScalarStyle.Plain, Value: null or "" or "~" or "null" or "Null" or "NULL" }
                ? node
                : null;

        public YamlMappingNode? Mapping(YamlMappingNode? map, string path, string key, bool required = false)
        {
            switch (Value(map, key))
            {
                case null:
                    if (required)
                        Error(Join(path, key), "Required.");
                    return null;
                case YamlMappingNode mapping:
                    return mapping;
                default:
                    Error(Join(path, key), "Must be a mapping.");
                    return null;
            }
        }

        public string? Text(YamlMappingNode? map, string path, string key, bool required = false)
        {
            var node = Value(map, key);
            if (node is not null and not YamlScalarNode)
            {
                Error(Join(path, key), "Must be a single value.");
                return null;
            }

            var text = (node as YamlScalarNode)?.Value?.Trim();
            if (!string.IsNullOrEmpty(text))
                return text;
            if (required)
                Error(Join(path, key), "Required.");
            return null;
        }

        public string? RawText(YamlMappingNode? map, string path, string key)
        {
            var node = Value(map, key);
            if (node is not null and not YamlScalarNode)
            {
                Error(Join(path, key), "Must be a single value.");
                return null;
            }

            return (node as YamlScalarNode)?.Value;
        }

        public int Integer(YamlMappingNode? map, string path, string key, int fallback, int min, int max)
        {
            if (Text(map, path, key) is not { } text)
                return fallback;
            if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max)
                return value;
            Error(Join(path, key), $"Must be a whole number from {min} to {max}, not \"{text}\".");
            return fallback;
        }

        public double Probability(YamlMappingNode? map, string path, string key, double fallback)
        {
            if (Text(map, path, key) is not { } text)
                return fallback;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 1)
                return value;
            Error(Join(path, key), $"Must be a number from 0 to 1, not \"{text}\".");
            return fallback;
        }

        public Uri? Url(YamlMappingNode map, string path, string key)
        {
            if (Text(map, path, key, required: true) is not { } text)
                return null;
            if (Uri.TryCreate(text, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps))
                return url;
            Error(Join(path, key), $"\"{text}\" is not an http or https URL.");
            return null;
        }
    }
}
