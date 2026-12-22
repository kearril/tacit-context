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
        Write("context/candidates.md", "- [must] Candidate rule waiting for review.\n");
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
        Assert.Equal(
            """
            <!-- tacit:begin managed by TacitContext; do not edit here (see `tacit guide`) -->
            Machine: workstation — Windows main machine

            ## Must
            - Never push to main without asking.
            - Use pwsh 7 for scripts.
            - Prefer the omp task tool.
            - Keep commits small on the workstation.

            ## About me
            - Backend developer.

            ## Domains
            When one applies, run `tacit persona <domain> --client omp` and follow its rules.
            - network: DNS or proxy work

            ## Workstreams
            When the work enters one, run `tacit ws show <name>` first.
            - my-app: Migrating the cache to Valkey.

            ## Context
            - Verify what files, commands or tools can show before acting on it.
            - Before guessing past decisions, preferences, setup details or prior fixes not visible in current files, search with `tacit page search <query>` or `tacit raw search <query>` (write a specific question or phrase with key identifiers; narrow `raw` with `--since`/`--cwd`/`--client`), or use `tacit raw find <keywords>` for zero-model lexical lookup (all space-separated terms in one chunk by default, newest first; supports `"quoted phrases"`, `--any`, `--sort relevance`).
            - Write proactively: update a workstream on milestones or pauses; save decisions, troubleshooting lessons and lookup facts useful in future sessions as pages under `pages/` and link them with `[[slug]]` from related workstreams and pages; write right away when the user asks to save something.
            - Persona (`persona.md`): edit directly only when the user asks or agrees; when you notice a lasting preference or correction on your own, mention it briefly in your reply and wait for confirmation.
            - Browse: `tacit page list`, `tacit page show <slug>`, `tacit raw list`, `tacit raw show <id>[#Lfrom-to]`. Run `tacit guide` before writing or editing `persona.md` or `pages/`, or when unsure how.
            <!-- tacit:end -->

            """.ReplaceLineEndings("\n"),
            File.ReadAllText(omp));

        var claudeText = File.ReadAllText(claude);
        Assert.DoesNotContain("Prefer the omp task tool", claudeText, StringComparison.Ordinal);
        Assert.Contains("- Keep commits small on the workstation.", claudeText, StringComparison.Ordinal);
        Assert.Contains("--client claude", claudeText, StringComparison.Ordinal);
        Assert.DoesNotContain("--client omp", claudeText, StringComparison.Ordinal);
        Assert.All<string>([File.ReadAllText(omp), claudeText], text =>
        {
            Assert.DoesNotContain("edit context via tacit", text, StringComparison.Ordinal);
            var contextSection = text[(text.IndexOf("## Context\n", StringComparison.Ordinal))..];
            Assert.DoesNotContain("tacit ws show", contextSection, StringComparison.Ordinal);
            Assert.DoesNotContain("tacit persona", contextSection, StringComparison.Ordinal);
            Assert.DoesNotContain("bash for scripts", text, StringComparison.Ordinal);
            Assert.DoesNotContain("linux-only", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Candidate rule", text, StringComparison.Ordinal);
            Assert.DoesNotContain("old-app", text, StringComparison.Ordinal);
            Assert.DoesNotContain("side-app", text, StringComparison.Ordinal);
            Assert.DoesNotContain("tacit search", text, StringComparison.Ordinal);
            Assert.DoesNotContain("raw clear", text, StringComparison.Ordinal);
            Assert.DoesNotContain("tacit rules", text, StringComparison.Ordinal);
            Assert.DoesNotContain("candidates.md", text, StringComparison.Ordinal);
            Assert.DoesNotContain("--confirmed", text, StringComparison.Ordinal);
            Assert.DoesNotContain(_home.PathFor("context/persona.md"), text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Text_outside_the_block_is_kept_byte_for_byte_and_unchanged_blocks_are_not_written()
    {
        var path = _home.PathFor("claude/CLAUDE.md");
        Write("claude/CLAUDE.md", "# My notes\r\nKeep this.\r\n\r\n<!-- tacit:begin managed by TacitMemory; edit memory via tacit, not here -->\r\nstale\r\n<!-- tacit:end -->\r\n\r\nTail line without newline");
        var injector = Injector(new ContextClient("claude", path));

        Assert.Single(injector.Refresh().Changed);
        var text = File.ReadAllText(path);
        Assert.StartsWith("# My notes\r\nKeep this.\r\n\r\n<!-- tacit:begin managed", text, StringComparison.Ordinal);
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
