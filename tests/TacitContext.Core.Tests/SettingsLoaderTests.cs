using TacitContext.Core.Settings;

namespace TacitContext.Core.Tests;

public sealed class SettingsLoaderTests
{
    private const string Models = """
        models:
          embedding:
            url: http://localhost:9000/v1
            model: bge-m3
          decision:
            url: http://localhost:9001/v1
            model: jev
            apiKey: plain-decision-key
        """;

    private static readonly string Home = Path.Combine(Path.GetTempPath(), "dev");

    private static string At(string relative) => Path.GetFullPath(Path.Combine(Home, relative));

    private static TacitOptions Options(Dictionary<string, string>? secrets = null) => new()
    {
        TacitHome = At(".tacit"),
        UserHome = Home,
        HostName = "Dev-Box.local",
        Secrets = secrets ?? [],
    };

    private static TacitSettings Read(string yaml, Dictionary<string, string>? secrets = null) =>
        SettingsLoader.Read(Options(secrets), At(".tacit/config.yaml"), yaml);

    private static string Problems(string yaml) =>
        Assert.Throws<TacitException>(() => Read(yaml)).Message;

    [Fact]
    public void Models_alone_give_the_defaults()
    {
        var settings = Read(Models);

        Assert.Equal(18888, settings.Port);
        Assert.Empty(settings.AllowedHosts);
        Assert.Equal("dev-box", settings.Machine.Name);
        Assert.Equal(At(".tacit/context"), settings.ContextPath);
        Assert.Equal(At(".tacit/raw"), settings.RawPath);
        Assert.Equal((15, 5, 5), (settings.ScanMinutes, settings.IdleMinutes, settings.PullMinutes));
        Assert.Equal((5, 0.85), (settings.TopK, settings.AbstainThreshold));
        Assert.Empty(settings.Clients);
        Assert.Equal(At(".tacit/cache/index.db"), settings.IndexPath);
        Assert.Null(settings.Embedding!.ApiKey);
    }

