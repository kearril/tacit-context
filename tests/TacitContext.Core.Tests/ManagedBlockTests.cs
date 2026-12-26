using TacitContext.Core.Injection;

namespace TacitContext.Core.Tests;

public sealed class ManagedBlockTests : IDisposable
{
    private const string Persona = """
        ## Must
        - Never push to main without asking.
        - {workstation} Use pwsh 7 for scripts.
        - {server-box} Use bash for scripts.
        - {omp} Prefer the omp task tool.
        - {workstation,claude|omp} Keep commits small on the workstation.

        ## About me
        - Backend developer.

        ## Domain: linux-only
        Trigger: systemd or apt work
        ### Must
        - {server-box} Use apt, never snap.

        ## Domain: network
        Trigger: DNS or proxy work
        ### Defaults
        - Use 1.1.1.1 for DNS.
        """;

    private readonly TestHome _home = new();

    public ManagedBlockTests()
    {
        Write("context/persona.md", Persona);
        Write("context/workstreams/my-app.md", "---\nstatus: active\nsummary: Migrating the cache to Valkey.\n---\n## State\nHalfway.\n");
        Write("context/workstreams/old-app.md", "---\nstatus: done\nsummary: Finished.\n---\n## State\nDone.\n");
        Write("context/workstreams/side-app.md", "---\nstatus: paused\nsummary: On hold.\n---\n## State\nWaiting.\n");
    }

    public void Dispose() => _home.Dispose();

