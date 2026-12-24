using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using TacitContext.Core.Configuration;
using TacitContext.Core.Injection;

namespace TacitContext.Core.Settings;

internal enum SettingSource
{
    Default,
    File,
}

/// <summary>
/// One setting as config.yaml makes it: the value that applies once the service has (re)started, the value it takes
/// when config.yaml leaves it out, whether config.yaml sets it, and whether the web interface may change it.
/// </summary>
internal sealed record Setting<T>(T Value, T Default, SettingSource Source, bool Editable);

/// <summary>Whether a model has an API key and where it comes from; never the key. One from the environment wins and cannot be changed here.</summary>
internal sealed record ApiKeyState(SecretSource? Source, string Variable);

/// <summary>A model; null <see cref="Url"/> and <see cref="Model"/> when it is not configured.</summary>
internal sealed record ModelSetting(string? Url, string? Model, ModelProvider Provider, ApiKeyState ApiKey, string? QueryPrefix = null);

internal sealed record SettingsDocument(
    string Hash,
    bool RestartNeeded,
    Setting<int> Port,
    Setting<IReadOnlyList<string>> AllowedHosts,
    Setting<string> MachineName,
    Setting<string?> Description,
    Setting<string> ContextPath,
    Setting<string> RawPath,
    Setting<int> ScanMinutes,
    Setting<int> IdleMinutes,
    Setting<int> PullMinutes,
    Setting<IReadOnlyList<ClientEntry>> Clients,
    ModelSetting Embedding,
    ModelSetting Decision,
    Setting<int> TopK,
    Setting<double> AbstainThreshold,
    IReadOnlyList<ClientPreset> Presets);

/// <summary>
/// A change to a model. Left out, a field stays as it is. <see cref="Remove"/> takes the model out of config.yaml;
/// <see cref="ClearApiKey"/> drops the key config.yaml holds.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ModelChange(
    string? Url = null, string? Model = null, ModelProvider? Provider = null, string? ApiKey = null, bool ClearApiKey = false, bool Remove = false, string? QueryPrefix = null);

/// <summary>
/// The settings the web interface may change, each left out to keep it. A value equal to the default leaves
/// config.yaml; an empty description clears it. The port, the repository paths and the machine name are not here.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SettingsChanges(
    IReadOnlyList<string>? AllowedHosts = null,
    string? Description = null,
    int? ScanMinutes = null,
    int? IdleMinutes = null,
    int? PullMinutes = null,
    IReadOnlyList<ClientEntry>? Clients = null,
    ModelChange? Embedding = null,
    ModelChange? Decision = null,
    int? TopK = null,
    double? AbstainThreshold = null);

internal sealed record SettingsSaved(string Hash, bool RestartNeeded);

/// <summary>
/// A model as the settings page holds it before it is saved, to try it out. A key left out is the one the model would
/// use once saved: the environment's, else the one config.yaml holds.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ModelDraft(
    ModelRole Role, string Url, string Model, ModelProvider Provider = ModelProvider.Generic, string? ApiKey = null, bool ClearApiKey = false);

/// <summary>
/// config.yaml as settings: read with defaults and sources, and changed by rewriting the whole file with only what
/// differs from the defaults. A save is checked as `tacit serve` would load it, and refused when the file changed since
/// it was read. The running service keeps its settings until it restarts.
/// </summary>
internal static class SettingsEditor
{
    private static readonly Lock Saving = new();

