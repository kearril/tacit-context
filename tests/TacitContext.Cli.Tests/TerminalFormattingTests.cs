using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TacitContext.Core.Service;
using TacitContext.Core.Tests;

namespace TacitContext.Cli.Tests;

[Collection(CliCollection.Name)]
public sealed partial class TerminalFormattingTests : IAsyncDisposable
{
    private readonly CliHarness _cli = new();

    public ValueTask DisposeAsync() => _cli.DisposeAsync();

    [Fact]
    public void DisplayWidth_and_Truncate_handle_cjk_ansi_and_combining_marks()
    {
        Assert.Equal(5, TerminalStyle.DisplayWidth("hello"));
        Assert.Equal(4, TerminalStyle.DisplayWidth("中文"));
        Assert.Equal(9, TerminalStyle.DisplayWidth("中文abc全"));
        Assert.Equal(6, TerminalStyle.DisplayWidth("\x1b[36m中文\x1b[0m12"));
        Assert.Equal(1, TerminalStyle.DisplayWidth("e\u0301"));

        Assert.Equal("中文测…", TerminalStyle.Truncate("中文测试标题很长", maxWidth: 7, unicode: true));
        Assert.Equal("中文测.", TerminalStyle.Truncate("中文测试标题很长", maxWidth: 7, unicode: false));
        Assert.True(TerminalStyle.DisplayWidth(TerminalStyle.Truncate("中文测试标题很长", maxWidth: 6)) <= 6);
        Assert.Equal("short", TerminalStyle.Truncate("short", maxWidth: 10));

        // TableCell with Tail: never silently drops Tail at headWidth == maxWidth or remaining == 1.
        var style = new TerminalStyle(color: true, interactive: true, unicode: true);
        var cell = new TableCell("[proj]", style.Accent, " long summary", style.Dim);
        Assert.Equal("\x1b[36m[proj]\x1b[0m\x1b[2m long summary\x1b[0m", cell.RenderTruncated(maxWidth: 30, unicode: true));
        Assert.Equal("\x1b[36m[proj…\x1b[0m", cell.RenderTruncated(maxWidth: 6, unicode: true));
        Assert.Equal("\x1b[36m[proj]\x1b[0m\x1b[2m…\x1b[0m", cell.RenderTruncated(maxWidth: 7, unicode: true));
        Assert.Equal("\x1b[36m[proj]\x1b[0m\x1b[2m…\x1b[0m", cell.RenderTruncated(maxWidth: 8, unicode: true));
        Assert.Equal("\x1b[36m[proj]\x1b[0m\x1b[2m l…\x1b[0m", cell.RenderTruncated(maxWidth: 9, unicode: true));

        // TERM=dumb disables interactive mode and spinner even when stderr is a terminal.
        var previousTerm = Environment.GetEnvironmentVariable("TERM");
        try
        {
            Environment.SetEnvironmentVariable("TERM", "dumb");
            Assert.False(TerminalStyle.IsInteractive(isTerminal: true));
            Assert.False(TerminalStyle.AllowsColor(isTerminal: true));
            Environment.SetEnvironmentVariable("TERM", "xterm-256color");
            Assert.True(TerminalStyle.IsInteractive(isTerminal: true));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TERM", previousTerm);
        }
    }

    [Fact]
    public void ProgressBar_never_overstates_incomplete_work_and_falls_back_to_ascii()
    {
        var unicodeStyle = new TerminalStyle(color: false, interactive: true, unicode: true);
        Assert.Equal("────────── 0%", unicodeStyle.ProgressBar(0, 100));
        Assert.Equal("━━━━━━━━── 82%", unicodeStyle.ProgressBar(82, 100));
        Assert.Equal("━━━━━━━━━─ 99%", unicodeStyle.ProgressBar(999, 1000));
        Assert.Equal("━━━━━━━━━━ 100%", unicodeStyle.ProgressBar(100, 100));
        Assert.Equal("", unicodeStyle.ProgressBar(0, 0));

        var asciiStyle = new TerminalStyle(color: false, interactive: true, unicode: false);
        Assert.Equal("########-- 80%", asciiStyle.ProgressBar(8, 10));
        Assert.Equal("########## 100%", asciiStyle.ProgressBar(10, 10));
    }

