using TacitContext.Core.Settings;

namespace TacitContext.Core.Tests;

public sealed class SettingsEditorTests : IDisposable
{
    private const string Config = """
        # Written by hand.
        server:
          port: 18990
        machine:
          name: workstation
        models:
          embedding:
            url: http://localhost:9000/v1/embeddings
            model: bge-m3
            apiKey: embed-secret
          decision:
            provider: cloudflare
            url: http://localhost:9001/v1/systemone
            model: clef
        """;

    private readonly TestHome _home = new() { HostName = "workstation" };

    public SettingsEditorTests()
    {
        Directory.CreateDirectory(_home.TacitHome);
        File.WriteAllText(ConfigPath, Config);
    }

    public void Dispose() => _home.Dispose();

    private string ConfigPath => Path.Combine(_home.TacitHome, "config.yaml");

    private string Text => File.ReadAllText(ConfigPath);

    private string Hash => SettingsEditor.Read(_home.Options(), restartNeeded: false).Hash;

    private string Save(SettingsChanges changes) => SettingsEditor.Save(_home.Options(), Hash, changes);

    [Fact]
    public void A_change_rewrites_the_file_with_only_what_differs_from_the_defaults()
    {
        Save(new SettingsChanges(TopK: 8));

        Assert.Equal("""
            server:
              port: 18990
            machine:
              name: workstation
            models:
              embedding:
                url: http://localhost:9000/v1/embeddings
                model: bge-m3
                apiKey: embed-secret
              decision:
                provider: cloudflare
                url: http://localhost:9001/v1/systemone
                model: clef
            retrieval:
              topK: 8

            """.ReplaceLineEndings("\n"), Text);

        Save(new SettingsChanges(TopK: SettingsLoader.DefaultTopK, AbstainThreshold: Search.ContextSearch.DefaultAbstain));

        Assert.DoesNotContain("retrieval", Text, StringComparison.Ordinal);
        Assert.DoesNotContain("#", Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stale_hash_is_refused_and_the_file_is_left_alone()
    {
        var stale = Hash;
        Save(new SettingsChanges(Description: "Main box"));
        var before = Text;

        var refused = Assert.Throws<TacitException>(() => SettingsEditor.Save(_home.Options(), stale, new SettingsChanges(TopK: 8)));

        Assert.Equal(TacitError.ConfigChanged, refused.Error);
        Assert.Equal(before, Text);
    }

    [Fact]
    public void A_key_left_out_is_kept_and_a_cleared_one_leaves_the_file()
    {
        Save(new SettingsChanges(Embedding: new ModelChange(Model: "bge-m3-large")));
        Assert.Contains("apiKey: embed-secret", Text, StringComparison.Ordinal);
        Assert.Contains("model: bge-m3-large", Text, StringComparison.Ordinal);

        Save(new SettingsChanges(Embedding: new ModelChange(ClearApiKey: true)));
        Assert.DoesNotContain("embed-secret", Text, StringComparison.Ordinal);

        Save(new SettingsChanges(Decision: new ModelChange(ApiKey: "decision-secret", Provider: ModelProvider.Generic)));
        Assert.Contains("apiKey: decision-secret", Text, StringComparison.Ordinal);
        Assert.DoesNotContain("provider", Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_from_the_environment_cannot_be_changed_here()
    {
        _home.EnvironmentVariables[SettingsLoader.DecisionKeyVariable] = "env-secret";
        var before = Text;

        var refused = Assert.Throws<TacitException>(() => Save(new SettingsChanges(Decision: new ModelChange(ApiKey: "other"))));

        Assert.Equal(TacitError.SettingNotEditable, refused.Error);
        Assert.Contains(SettingsLoader.DecisionKeyVariable, refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, Text);
        Assert.Equal(SecretSource.Environment, SettingsEditor.Read(_home.Options(), false).Decision.ApiKey.Source);
    }

    [Fact]
    public void A_model_is_removed_or_added_whole_and_a_half_one_is_refused()
    {
        Save(new SettingsChanges(Embedding: new ModelChange(Remove: true)));
        Assert.Null(SettingsEditor.Read(_home.Options(), false).Embedding.Url);

        var half = Assert.Throws<TacitException>(() => Save(new SettingsChanges(Embedding: new ModelChange(Url: "http://localhost:9000/v1/embeddings"))));
        Assert.Contains("models.embedding.model", half.Message, StringComparison.Ordinal);

        Save(new SettingsChanges(Embedding: new ModelChange(Url: "http://localhost:9000/v1/embeddings", Model: "bge-m3")));
        Assert.Equal("bge-m3", SettingsEditor.Read(_home.Options(), false).Embedding.Model);

        var provider = Assert.Throws<TacitException>(() => Save(new SettingsChanges(Embedding: new ModelChange(Provider: ModelProvider.Cloudflare))));
        Assert.Equal(TacitError.RequestInvalid, provider.Error);

        var decisionPrefix = Assert.Throws<TacitException>(() => Save(new SettingsChanges(Decision: new ModelChange(QueryPrefix: "query: "))));
        Assert.Equal(TacitError.RequestInvalid, decisionPrefix.Error);
    }

    [Fact]
    public void Embedding_query_prefix_round_trips_exact_whitespace_and_clears_when_blank()
    {
        const string prefix = "Instruct: Given a query, retrieve relevant passages\nQuery: ";
        Save(new SettingsChanges(Embedding: new ModelChange(QueryPrefix: prefix)));
        Assert.Equal(prefix, SettingsEditor.Read(_home.Options(), false).Embedding.QueryPrefix);
        Assert.Equal(prefix, SettingsLoader.Load(_home.Options()).Embedding!.QueryPrefix);

        // Saving an unrelated field keeps queryPrefix intact without stripping edge whitespace or newlines.
        Save(new SettingsChanges(TopK: 7));
        Assert.Equal(prefix, SettingsEditor.Read(_home.Options(), false).Embedding.QueryPrefix);

        Save(new SettingsChanges(Embedding: new ModelChange(QueryPrefix: "  ")));
        Assert.Null(SettingsEditor.Read(_home.Options(), false).Embedding.QueryPrefix);
        Assert.DoesNotContain("queryPrefix", Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Values_that_need_quoting_read_back_the_same()
    {
        Save(new SettingsChanges(
            Description: "Box: #1 - \"main\"",
            AllowedHosts: ["dev-box", "dev-box.tailnet.ts.net"],
            Clients: [new ClientEntry("claude", "~/My Files/CLAUDE.md", ["python3", "~/plugins/claude.py"]), new ClientEntry("my-agent", @"C:\Users\me\AGENTS.md")]));

        var settings = SettingsEditor.Read(_home.Options(), false);
        Assert.Equal("Box: #1 - \"main\"", settings.Description.Value);
        Assert.Equal(["dev-box", "dev-box.tailnet.ts.net"], settings.AllowedHosts.Value);
        Assert.Equal(@"C:\Users\me\AGENTS.md", settings.Clients.Value[1].ContextFile);
        Assert.Equal("~/My Files/CLAUDE.md", settings.Clients.Value[0].ContextFile);
    }

    [Fact]
    public void Words_yaml_reads_as_null_are_kept_as_text()
    {
        Save(new SettingsChanges(Description: "null", Clients: [new ClientEntry("null", "~/A.md")]));

        var settings = SettingsEditor.Read(_home.Options(), false);
        Assert.Equal("null", settings.Description.Value);
        Assert.Equal("null", settings.Clients.Value[0].Name);
        Save(new SettingsChanges(Description: "~"));
        Assert.Equal("~", SettingsEditor.Read(_home.Options(), false).Description.Value);
    }

    [Fact]
    public void A_key_from_the_environment_is_shown_and_kept_before_its_model_is_configured()
    {
        _home.EnvironmentVariables[SettingsLoader.EmbeddingKeyVariable] = "env-secret";
        Save(new SettingsChanges(Embedding: new ModelChange(Remove: true)));

        Assert.Equal(SecretSource.Environment, SettingsEditor.Read(_home.Options(), false).Embedding.ApiKey.Source);
        var refused = Assert.Throws<TacitException>(() => Save(new SettingsChanges(
            Embedding: new ModelChange(Url: "http://localhost:9000/v1/embeddings", Model: "bge-m3", ApiKey: "typed-here"))));
        Assert.Equal(TacitError.SettingNotEditable, refused.Error);
    }

    [Fact]
    public void An_empty_description_or_list_leaves_the_file()
    {
        Save(new SettingsChanges(Description: "Main box", AllowedHosts: ["dev-box"]));
        Save(new SettingsChanges(Description: " ", AllowedHosts: []));

        Assert.DoesNotContain("description", Text, StringComparison.Ordinal);
        Assert.DoesNotContain("allowedHosts", Text, StringComparison.Ordinal);
    }
}
