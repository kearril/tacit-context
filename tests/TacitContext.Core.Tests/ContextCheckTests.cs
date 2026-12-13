using TacitContext.Core.Documents;

namespace TacitContext.Core.Tests;

public sealed class ContextCheckTests : IDisposable
{
    private readonly TestHome _home = new();

    private string Context => _home.PathFor("context");

    public void Dispose() => _home.Dispose();

    [Fact]
    public void A_clean_v2_repository_has_no_problems()
    {
        Write("persona.md", "## Must\n- Answer briefly.\n- {\"foo\": \"bar\"} starts the config example.\n- {workstation,claude|omp} Use pwsh.\n");
        Write("workstreams/my-app.md", "---\nstatus: active\n---\n\n## Background\nA web app, see [[cache-choice]] and `[[ignored-inline]]`.\n\n```text\n[[ignored-fence]]\n```\n");
        Write("pages/cache-choice.md", Page("See [[old-cache]]."));
        Write("pages/old-cache.md", Page("Previous cache notes."));
        Write("pages/.obsidian/workspace.md", "editor state");
        Write("pages/.DS_Store", "finder");
        Write("candidates.md", "- [defaults] leftover candidate\n");

        Assert.Empty(ContextCheck.Run(Context));
    }

    [Fact]
    public void Leftover_candidates_file_is_ignored_even_when_corrupt()
    {
        Write("persona.md", "## Must\n- Answer briefly.\n");
        File.WriteAllBytes(Path.Combine(Context, "candidates.md"), [0x2D, 0x20, 0xFF, 0xFE, 0x0A]);

        Assert.Empty(ContextCheck.Run(Context));
    }

    [Fact]
    public void The_benchmark_corpus_is_clean_v2()
    {
        var corpus = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "benchmarks", "corpus");

        Assert.Empty(ContextCheck.Run(corpus));
    }

    [Fact]
    public void V1_leftovers_misplaced_files_bad_text_empty_body_and_dangling_links_are_each_reported()
    {
        Write("recent/2026-11-01.md", "- did things\n");
        Write("workstreams.md", "# Workstreams\n");
        Write("workstreams/My App.md", "## Background\n");
        Write("workstreams/app.md", "---\nstatus: active\n---\n\n## State\nSee [[missing-ws-link]] and `[[in-code]]`.\n");
        Write("pages/work/deploy.md", Page("Nested."));
        Write("pages/notes.md", Page("See [[missing-page]] and [[missing-page]]."));
        Write("pages/broken.md", "no front matter\n");
        File.WriteAllBytes(Path.Combine(Context, "candidates.md"), [0x2D, 0x20, 0xFF, 0xFE, 0x0A]);
        Write("persona.md", "## Must\n- {dev_box} Use tmux.\n  <!-- 2026-10-25 quote「用 tmux」 -->\n\n## Domain: network\nTrigger: Editing proxies\n### Working rules\n- Verify TLS.\n");
        Write("pages/undated-empty.md", "---\ntitle: Empty\nsummary: Has no body or date\n---\n\n");
        Write("pages/retired.md", "---\ntitle: Retired\nsummary: Old keys\ntype: decision\nupdated: 2026-11-01\n---\n\nBody.\n");

        var problems = ContextCheck.Run(Context);

        Assert.Equal(
            [
                "pages/notes.md: links to [[missing-page]], which is not a page.",
                "pages/retired.md: YAML header (unknown key): \"type\" is not a header key; allowed: title, summary, updated.",
                "pages/undated-empty.md: no updated date.",
                "pages/undated-empty.md: the page has no body.",
                "pages/work/deploy.md: not read; a page is pages/<slug>.md, flat, with a lowercase slug name.",
                "persona.md: line 2: the {...} prefix is not a tag list (a-z, 0-9, '-', joined by ',' or '|'), so the rule would apply everywhere.",
                "persona.md: line 3: a v1 source comment; v2 would read it as part of the rule above.",
                "persona.md: line 7: \"### Working rules\" is a v1 section name; use Must, Defaults, About me or Capabilities.",
                "recent: v1 only; v2 keeps work in workstreams/<name>.md and does not read this.",
                "workstreams.md: v1 only; v2 keeps work in workstreams/<name>.md and does not read this.",
                "workstreams/My App.md: not read; a workstream is workstreams/<name>.md, flat, with a lowercase slug name.",
                "workstreams/app.md: links to [[missing-ws-link]], which is not a page.",
            ],
            problems.Where(problem => !problem.StartsWith("pages/broken.md:", StringComparison.Ordinal)));
        Assert.Contains(problems, problem => problem.StartsWith("pages/broken.md:", StringComparison.Ordinal));
    }

    [Fact]
    public void High_confidence_secrets_are_reported_while_ordinary_hashes_and_examples_pass()
    {
        Write("persona.md", "## Must\n- Never paste sk-proj-abcdefghijklmnopqrstuvwxyz0123456789.\n");
        Write("workstreams/app.md", "---\nstatus: active\n---\n\n## State\nToken ghp_abcdefghijklmnopqrstuvwxyz1234567890.\n");
        Write("pages/pem.md", Page("-----BEGIN RSA PRIVATE KEY-----\nMIIEowIBAAKCAQEA\n-----END RSA PRIVATE KEY-----"));
        Write("pages/safe.md", Page("Commit hash AbCdEfGhIjKlMnOpQrStUvWxYz0123456789AbCdEfGh and password=placeholder example."));

        var problems = ContextCheck.Run(Context);

        Assert.Contains(problems, p => p.StartsWith("persona.md: possible API key:", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("workstreams/app.md: possible GitHub token:", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("pages/pem.md: possible private key:", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.StartsWith("pages/safe.md:", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("--confirm-no-secret", StringComparison.Ordinal));
    }

    [Fact]
    public void A_missing_folder_or_a_file_is_one_problem()
    {
        var file = _home.PathFor("context.txt");
        File.WriteAllText(file, "");

        Assert.Equal([$"{Context}: the folder does not exist."], ContextCheck.Run(Context));
        Assert.Equal([$"{file}: a file, not a folder."], ContextCheck.Run(file));
    }

    private static string Page(string body) => $"---\ntitle: A page\nsummary: Short summary\nupdated: 2026-11-01\n---\n\n{body}\n";

    private void Write(string relative, string text)
    {
        var path = Path.Combine(Context, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