    public static SettingsDocument Read(TacitOptions options, bool restartNeeded)
    {
        var path = SettingsLoader.PathOf(options.TacitHome);
        var text = SettingsLoader.Text(path);
        var settings = SettingsLoader.Read(options, path, text);
        var file = ConfigFile.Parse(text);
        return new SettingsDocument(
            ContentHash.Of(text),
            restartNeeded,
            Fixed(settings.Port, SettingsLoader.DefaultPort, file.Port),
            new Setting<IReadOnlyList<string>>(settings.AllowedHosts, [], SourceOf(file.AllowedHosts), Editable: true),
            Fixed(settings.Machine.Name, MachineName.FromHost(options.HostName), file.MachineName),
            new Setting<string?>(settings.Machine.Description, null, SourceOf(file.Description), Editable: true),
            Fixed(settings.ContextPath, SettingsLoader.Expand(null, options, "context"), file.ContextPath),
            Fixed(settings.RawPath, SettingsLoader.Expand(null, options, "raw"), file.RawPath),
            Editable(settings.ScanMinutes, SettingsLoader.DefaultScanMinutes, file.ScanMinutes),
            Editable(settings.IdleMinutes, SettingsLoader.DefaultIdleMinutes, file.IdleMinutes),
            Editable(settings.PullMinutes, SettingsLoader.DefaultPullMinutes, file.PullMinutes),
            new Setting<IReadOnlyList<ClientEntry>>(file.Clients ?? [], [], SourceOf(file.Clients), Editable: true),
            ModelOf(options, file.Embedding, settings.Embedding, SettingsLoader.EmbeddingKeyVariable),
            ModelOf(options, file.Decision, settings.Decision, SettingsLoader.DecisionKeyVariable),
            Editable(settings.TopK, SettingsLoader.DefaultTopK, file.TopK),
            new Setting<double>(settings.AbstainThreshold, Search.ContextSearch.DefaultAbstain, SourceOf(file.AbstainThreshold), Editable: true),
            ClientPresets.For(options.UserHome));
    }

    public static string Save(TacitOptions options, string hash, SettingsChanges changes)
    {
        var path = SettingsLoader.PathOf(options.TacitHome);
        lock (Saving)
        {
            var current = SettingsLoader.Text(path);
            if (ContentHash.Of(current) != hash)
                throw new TacitException(TacitError.ConfigChanged, "config.yaml changed since it was read; read it again and redo the change.");
            var settings = SettingsLoader.Read(options, path, current);
            var file = ConfigFile.Parse(current);
            Apply(options, file, changes);
            var text = file.Render();
            SettingsLoader.Read(options, path, text);
            TextFile.Write(path, text, hasBom: false);
            return ContentHash.Of(text);
        }
    }