    [Fact]
    public void AppendTable_aligns_cjk_columns_uses_wide_width_and_preserves_ansi_when_truncating()
    {
        var style = new TerminalStyle(color: true, width: 130, interactive: true, unicode: true);
        Assert.Equal(130, style.Width);
        Assert.Equal(TerminalStyle.MaxWidth, style.WrapWidth);

        TableColumn[] columns = [new("NAME"), new("COUNT", RightAlign: true), new("TITLE", Flex: true)];
        var longTitle = new string('x', 130);
        TableRow[] rows =
        [
            new([new("中文名", style.Accent), new("12", style.Dim), new("短标题")]),
            new([new("ascii", style.Accent), new("3", style.Dim), new(longTitle, style.Bold)], "  ╰─ detail"),
        ];

        var sb = new StringBuilder();
        style.AppendTable(sb, columns, rows);
        var lines = sb.ToString().TrimEnd().Split('\n');
        Assert.Equal(4, lines.Length);

        var plainHeader = StripAnsi(lines[0]);
        var plainRow1 = StripAnsi(lines[1]);
        var plainRow2 = StripAnsi(lines[2]);
        Assert.Equal(
            TerminalStyle.DisplayWidth(plainHeader[..plainHeader.IndexOf("TITLE", StringComparison.Ordinal)]),
            TerminalStyle.DisplayWidth(plainRow1[..plainRow1.IndexOf("短标题", StringComparison.Ordinal)]));
        Assert.Equal(
            TerminalStyle.DisplayWidth(plainHeader[..plainHeader.IndexOf("TITLE", StringComparison.Ordinal)]),
            TerminalStyle.DisplayWidth(plainRow2[..plainRow2.IndexOf('x')]));

        // Wide terminal (130 cols) retains more than 100 columns before truncating, and keeps closing ANSI reset.
        Assert.True(TerminalStyle.DisplayWidth(lines[2]) > 100);
        Assert.True(TerminalStyle.DisplayWidth(lines[2]) <= 130);
        Assert.EndsWith("…\x1b[0m", lines[2], StringComparison.Ordinal);
        Assert.Equal("  ╰─ detail", lines[3]);

        // Empty trailing right-aligned cells must not emit trailing spaces.
        var sparse = new StringBuilder();
        style.AppendTable(
            sparse,
            [new("CLIENT"), new("ADDED", RightAlign: true), new("SKIPPED", RightAlign: true)],
            [new([new("claude"), new("error", style.Red), TableCell.Empty], "  ╰─ failed")]);
        var sparseRow = sparse.ToString().Split('\n')[1];
        Assert.False(sparseRow.EndsWith(' '), $"Unexpected trailing spaces in '{sparseRow}'.");
    }

    [Fact]
    public async Task Spinner_skips_non_tty_json_and_fast_operations_and_clears_deterministically()
    {
        var clock = new FixedTime(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));

        // Non-TTY never writes anything.
        var nonTtyErr = new CapturedText();
        var nonTty = new CliConsole(new CapturedText(), nonTtyErr, ErrorColor: false, ErrorInteractive: false);
        await using (var s = TerminalSpinner.Start(nonTty, "Working...", enabled: true, time: clock))
            Assert.Null(s);
        Assert.Empty(nonTtyErr.Text);

        // Disabled (e.g. --json) on TTY never writes anything.
        var disabledErr = new CapturedText();
        var tty = new CliConsole(new CapturedText(), disabledErr, ErrorColor: true, ErrorInteractive: true);
        await using (var s = TerminalSpinner.Start(tty, "Working...", enabled: false, time: clock))
            Assert.Null(s);
        Assert.Empty(disabledErr.Text);

        // Fast operation finishes before debounce delay: no flicker written.
        var fastErr = new CapturedText();
        var fastTty = new CliConsole(new CapturedText(), fastErr, ErrorColor: true, ErrorInteractive: true);
        await using (TerminalSpinner.Start(fastTty, "Fast...", enabled: true, time: clock))
        {
            clock.Elapse(TimeSpan.FromMilliseconds(50));
        }
        Assert.Empty(fastErr.Text);