    [Fact]
    public void Models_may_be_left_out_but_a_written_one_needs_url_and_model()
    {
        var none = Read("");
        Assert.Null(none.Embedding);
        Assert.Null(none.Decision);

        var one = Read("models:\n  embedding:\n    url: http://localhost:9000/v1\n    model: bge-m3\n");
        Assert.NotNull(one.Embedding);
        Assert.Null(one.Decision);

        var half = Problems("models:\n  embedding:\n    url: http://localhost:9000/v1\n");
        Assert.Contains("models.embedding.model: Required.", half, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_decision_model_has_a_provider()
    {
        var cloudflare = Read("models:\n  decision:\n    provider: cloudflare\n    url: http://localhost:9001/v1\n    model: clef\n");
        Assert.Equal(ModelProvider.Cloudflare, cloudflare.Decision!.Provider);

        var embedding = Problems("models:\n  embedding:\n    provider: cloudflare\n    url: http://localhost:9000/v1\n    model: bge-m3\n");
        Assert.Contains("models.embedding.provider: Unknown key.", embedding, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("backup:\n  keep: 3\n", "backup: Unknown key.")]
    [InlineData("sync:\n  remote: git@example.com:me/context.git\n", "sync.remote: Unknown key.")]
    [InlineData("language: zh\n", "language: Unknown key.")]
    public void Unknown_keys_are_refused_with_their_path(string extra, string problem)
    {
        Assert.Contains(problem, Problems(Models + "\n" + extra), StringComparison.Ordinal);
    }

    [Fact]
    public void Clients_are_read_with_capture_commands_and_checked()
    {
        var settings = Read(Models + """

            clients:
              - name: claude
                contextFile: ~/.claude/CLAUDE.md
                capture: [python3, --flag, ~/plugins/claude.py]
              - name: custom-db
                contextFile: ~/.custom/AGENTS.md
                capture: [nonexistent-bin-xyz, ~/scripts/export.py]
              - name: my-agent
                contextFile: ~/my-agent/AGENTS.md
            """);

        Assert.Equal(3, settings.Clients.Count);
        Assert.Equal("claude", settings.Clients[0].Name);
        Assert.Equal(At(".claude/CLAUDE.md"), settings.Clients[0].ContextFile);
        // Only leading ~ arguments expand home; bare command names and flags stay verbatim (no Path.GetFullPath).
        Assert.Equal(["python3", "--flag", Path.Combine(Home, "plugins/claude.py")], settings.Clients[0].Capture);

        // capture is syntax-checked only (no disk/PATH existence check).
        Assert.Equal("custom-db", settings.Clients[1].Name);
        Assert.Equal(["nonexistent-bin-xyz", Path.Combine(Home, "scripts/export.py")], settings.Clients[1].Capture);

        Assert.Equal("my-agent", settings.Clients[2].Name);
        Assert.Null(settings.Clients[2].Capture);

        var shared = Problems(Models + "\nclients:\n  - name: claude\n    contextFile: ~/AGENTS.md\n  - name: omp\n    contextFile: ~/AGENTS.md\n");
        Assert.Contains("share the context file", shared, StringComparison.Ordinal);

        var emptyCapture = Problems(Models + "\nclients:\n  - name: claude\n    contextFile: ~/A.md\n    capture: []\n");
        Assert.Contains("clients[0].capture:", emptyCapture, StringComparison.Ordinal);

        var blankCaptureItem = Problems(Models + "\nclients:\n  - name: claude\n    contextFile: ~/A.md\n    capture: [python3, '   ']\n");
        Assert.Contains("clients[0].capture[1]:", blankCaptureItem, StringComparison.Ordinal);

        var scalarCapture = Problems(Models + "\nclients:\n  - name: claude\n    contextFile: ~/A.md\n    capture: python3\n");
        Assert.Contains("clients[0].capture:", scalarCapture, StringComparison.Ordinal);
    }

    [Fact]
    public void Environment_keys_win_over_the_file_and_are_never_printed()
    {
        var settings = Read(Models, new Dictionary<string, string> { [SettingsLoader.DecisionKeyVariable] = "env-decision-key" });

        Assert.Equal("env-decision-key", settings.Decision!.ApiKey!.Value);
        Assert.Equal(SecretSource.Environment, settings.Decision.ApiKey.Source);
        Assert.DoesNotContain("env-decision-key", settings.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("plain-decision-key", settings.ToString(), StringComparison.Ordinal);
        Assert.Equal("plain-decision-key", Read(Models).Decision!.ApiKey!.Value);
    }

    [Fact]
    public void Bad_values_are_all_reported_together()
    {
        var message = Problems(Models + "\nserver:\n  port: 70000\nmachine:\n  name: Dev Box\nretrieval:\n  abstainThreshold: 2\n");

        Assert.Contains("server.port", message, StringComparison.Ordinal);
        Assert.Contains("machine.name", message, StringComparison.Ordinal);
        Assert.Contains("retrieval.abstainThreshold", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Allowed_hosts_are_normalized_and_checked()
    {
        var settings = Read(Models + "\nserver:\n  allowedHosts: [Dev-Box, dev-box.tailnet.ts.net, dev-box]\n");

        Assert.Equal(["dev-box", "dev-box.tailnet.ts.net"], settings.AllowedHosts);
        Assert.Contains("server.allowedHosts", Problems(Models + "\nserver:\n  allowedHosts: dev-box\n"), StringComparison.Ordinal);
        Assert.Contains("server.allowedHosts[0]", Problems(Models + "\nserver:\n  allowedHosts: [\"dev-box:18888\"]\n"), StringComparison.Ordinal);
        Assert.Contains("server.allowedHosts[0]", Problems(Models + "\nserver:\n  allowedHosts: [\"http://dev-box\"]\n"), StringComparison.Ordinal);
        Assert.Contains("server.allowedHosts[0]", Problems(Models + "\nserver:\n  allowedHosts: [\"100.64.0.1\"]\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_second_document_is_refused()
    {
        Assert.Contains("one YAML document", Problems(Models + "\n---\nserver:\n  port: 1\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Context_and_raw_paths_cannot_overlap()
    {
        Assert.Contains("raw.path:", Problems(Models + "\ncontext:\n  path: ~/shared\nraw:\n  path: ~/shared\n"), StringComparison.Ordinal);
        Assert.Contains("raw.path:", Problems(Models + "\ncontext:\n  path: ~/shared\nraw:\n  path: ~/shared/raw\n"), StringComparison.Ordinal);
        Assert.Contains("raw.path:", Problems(Models + "\ncontext:\n  path: ~/shared/context\nraw:\n  path: ~/shared\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Embedding_query_prefix_keeps_whitespace_and_line_breaks_while_decision_rejects_it()
    {
        const string prefix = "Instruct: Retrieve relevant passages\nQuery: ";
        var loaded = Read("""
            models:
              embedding:
                url: http://localhost:11434/v1/embeddings
                model: harrier
                queryPrefix: "Instruct: Retrieve relevant passages\r\nQuery: "
            """);
        Assert.Equal(prefix, loaded.Embedding!.QueryPrefix);

        var blank = Read("""
            models:
              embedding:
                url: http://localhost:11434/v1/embeddings
                model: harrier
                queryPrefix: "   \n  "
            """);
        Assert.Null(blank.Embedding!.QueryPrefix);

        var bad = Problems("""
            models:
              decision:
                url: http://localhost:11435/v1/choose
                model: jev
                queryPrefix: "query: "
            """);
        Assert.Contains("models.decision.queryPrefix: Unknown key.", bad, StringComparison.Ordinal);
    }
}
