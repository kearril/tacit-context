using TacitContext.Core.Documents;
using TacitContext.Core.Sync;

namespace TacitContext.Core.Tests;

public sealed class DocumentFormatTests
{
    [Fact]
    public void Persona_reads_every_section_domain_and_tag_prefix_without_loss()
    {
        var rules = string.Concat(Enumerable.Range(1, 45).Select(n => $"- Default rule number {n} with enough words to add up.\n"));
        var persona = PersonaText.Parse(
            $"""
            ## Must
            - Never push to main without asking.
            - {"{workstation,claude|omp}"} Use pwsh 7 for scripts.
            - {"{\"foo\": \"bar\"}"} is how the config example starts.
              It continues on an indented line.

            ## Defaults
            {rules}
            ## About me
            Backend developer who works across two machines.

            ## Capabilities
            - {"{DEV-BOX}"} Docker is available.

            ## Domain: network
            Trigger: Editing firewall or proxy settings
            ### Must
            - Always verify the TLS chain.
            ### Defaults
            - {"{workstation}"} Prefer tailscale ssh.
            """.ReplaceLineEndings("\r\n"));

        Assert.Empty(persona.Problems);
        Assert.Equal(["Must", "Defaults", "About me", "Capabilities"], persona.Sections.Select(section => section.Name));

        var must = persona.Section("Must")!.Rules;
        Assert.Equal(3, must.Count);
        Assert.Null(must[0].Tags);
        Assert.Equal("Use pwsh 7 for scripts.", must[1].Text);
        Assert.Equal("{workstation,claude|omp}", must[1].Tags!.ToString());
        Assert.Null(must[2].Tags);
        Assert.Equal("{\"foo\": \"bar\"} is how the config example starts.\nIt continues on an indented line.", must[2].Text);

        Assert.Equal(45, persona.Section("Defaults")!.Rules.Count);
        Assert.Equal("Backend developer who works across two machines.", persona.Section("About me")!.Body);
        Assert.Equal("{dev-box}", persona.Section("Capabilities")!.Rules[0].Tags!.ToString());

        var network = persona.Domain("network")!;
        Assert.Equal("Editing firewall or proxy settings", network.Trigger);
        Assert.Equal(["Must", "Defaults"], network.Sections.Select(section => section.Name));
        Assert.Equal("Always verify the TLS chain.", network.Sections[0].Rules[0].Text);
        Assert.Equal("{workstation}", network.Sections[1].Rules[0].Tags!.ToString());
    }

    [Theory]
    [InlineData("{workstation,claude|omp}", "workstation", "omp", true)]
    [InlineData("{workstation,claude|omp}", "workstation", "antigravity", false)]
    [InlineData("{workstation,claude|omp}", "dev-box", "claude", false)]
    [InlineData("{workstation}", "dev-box", "claude", false)]
    [InlineData("{workstation|dev-box}", "dev-box", "claude", true)]
    [InlineData("{claude}", "workstation", "claude", true)]
    [InlineData("{dev-box}", "Dev-Box", "claude", true)]
    public void Tag_prefix_joins_commas_with_and_and_bars_with_or(string prefix, string machine, string client, bool applies)
    {
        var (tags, text) = ApplyTags.Split(prefix + " Rule text");

        Assert.Equal("Rule text", text);
        Assert.Equal(applies, tags!.Matches(machine, client));
    }

    [Theory]
    [InlineData("{\"foo\": \"bar\"} text")]
    [InlineData("{a, b} text")]
    [InlineData("{a}text")]
    [InlineData("{} text")]
    [InlineData("{a,} text")]
    public void Text_that_only_looks_like_a_tag_prefix_stays_part_of_the_rule(string text)
    {
        var (tags, rest) = ApplyTags.Split(text);

        Assert.Null(tags);
        Assert.Equal(text, rest);
    }

    [Fact]
    public void Persona_reports_unknown_sections_and_domains_without_trigger()
    {
        var persona = PersonaText.Parse("## Preferences\n- old v1 heading\n\n## Domain: network\n### Must\n- rule\n");

        Assert.Equal(["unknown section", "domain trigger"], persona.Problems.Select(problem => problem.Kind));
        Assert.Equal(1, persona.Problems[0].Line);
    }

    [Fact]
    public void Persona_rule_keeps_its_indented_code_block()
    {
        var persona = PersonaText.Parse("## Must\n- Clean before a release build:\n  ```bash\n  rm -rf build\n\n    echo done\n  ```\n  then rebuild.\n- Next rule.\n");

        Assert.Empty(persona.Problems);
        Assert.Equal(
            ["Clean before a release build:\n```bash\nrm -rf build\n\n  echo done\n```\nthen rebuild.", "Next rule."],
            persona.Section("Must")!.Rules.Select(rule => rule.Text));
    }