        // Slow operation draws frames, shows elapsed seconds after 1s, and erases cleanly even when an exception escapes.
        var slowErr = new CapturedText();
        var slowTty = new CliConsole(new CapturedText(), slowErr, ErrorColor: true, ErrorInteractive: true, Unicode: true);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var spinner = TerminalSpinner.Start(slowTty, "Scanning...", enabled: true, time: clock);
            await WaitUntilAsync(() =>
            {
                clock.Elapse(TimeSpan.FromMilliseconds(150));
                return slowErr.Text.Contains("⠋", StringComparison.Ordinal);
            });
            await WaitUntilAsync(() =>
            {
                clock.Elapse(TimeSpan.FromMilliseconds(1100));
                return slowErr.Text.Contains("1.2s", StringComparison.Ordinal) || slowErr.Text.Contains("1.3s", StringComparison.Ordinal);
            });
            throw new InvalidOperationException("boom");
        });
        Assert.Contains("Scanning...", slowErr.Text, StringComparison.Ordinal);
        Assert.Contains("⠋", slowErr.Text, StringComparison.Ordinal);
        Assert.Matches(@"\d+\.\ds", slowErr.Text);
        Assert.EndsWith("\r\x1b[2K", slowErr.Text, StringComparison.Ordinal);

        // ASCII fallback uses ASCII frames.
        var asciiErr = new CapturedText();
        var asciiTty = new CliConsole(new CapturedText(), asciiErr, ErrorColor: false, ErrorInteractive: true, Unicode: false);
        await using (TerminalSpinner.Start(asciiTty, "Probing...", enabled: true, time: clock))
        {
            await WaitUntilAsync(() =>
            {
                clock.Elapse(TimeSpan.FromMilliseconds(150));
                return asciiErr.Text.Contains("| Probing...", StringComparison.Ordinal);
            });
        }
        Assert.Contains("| Probing...", asciiErr.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("⠋", asciiErr.Text, StringComparison.Ordinal);
        Assert.EndsWith("\r\x1b[2K", asciiErr.Text, StringComparison.Ordinal);
    }

    private static async Task WaitUntilAsync(Func<bool> step)
    {
        for (var i = 0; i < 40; i++)
        {
            await Task.Yield();
            if (step())
                return;
            await Task.Delay(5);
        }
        Assert.Fail("Spinner did not reach expected state under FixedTime.");
    }

    [Fact]
    public async Task Interactive_commands_render_icons_headers_progress_and_keep_non_tty_and_json_clean()
    {
        await _cli.InitAsync();
        const string longSummary = "本地缓存淘汰与超时约定：这是一条超过一百二十列显示宽度的完整摘要文本，用来验证交互终端下 page list 绝不会把 summary 截断成省略号结尾-TAIL-OK";
        CliHarness.Commit(_cli.Context, "pages/cache-guide.md", $"""
            ---
            title: 缓存配置指南
            summary: {longSummary}
            updated: 2026-10-15
            ---

            CacheTimeoutToken is 30 seconds for local lookups.
            """);
        CliHarness.Commit(_cli.Context, "workstreams/my-app.md", """
            ---
            status: active
            summary: 应用主线迭代与发布
            ---

            ## State
            Running smoothly.
            """);
        CliHarness.Commit(_cli.Raw, "workstation/claude/2026-10/s1.jsonl",
            """
            {"role":"meta","title":"排查缓存超时问题","cwd":"/work/my-app"}
            {"role":"user","ts":"2026-10-15T08:00:00Z","text":"Why did the cache timeout trigger?"}
            {"role":"tool","ts":"2026-10-15T08:00:05Z","summary":"rg timeout src/"}
            {"role":"assistant","ts":"2026-10-15T08:00:10Z","text":"Because the local cache timeout is 30s."}
            """);
        await _cli.StartServiceAsync();
        _cli.Models.Choose = (state, options) =>
        {
            var matched = options.FirstOrDefault(option =>
                option.Key != "none"
                && option.Value.Contains("CacheTimeoutToken", StringComparison.Ordinal)
                && state.Contains("CacheTimeoutToken", StringComparison.Ordinal));
            var winner = matched.Key ?? "none";
            return options.Keys.ToDictionary(key => key, key => key == winner ? 0.95 : 0.05 / Math.Max(1, options.Count - 1));
        };

        // status: TTY colored vs NO_COLOR TTY vs ASCII TTY vs non-TTY
        var statusTty = await _cli.RunAsync(["status"], outColor: true);
        Assert.Equal(0, statusTty.ExitCode);
        Assert.Contains("\x1b[", statusTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("✓", statusTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("━", statusTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("╰─", statusTty.Stdout, StringComparison.Ordinal);

        var statusNoColor = await _cli.RunAsync(["status"], outColor: false, outInteractive: true);
        Assert.Equal(0, statusNoColor.ExitCode);
        Assert.DoesNotContain("\x1b[", statusNoColor.Stdout, StringComparison.Ordinal);
        Assert.Contains("✓", statusNoColor.Stdout, StringComparison.Ordinal);
        Assert.Contains("━", statusNoColor.Stdout, StringComparison.Ordinal);

        var statusAscii = await _cli.RunAsync(["status"], outColor: false, outInteractive: true, unicode: false);
        Assert.Equal(0, statusAscii.ExitCode);
        Assert.Contains("[ok]", statusAscii.Stdout, StringComparison.Ordinal);
        Assert.Contains("#", statusAscii.Stdout, StringComparison.Ordinal);
        Assert.Contains("\\-", statusAscii.Stdout, StringComparison.Ordinal);

        var statusPlain = await _cli.RunAsync(["status"], outColor: false);
        Assert.Equal(0, statusPlain.ExitCode);
        Assert.DoesNotContain("\x1b[", statusPlain.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("✓", statusPlain.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("━", statusPlain.Stdout, StringComparison.Ordinal);

        // page list / page list --all / ws list / raw list: folded workstream summary + full standalone/all summaries on narrow TTY (never truncated to …)
        CliHarness.Commit(_cli.Context, "pages/app-notes.md", """
            ---
            title: 应用发布笔记
            summary: 关联到主线的发布要点
            updated: 2026-10-16
            ---

            Release checklist.
            """);
        CliHarness.Commit(_cli.Context, "workstreams/my-app.md", """
            ---
            status: active
            summary: 应用主线迭代与发布
            ---

            ## State
            Running smoothly. See [[app-notes]].
            """);

        var pageTty = await _cli.RunAsync(["page", "list"], outColor: true, width: 80);
        Assert.Equal(0, pageTty.ExitCode);
        Assert.Contains("\x1b[", pageTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("By workstream (1 page", pageTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("my-app", pageTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("应用主线迭代与发布", pageTty.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("app-notes", pageTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("Standalone (1)", pageTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("cache-guide", pageTty.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("pages/cache-guide.md", pageTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("缓存配置指南", pageTty.Stdout, StringComparison.Ordinal);
        Assert.Contains(longSummary, pageTty.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("…", pageTty.Stdout, StringComparison.Ordinal);

        var pageAllTty = await _cli.RunAsync(["page", "list", "--all"], outColor: true, width: 80);
        Assert.Equal(0, pageAllTty.ExitCode);
        Assert.Contains("All pages (2)", pageAllTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("[my-app]", pageAllTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("app-notes", pageAllTty.Stdout, StringComparison.Ordinal);
        Assert.Contains(longSummary, pageAllTty.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("…", pageAllTty.Stdout, StringComparison.Ordinal);

        var wsTty = await _cli.RunAsync(["ws", "list"], outColor: true);
        Assert.Equal(0, wsTty.ExitCode);
        Assert.Contains("NAME", wsTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("STATUS", wsTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("SUMMARY", wsTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("✓", wsTty.Stdout, StringComparison.Ordinal);

        var rawListTty = await _cli.RunAsync(["raw", "list"], outColor: true);
        Assert.Equal(0, rawListTty.ExitCode);
        Assert.Contains("ID", rawListTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("TIME", rawListTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("SOURCE", rawListTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("SESSION", rawListTty.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("╰─", rawListTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("(workstation/claude)", rawListTty.Stdout, StringComparison.Ordinal);

        // raw find + raw show: styled on TTY, plain on non-TTY
        var rawFindTty = await _cli.RunAsync(["raw", "find", "timeout"], outColor: true);
        Assert.Equal(0, rawFindTty.ExitCode);
        Assert.Contains("\x1b[", rawFindTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("raw:", rawFindTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("workstation/claude", rawFindTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("Match:", rawFindTty.Stdout, StringComparison.Ordinal);

        var rawShowTty = await _cli.RunAsync(["raw", "show", "raw:workstation/claude/2026-10/s1"], outColor: true);
        Assert.Equal(0, rawShowTty.ExitCode);
        Assert.Contains("\x1b[32muser:\x1b[0m", rawShowTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("\x1b[36massistant:\x1b[0m", rawShowTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("\x1b[2m[L3: 1 tool (rg timeout src/) — pass --tools to expand]\x1b[0m", rawShowTty.Stdout, StringComparison.Ordinal);

        // probe & check & error prefix on TTY
        var probeTty = await _cli.RunAsync(["probe"], outColor: true);
        Assert.Equal(0, probeTty.ExitCode);
        Assert.Contains("ROLE", probeTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("MODEL", probeTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("STATUS", probeTty.Stdout, StringComparison.Ordinal);
        Assert.Contains("✓", probeTty.Stdout, StringComparison.Ordinal);

        var checkTty = await _cli.RunAsync(["check"], outColor: true);
        Assert.Equal(0, checkTty.ExitCode);
        Assert.Contains("✓", checkTty.Stdout, StringComparison.Ordinal);

        var syncTty = await _cli.RunAsync(["sync"], outColor: true);
        Assert.Equal(0, syncTty.ExitCode);
        Assert.Contains("✓", syncTty.Stdout, StringComparison.Ordinal);

        var errTty = await _cli.RunAsync(["sync", "--repo", "bogus"], errorColor: true);
        Assert.Equal(2, errTty.ExitCode);
        Assert.Contains("✗", errTty.Stderr, StringComparison.Ordinal);
        Assert.Contains("Error:", errTty.Stderr, StringComparison.Ordinal);

        // --json on TTY stays pure JSON with empty stderr
        var jsonTty = await _cli.RunAsync(["page", "list", "--json"], outColor: true, errorColor: true);
        Assert.Equal(0, jsonTty.ExitCode);
        Assert.Empty(jsonTty.Stderr);
        Assert.DoesNotContain("\x1b[", jsonTty.Stdout, StringComparison.Ordinal);
        using var parsed = JsonDocument.Parse(jsonTty.Stdout);
        Assert.Equal(JsonValueKind.Array, parsed.RootElement.GetProperty("pages").ValueKind);

        // check with both config and context problems keeps them under separate headings on TTY
        File.AppendAllText(Path.Combine(_cli.Home.TacitHome, "config.yaml"), "unknownKey: true\n");
        File.WriteAllText(Path.Combine(_cli.Context, "pages", "broken.md"), "---\ntitle: Broken\n---\n\nSee [[missing-page]].\n");
        var checkFailTty = await _cli.RunAsync(["check"], outColor: true);
        Assert.Equal(1, checkFailTty.ExitCode);
        var plainCheck = StripAnsi(checkFailTty.Stdout);
        var configIdx = plainCheck.IndexOf("config.yaml:", StringComparison.Ordinal);
        var contextHeadingIdx = plainCheck.IndexOf($"{Path.GetFullPath(_cli.Context)}:", StringComparison.Ordinal);
        var missingLinkIdx = plainCheck.IndexOf("missing-page", StringComparison.Ordinal);
        Assert.True(configIdx >= 0 && contextHeadingIdx > configIdx && missingLinkIdx > contextHeadingIdx, plainCheck);
    }

    private static string StripAnsi(string text) => AnsiPattern().Replace(text, "");

    [GeneratedRegex(@"\x1b\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiPattern();
}
