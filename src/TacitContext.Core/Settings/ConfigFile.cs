using System.Globalization;
using System.Text.Json.Serialization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace TacitContext.Core.Settings;

/// <summary>A client as config.yaml writes it: paths as written, `~` and all.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ClientEntry(string Name, string ContextFile, IReadOnlyList<string>? Capture = null);

/// <summary>A model as config.yaml writes it; the API key is the file's own, never one from the environment.</summary>
internal sealed record ModelEntryText(string Url, string Model, string? Provider, string? ApiKey, string? QueryPrefix = null);

/// <summary>
/// What config.yaml sets, value by value, as written. <see cref="Render"/> writes it back with only what differs from the
/// defaults and no comments, so a value set back to its default leaves the file, and a later release's new default
/// reaches every value left alone.
/// </summary>
internal sealed class ConfigFile
{
    public string? Port { get; set; }

    public List<string>? AllowedHosts { get; set; }

    public string? MachineName { get; set; }

    public string? Description { get; set; }

    public string? ContextPath { get; set; }

    public string? RawPath { get; set; }

    public string? ScanMinutes { get; set; }

    public string? IdleMinutes { get; set; }

    public string? PullMinutes { get; set; }

    public List<ClientEntry>? Clients { get; set; }

    public ModelEntryText? Embedding { get; set; }

    public ModelEntryText? Decision { get; set; }

    public string? TopK { get; set; }

    public string? AbstainThreshold { get; set; }