    /// <summary>The settings with one model replaced by a draft of it, to probe; config.yaml is only read.</summary>
    public static TacitSettings WithDraft(TacitOptions options, ModelDraft draft)
    {
        var path = SettingsLoader.PathOf(options.TacitHome);
        var text = SettingsLoader.Text(path);
        var settings = SettingsLoader.Read(options, path, text);
        if (!Uri.TryCreate(draft.Url.Trim(), UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            throw new TacitException(TacitError.RequestInvalid, "url must be an http or https URL.");
        if (Blank(draft.Model) is not { } model)
            throw new TacitException(TacitError.RequestInvalid, "model must not be empty.");
        if (draft.Role == ModelRole.Embedding && draft.Provider == ModelProvider.Cloudflare)
            throw new TacitException(TacitError.RequestInvalid, "The embedding model has no provider: it always speaks the OpenAI Embeddings protocol.");

        var file = ConfigFile.Parse(text);
        var (variable, saved) = draft.Role == ModelRole.Embedding
            ? (SettingsLoader.EmbeddingKeyVariable, file.Embedding?.ApiKey)
            : (SettingsLoader.DecisionKeyVariable, file.Decision?.ApiKey);
        var key = SettingsLoader.KeyFromEnvironment(options, variable)
            ? new SecretValue(options.Secrets[variable].Trim(), SecretSource.Environment)
            : Blank(draft.ApiKey) is { } typed ? new SecretValue(typed, SecretSource.ConfigFile)
            : saved is null || draft.ClearApiKey ? null : new SecretValue(saved, SecretSource.ConfigFile);
        var config = new ModelConfig(url, model, key, draft.Provider);
        return draft.Role == ModelRole.Embedding ? settings with { Embedding = config } : settings with { Decision = config };
    }

    private static void Apply(TacitOptions options, ConfigFile file, SettingsChanges changes)
    {
        if (changes.AllowedHosts is { } hosts)
            file.AllowedHosts = hosts.Count == 0 ? null : [.. hosts];
        if (changes.Description is { } description)
            file.Description = description.Trim().Length == 0 ? null : description.Trim();
        file.ScanMinutes = Number(changes.ScanMinutes) ?? file.ScanMinutes;
        file.IdleMinutes = Number(changes.IdleMinutes) ?? file.IdleMinutes;
        file.PullMinutes = Number(changes.PullMinutes) ?? file.PullMinutes;
        if (changes.Clients is { } clients)
            file.Clients = clients.Count == 0 ? null : [.. clients.Select(Trimmed)];
        if (changes.Embedding is { } embedding)
        {
            if (embedding.Provider is ModelProvider.Cloudflare)
                throw new TacitException(TacitError.RequestInvalid, "The embedding model has no provider: it always speaks the OpenAI Embeddings protocol.");
            file.Embedding = Changed(options, file.Embedding, embedding, "embedding", SettingsLoader.EmbeddingKeyVariable);
        }
        if (changes.Decision is { } decision)
        {
            if (decision.QueryPrefix is not null)
                throw new TacitException(TacitError.RequestInvalid, "The decision model does not support queryPrefix.");
            file.Decision = Changed(options, file.Decision, decision, "decision", SettingsLoader.DecisionKeyVariable);
        }
        file.TopK = Number(changes.TopK) ?? file.TopK;
        if (changes.AbstainThreshold is { } threshold)
            file.AbstainThreshold = threshold.ToString("R", CultureInfo.InvariantCulture);
    }

    private static ModelEntryText? Changed(TacitOptions options, ModelEntryText? model, ModelChange change, string role, string variable)
    {
        // Checked on the environment itself: a model not configured yet has no loaded key to tell where it comes from.
        if ((change.ApiKey is not null || change.ClearApiKey) && SettingsLoader.KeyFromEnvironment(options, variable))
            throw new TacitException(TacitError.SettingNotEditable, $"The {role} model's API key comes from {variable}; change it there.");
        if (change.Remove)
            return null;
        var provider = change.Provider switch
        {
            null => model?.Provider,
            ModelProvider.Cloudflare => "cloudflare",
            _ => null,
        };
        var key = change.ClearApiKey ? null : Blank(change.ApiKey) ?? model?.ApiKey;
        var queryPrefix = change.QueryPrefix is null
            ? model?.QueryPrefix
            : SettingsLoader.NormalizeQueryPrefix(change.QueryPrefix);
        return new ModelEntryText(Blank(change.Url) ?? model?.Url ?? "", Blank(change.Model) ?? model?.Model ?? "", provider, key, queryPrefix);
    }

    private static ClientEntry Trimmed(ClientEntry client) =>
        new(client.Name.Trim(), client.ContextFile.Trim(),
            client.Capture is null ? null : client.Capture.Select(arg => arg.Trim()).ToList());

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static SettingSource SourceOf(object? written) => written is null ? SettingSource.Default : SettingSource.File;

    private static Setting<T> Fixed<T>(T value, T fallback, string? written) => new(value, fallback, SourceOf(written), Editable: false);

    private static Setting<int> Editable(int value, int fallback, string? written) => new(value, fallback, SourceOf(written), Editable: true);

    // The URL as written: the loaded one is normalized, and the page edits what the file holds.
    private static ModelSetting ModelOf(TacitOptions options, ModelEntryText? written, ModelConfig? model, string variable) =>
        new(written?.Url, written?.Model, model?.Provider ?? ModelProvider.Generic,
            new ApiKeyState(SettingsLoader.KeyFromEnvironment(options, variable) ? SecretSource.Environment : written?.ApiKey is null ? null : SecretSource.ConfigFile, variable),
            written?.QueryPrefix);
}