    [Fact]
    public void Persona_reports_text_before_the_first_section()
    {
        var persona = PersonaText.Parse("# Persona\n\n- A loose rule\n\n## Must\n- rule\n");

        Assert.Equal([("outside sections", (int?)3)], persona.Problems.Select(problem => (problem.Kind, problem.Line)));
    }

    [Fact]
    public void Workstream_with_template_and_custom_sections_reads_status_and_summary()
    {
        var workstream = WorkstreamText.Parse(
            """
            ---
            status: active
            summary: Move my-app to the new database
            ---

            ## Background
            Repository lives under ~/src/my-app.

            ## State
            Schema migrated. Next: switch reads.

            ## Experiments
            - Tried logical replication.

            ## Log
            - 2026-11-02 workstation: migrated schema
            """);

        Assert.Empty(workstream.Problems);
        Assert.Equal("active", workstream.Status);
        Assert.Equal("Move my-app to the new database", workstream.Summary);
        Assert.Equal(["Background", "State", "Experiments", "Log"], workstream.Sections.Select(section => section.Name));
    }

    [Theory]
    [InlineData("## Background\nWhy.\n\n## State\n- Schema migrated. Next: switch reads.\n", "Schema migrated.")]
    [InlineData("## State\n迁移完成。下一步切换读流量。\n", "迁移完成。")]
    [InlineData("## Background\n\n## Where\nRepository at ~/src/my-app\n", "Repository at ~/src/my-app")]
    [InlineData("## State\n```bash\nmake test\n```\nTests pass. Next: release.\n", "Tests pass.")]
    public void Workstream_summary_falls_back_to_the_first_sentence(string body, string summary)
    {
        var workstream = WorkstreamText.Parse("---\nstatus: paused\n---\n" + body);

        Assert.Empty(workstream.Problems);
        Assert.Equal(summary, workstream.Summary);
    }

    [Theory]
    [InlineData("---\nsummary: x\n---\n## State\nok\n", "status")]
    [InlineData("---\nstatus: blocked\n---\n## State\nok\n", "status")]
    [InlineData("## State\nok\n", "yaml header")]
    public void Workstream_without_a_valid_status_is_a_format_problem(string text, string kind)
    {
        Assert.Equal([kind], WorkstreamText.Parse(text).Problems.Select(problem => problem.Kind));
    }

    [Fact]
    public void Page_reads_header_body_and_wikilinks_outside_code()
    {
        var page = PageText.Parse(
            """
            ---
            title: Valkey replaces Redis
            summary: Migrated session cache from Redis to Valkey.
            updated: 2026-11-02
            ---

            ## Decision
            Use Valkey, see [[incident-a]] and [[guide-b|指南]]. Again [[incident-a]].
            Inline `[[ignored-inline]]` is code.

            ```text
            [[ignored-code]]
            ```
            """);

        Assert.Empty(page.Problems);
        Assert.Equal(("Valkey replaces Redis", "Migrated session cache from Redis to Valkey."), (page.Title, page.Summary));
        Assert.Equal(new DateOnly(2026, 11, 2), page.Updated);
        Assert.True(page.HasBody);
        Assert.Equal(["incident-a", "guide-b"], page.Links);
    }

    [Fact]
    public void Page_allows_missing_updated_and_detects_empty_body()
    {
        var undated = PageText.Parse("---\ntitle: T\nsummary: Short summary\n---\nBody.\n");
        var emptyBody = PageText.Parse("---\ntitle: T\nsummary: Short summary\nupdated: 2026-11-02\n---\n\n");

        Assert.Empty(undated.Problems);
        Assert.Null(undated.Updated);
        Assert.True(undated.HasBody);
        Assert.Empty(emptyBody.Problems);
        Assert.False(emptyBody.HasBody);
    }

    [Fact]
    public void Page_reports_retired_keys_missing_fields_multiline_values_and_bad_date()
    {
        var retired = PageText.Parse("---\ntitle: T\nsummary: S\ntype: decision\ntags: [a]\nverified: 2026-11-02\nsupersedes: [old]\ndeprecated: true\nupdated: 2026/11/02\n---\nBody.\n");
        Assert.Equal(
            ["unknown key", "unknown key", "unknown key", "unknown key", "unknown key", "updated"],
            retired.Problems.Select(problem => problem.Kind));

        var missing = PageText.Parse("---\nupdated: 2026-11-02\n---\nBody.\n");
        Assert.Equal(["title", "summary"], missing.Problems.Select(problem => problem.Kind));

        var multiline = PageText.Parse("---\ntitle: |\n  Line 1\n  Line 2\nsummary: |\n  One\n  Two\nupdated: 2026-11-02\n---\nBody.\n");
        Assert.Equal(["title", "summary"], multiline.Problems.Select(problem => problem.Kind));
    }
}
