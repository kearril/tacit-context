using TacitContext.Core.Documents;

namespace TacitContext.Core.Tests;

public sealed class ContextCheckTests : IDisposable
{
    private readonly TestHome _home = new();

    private string Context => _home.PathFor("context");

    public void Dispose() => _home.Dispose();

    [Fact]
    public void A_clean_repository_has_no_problems()
    {
        Write("persona.md", "## Must\n- Answer briefly.\n- {\"foo\": \"bar\"} starts the config example.\n- {workstation,claude|omp} Use pwsh.\n");
        Write("workstreams/my-app.md", "---\nstatus: active\n---\n\n## Background\nA web app, see [[cache-choice]] and `[[ignored-inline]]`.\n\n```text\n[[ignored-fence]]\n```\n");
        Write("pages/cache-choice.md", Page("See [[old-cache]]."));
        Write("pages/old-cache.md", Page("Previous cache notes."));
        Write("pages/.obsidian/workspace.md", "editor state");
        Write("pages/.DS_Store", "finder");

        Assert.Empty(ContextCheck.Run(Context));
    }

    [Fact]
    public void The_benchmark_corpus_is_clean()
    {
        var corpus = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "benchmarks", "corpus");

        Assert.Empty(ContextCheck.Run(corpus));
    }

    [Fact]
    public void Misplaced_files_bad_text_invalid_tags_empty_body_and_dangling_links_are_each_reported()
    {
        Write("workstreams/My App.md", "## Background\n");
        Write("workstreams/app.md", "---\nstatus: active\n---\n\n## State\nSee [[missing-ws-link]] and `[[in-code]]`.\n");
        Write("pages/work/deploy.md", Page("Nested."));
        Write("pages/notes.md", Page("See [[missing-page]] and [[missing-page]]."));
        Write("pages/broken.md", "no front matter\n");
        Write("persona.md", "## Must\n- {dev_box} Use tmux.\n");
        Write("pages/undated-empty.md", "---\ntitle: Empty\nsummary: Has no body or date\n---\n\n");
        Write("pages/unknown-key.md", "---\ntitle: Unknown\nsummary: Extra header key\ntype: decision\nupdated: 2026-11-01\n---\n\nBody.\n");

        var problems = ContextCheck.Run(Context);

        Assert.Equal(
            [
                "pages/notes.md: links to [[missing-page]], which is not a page.",
                "pages/undated-empty.md: no updated date.",
                "pages/undated-empty.md: the page has no body.",
                "pages/unknown-key.md: YAML header (unknown key): \"type\" is not a header key; allowed: title, summary, updated.",
                "pages/work/deploy.md: not read; a page is pages/<slug>.md, flat, with a lowercase slug name.",
                "persona.md: line 2: the {...} prefix is not a tag list (a-z, 0-9, '-', joined by ',' or '|'), so the rule would apply everywhere.",
                "workstreams/My App.md: not read; a workstream is workstreams/<name>.md, flat, with a lowercase slug name.",
                "workstreams/app.md: links to [[missing-ws-link]], which is not a page.",
            ],
            problems.Where(problem => !problem.StartsWith("pages/broken.md:", StringComparison.Ordinal)));
        Assert.Contains(problems, problem => problem.StartsWith("pages/broken.md:", StringComparison.Ordinal));
    }

    [Fact]
    public void Secret_like_text_is_not_reported()
    {
        Write("persona.md", "## Must\n- Never paste sk-" + "proj-abcdefghijklmnopqrstuv.\n");
        Write("workstreams/app.md", "---\nstatus: active\n---\n\n## State\nToken ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789.\n");
        Write("pages/pem.md", Page("-----BEGIN OPENSSH " + "PRIVATE KEY-----"));

        var problems = ContextCheck.Run(Context);

        Assert.DoesNotContain(problems, p => p.Contains("possible", StringComparison.OrdinalIgnoreCase));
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