    /// <summary>Reads a config.yaml that <see cref="SettingsLoader"/> accepts; anything else is not looked at.</summary>
    public static ConfigFile Parse(string text)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        var root = yaml.Documents.FirstOrDefault()?.RootNode as YamlMappingNode;
        var server = Map(root, "server");
        var machine = Map(root, "machine");
        var raw = Map(root, "raw");
        var models = Map(root, "models");
        var retrieval = Map(root, "retrieval");
        return new ConfigFile
        {
            Port = Text(server, "port"),
            AllowedHosts = List(server, "allowedHosts")?.Select(node => ((YamlScalarNode)node).Value!.Trim()).ToList(),
            MachineName = Text(machine, "name"),
            Description = Text(machine, "description"),
            ContextPath = Text(Map(root, "context"), "path"),
            RawPath = Text(raw, "path"),
            ScanMinutes = Text(raw, "scanMinutes"),
            IdleMinutes = Text(raw, "idleMinutes"),
            PullMinutes = Text(Map(root, "sync"), "pullMinutes"),
            Clients = List(root, "clients")?.OfType<YamlMappingNode>()
                .Select(client => new ClientEntry(
                    Text(client, "name")!,
                    Text(client, "contextFile")!,
                    List(client, "capture")?.OfType<YamlScalarNode>().Select(node => (node.Value ?? "").Trim()).ToList()))
                .ToList(),
            Embedding = Model(Map(models, "embedding")),
            Decision = Model(Map(models, "decision")),
            TopK = Text(retrieval, "topK"),
            AbstainThreshold = Text(retrieval, "abstainThreshold"),
        };
    }

    public string Render()
    {
        var sections = new List<(string Key, Node Value)>();
        Add(sections, "server", Section(
            ("port", Number(Port, SettingsLoader.DefaultPort)),
            ("allowedHosts", AllowedHosts is { Count: > 0 } hosts ? new ListNode(hosts.Select(host => (Node)new ScalarNode(host)).ToList()) : null)));
        Add(sections, "machine", Section(("name", Scalar(MachineName)), ("description", Scalar(Description))));
        Add(sections, "context", Section(("path", Scalar(ContextPath))));
        Add(sections, "raw", Section(
            ("path", Scalar(RawPath)),
            ("scanMinutes", Number(ScanMinutes, SettingsLoader.DefaultScanMinutes)),
            ("idleMinutes", Number(IdleMinutes, SettingsLoader.DefaultIdleMinutes))));
        Add(sections, "sync", Section(("pullMinutes", Number(PullMinutes, SettingsLoader.DefaultPullMinutes))));
        if (Clients is { Count: > 0 } clients)
        {
            sections.Add(("clients", new ListNode(clients.Select(client => (Node)Section(
                ("name", Scalar(client.Name)),
                ("contextFile", Scalar(client.ContextFile)),
                ("capture", client.Capture is { } capture ? new ListNode(capture.Select(arg => (Node)new ScalarNode(arg)).ToList()) : null))!).ToList())));
        }
        Add(sections, "models", Section(("embedding", ModelNode(Embedding)), ("decision", ModelNode(Decision))));
        Add(sections, "retrieval", Section(
            ("topK", Number(TopK, SettingsLoader.DefaultTopK)),
            ("abstainThreshold", Fraction(AbstainThreshold, Search.ContextSearch.DefaultAbstain))));
        if (sections.Count == 0)
            return "";

        // LF on every platform: the emitter's own line break defaults to the platform's, not the writer's.
        var writer = new StringWriter();
        var emitter = new Emitter(writer, EmitterSettings.Default.WithNewLine("\n"));
        emitter.Emit(new StreamStart());
        emitter.Emit(new DocumentStart());
        new MapNode(sections).Emit(emitter);
        emitter.Emit(new DocumentEnd(isImplicit: true));
        emitter.Emit(new StreamEnd());
        return writer.ToString();
    }

    private static ModelEntryText? Model(YamlMappingNode? map) =>
        map is null ? null : new ModelEntryText(
            Text(map, "url")!,
            Text(map, "model")!,
            Text(map, "provider"),
            Text(map, "apiKey"),
            SettingsLoader.NormalizeQueryPrefix(RawText(map, "queryPrefix")));

    private static MapNode? ModelNode(ModelEntryText? model) => model is null ? null : Section(
        ("provider", Scalar(model.Provider)),
        ("url", Scalar(model.Url)),
        ("model", Scalar(model.Model)),
        ("apiKey", Scalar(model.ApiKey)),
        ("queryPrefix", Scalar(model.QueryPrefix)));

    private static YamlMappingNode? Map(YamlMappingNode? map, string key) =>
        map is not null && map.Children.TryGetValue(new YamlScalarNode(key), out var node) ? node as YamlMappingNode : null;

    private static YamlSequenceNode? List(YamlMappingNode? map, string key) =>
        map is not null && map.Children.TryGetValue(new YamlScalarNode(key), out var node) ? node as YamlSequenceNode : null;

    // The loader's reading of a value: a null-like or blank value is the same as none.
    private static string? Text(YamlMappingNode? map, string key) => RawText(map, key)?.Trim();

    private static string? RawText(YamlMappingNode? map, string key) =>
        map is not null && map.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlScalarNode { Value: { } value }
        && !string.IsNullOrWhiteSpace(value)
        && !(((YamlScalarNode)node).Style == ScalarStyle.Plain && value is "~" or "null" or "Null" or "NULL")
            ? value
            : null;

    private static ScalarNode? Scalar(string? value) => string.IsNullOrEmpty(value) ? null : new ScalarNode(value);

    private static ScalarNode? Number(string? value, int fallback) =>
        value is null || (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number == fallback)
            ? null
            : new ScalarNode(value);

    private static ScalarNode? Fraction(string? value, double fallback) =>
        value is null || (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number == fallback)
            ? null
            : new ScalarNode(value);

    private static MapNode? Section(params (string Key, Node? Value)[] entries)
    {
        var present = entries.Where(entry => entry.Value is not null).Select(entry => (entry.Key, entry.Value!)).ToList();
        return present.Count == 0 ? null : new MapNode(present);
    }

    private static void Add(List<(string Key, Node Value)> sections, string key, MapNode? section)
    {
        if (section is not null)
            sections.Add((key, section));
    }

    private abstract record Node
    {
        public abstract void Emit(IEmitter emitter);
    }

    private sealed record ScalarNode(string Value) : Node
    {
        // Double-quote values with line breaks or edge whitespace so YAML round-trips and editors never strip them;
        // single-quote YAML null words so they are not read back as null.
        public override void Emit(IEmitter emitter) => emitter.Emit(
            NeedsDoubleQuote(Value)
                ? new Scalar(null, null, Value, ScalarStyle.DoubleQuoted, false, true)
                : Value is "~" or "null" or "Null" or "NULL"
                    ? new Scalar(null, null, Value, ScalarStyle.SingleQuoted, true, true)
                    : new Scalar(Value));

        private static bool NeedsDoubleQuote(string value) =>
            value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]) || value.Contains('\n', StringComparison.Ordinal));
    }

    private sealed record ListNode(IReadOnlyList<Node> Items) : Node
    {
        public override void Emit(IEmitter emitter)
        {
            emitter.Emit(new SequenceStart(null, null, isImplicit: true, Items.Count == 0 ? SequenceStyle.Flow : SequenceStyle.Block));
            foreach (var item in Items)
                item.Emit(emitter);
            emitter.Emit(new SequenceEnd());
        }
    }

    private sealed record MapNode(IReadOnlyList<(string Key, Node Value)> Entries) : Node
    {
        public override void Emit(IEmitter emitter)
        {
            emitter.Emit(new MappingStart(null, null, isImplicit: true, MappingStyle.Block));
            foreach (var (key, value) in Entries)
            {
                emitter.Emit(new Scalar(key));
                value.Emit(emitter);
            }
            emitter.Emit(new MappingEnd());
        }
    }
}