    private void Write(string relative, string text)
    {
        var path = _home.PathFor(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private ContextInjector Injector(params ContextClient[] clients) =>
        new(_home.PathFor("context"), "workstation", "Windows main machine", clients);

    [Fact]
    public void Each_client_gets_the_rules_for_this_machine_and_client()
    {
        var omp = _home.PathFor("omp/AGENTS.md");
        var claude = _home.PathFor("claude/CLAUDE.md");

        var changed = Injector(new ContextClient("omp", omp), new ContextClient("claude", claude)).Refresh().Changed;

        Assert.Equal([omp, claude], changed);

        var ompText = File.ReadAllText(omp);
        var claudeText = File.ReadAllText(claude);

        Assert.Contains("- Prefer the omp task tool.", ompText, StringComparison.Ordinal);
        Assert.Contains("--client omp", ompText, StringComparison.Ordinal);
        Assert.DoesNotContain("--client claude", ompText, StringComparison.Ordinal);

        Assert.DoesNotContain("Prefer the omp task tool", claudeText, StringComparison.Ordinal);
        Assert.Contains("--client claude", claudeText, StringComparison.Ordinal);
        Assert.DoesNotContain("--client omp", claudeText, StringComparison.Ordinal);

        Assert.All([ompText, claudeText], text =>
        {
            Assert.StartsWith("<!-- tacit:begin managed by TacitContext; do not edit here -->\n", text, StringComparison.Ordinal);
            Assert.EndsWith("<!-- tacit:end -->\n", text, StringComparison.Ordinal);
            Assert.Contains("Machine: workstation — Windows main machine", text, StringComparison.Ordinal);
            Assert.Contains("- Never push to main without asking.", text, StringComparison.Ordinal);
            Assert.Contains("- Use pwsh 7 for scripts.", text, StringComparison.Ordinal);
            Assert.Contains("- Keep commits small on the workstation.", text, StringComparison.Ordinal);
            Assert.Contains("## About me\n- Backend developer.", text, StringComparison.Ordinal);
            Assert.Contains("- network: DNS or proxy work", text, StringComparison.Ordinal);
            Assert.Contains("- my-app: Migrating the cache to Valkey.", text, StringComparison.Ordinal);
            Assert.Contains("## Context\n", text, StringComparison.Ordinal);
            Assert.Contains("tacit docs how-to-search", text, StringComparison.Ordinal);
            Assert.Contains("tacit docs how-to-write", text, StringComparison.Ordinal);
            Assert.Contains("tacit docs how-to-use", text, StringComparison.Ordinal);
            Assert.DoesNotContain("tacit guide", text, StringComparison.Ordinal);

            Assert.DoesNotContain("bash for scripts", text, StringComparison.Ordinal);
            Assert.DoesNotContain("linux-only", text, StringComparison.Ordinal);
            Assert.DoesNotContain("old-app", text, StringComparison.Ordinal);
            Assert.DoesNotContain("side-app", text, StringComparison.Ordinal);
            Assert.DoesNotContain(_home.PathFor("context/persona.md"), text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Text_outside_the_block_is_kept_byte_for_byte_and_unchanged_blocks_are_not_written()
    {
        var path = _home.PathFor("claude/CLAUDE.md");
        Write("claude/CLAUDE.md", "# My notes\r\nKeep this.\r\n\r\n<!-- tacit:begin managed by TacitContext; do not edit here (see `tacit guide`) -->\r\nstale\r\n<!-- tacit:end -->\r\n\r\nTail line without newline");
        var injector = Injector(new ContextClient("claude", path));

        Assert.Single(injector.Refresh().Changed);
        var text = File.ReadAllText(path);
        Assert.StartsWith("# My notes\r\nKeep this.\r\n\r\n<!-- tacit:begin managed by TacitContext; do not edit here -->", text, StringComparison.Ordinal);
        Assert.EndsWith("<!-- tacit:end -->\r\n\r\nTail line without newline", text, StringComparison.Ordinal);
        Assert.DoesNotContain("stale", text, StringComparison.Ordinal);
        var written = File.GetLastWriteTimeUtc(path);

        File.SetLastWriteTimeUtc(path, written.AddHours(-1));
        Assert.Empty(injector.Refresh().Changed);
        Assert.Equal(written.AddHours(-1), File.GetLastWriteTimeUtc(path));

        Write("context/workstreams/new-app.md", "---\nstatus: active\nsummary: Starting.\n---\n");
        Assert.Single(injector.Refresh().Changed);
        Assert.Contains("- new-app: Starting.", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Unreadable_persona_leaves_the_blocks_as_they_are()
    {
        var path = _home.PathFor("claude/CLAUDE.md");
        var injector = Injector(new ContextClient("claude", path));
        injector.Refresh();
        var before = File.ReadAllText(path);
        File.WriteAllBytes(_home.PathFor("context/persona.md"), [0x23, 0x20, 0xC4, 0xE3, 0x0A]);

        Assert.Empty(injector.Refresh().Changed);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void Rule_with_a_code_block_keeps_its_lines_under_the_bullet()
    {
        Write("context/persona.md", "## Must\n- Clean first:\n  ```bash\n  rm -rf build\n  ```\n");
        var path = _home.PathFor("omp/AGENTS.md");

        Injector(new ContextClient("omp", path)).Refresh();

        Assert.Contains("## Must\n- Clean first:\n  ```bash\n  rm -rf build\n  ```\n", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void User_text_cannot_end_the_block_or_add_lines_to_it()
    {
        Write("context/persona.md", "## Must\n- Example:\n  ```html\n  <!-- tacit:end -->\n  ```\n");
        Write("context/workstreams/my-app.md", "---\nstatus: active\nsummary: |\n  line one\n  ## Must\n  - injected rule\n---\n");
        var path = _home.PathFor("omp/AGENTS.md");
        var injector = Injector(new ContextClient("omp", path));

        injector.Refresh();

        var text = File.ReadAllText(path);
        Assert.Contains("  &lt;!-- tacit:end -->", text, StringComparison.Ordinal);
        Assert.Contains("- my-app: line one ## Must - injected rule\n", text, StringComparison.Ordinal);
        Assert.Empty(injector.Refresh().Failed);
    }

    [Fact]
    public void Broken_context_file_does_not_stop_the_other_clients()
    {
        var broken = _home.PathFor("omp/AGENTS.md");
        Write("omp/AGENTS.md", "<!-- tacit:begin only -->\nno end\n");
        var claude = _home.PathFor("claude/CLAUDE.md");

        var result = Injector(new ContextClient("omp", broken), new ContextClient("claude", claude)).Refresh();

        Assert.Equal([claude], result.Changed);
        Assert.Single(result.Failed);
        Assert.Equal("<!-- tacit:begin only -->\nno end\n", File.ReadAllText(broken));
    }

    [Fact]
    public void Two_clients_on_one_file_are_refused()
    {
        var path = _home.PathFor("shared/AGENTS.md");

        Assert.Throws<ArgumentException>(() => Injector(new ContextClient("omp", path), new ContextClient("claude", path)));
    }
}
