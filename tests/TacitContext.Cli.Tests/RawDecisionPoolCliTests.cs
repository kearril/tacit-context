using System.Text.RegularExpressions;
using TacitContext.Core.Search;
using TacitContext.Host.Api;

namespace TacitContext.Cli.Tests;

public sealed class RawDecisionPoolCliTests
{
    private static string StripAnsi(string text) => Regex.Replace(text, @"\x1b\[[0-9;]*m", "");

    [Fact]
    public void FormatRawSearch_renders_secondary_range_in_both_interactive_and_plain_modes()
    {
        var itemRange = new RawSearchHit(
            Source: "workstation/claude/2026-12/s1",
            LineFrom: 10,
            LineTo: 20,
            Date: "2026-12-10",
            Project: "my-app",
            Title: "Deep conclusion",
            Match: "Updated decision summary.",
            Probability: 0.70,
            SessionHits: null,
            ShortId: "a1b2c3d4",
            MatchedTool: null,
            SecondaryRange: new RawLineRange(118, 132));
        var itemSingle = new RawSearchHit(
            Source: "workstation/claude/2026-12/s2",
            LineFrom: 5,
            LineTo: 12,
            Date: "2026-12-11",
            Project: "my-app",
            Title: "Single-line note",
            Match: "Another match.",
            Probability: 0.45,
            SessionHits: null,
            ShortId: "e5f6a7b8",
            MatchedTool: null,
            SecondaryRange: new RawLineRange(42, 42));

        var coreAnswer = new RawSearchAnswer(
            [
                new RawSearchItem(itemRange.Source, itemRange.LineFrom, itemRange.LineTo, itemRange.Date, itemRange.Project, itemRange.Title, itemRange.Match, itemRange.Probability, "", "workstation", "claude", null, itemRange.ShortId, null, itemRange.SecondaryRange),
                new RawSearchItem(itemSingle.Source, itemSingle.LineFrom, itemSingle.LineTo, itemSingle.Date, itemSingle.Project, itemSingle.Title, itemSingle.Match, itemSingle.Probability, "", "workstation", "claude", null, itemSingle.ShortId, null, itemSingle.SecondaryRange),
            ],
            TotalMatches: 2,
            Notes: []);

        var reply = new RawSearchReply([itemRange, itemSingle], 2, [], coreAnswer.Render());

        var plain = ContextCommands.FormatRawSearch(reply, new TerminalStyle(color: false, interactive: false, unicode: false));
        Assert.Contains("70%", plain, StringComparison.Ordinal);
        Assert.Contains("   Also: #L118-132\n", plain, StringComparison.Ordinal);
        Assert.Contains("   Also: #L42\n", plain, StringComparison.Ordinal);

        var styled = StripAnsi(ContextCommands.FormatRawSearch(reply, new TerminalStyle(color: true, interactive: true, unicode: true)));
        Assert.Contains("70%", styled, StringComparison.Ordinal);
        Assert.Contains("   Also: #L118-132\n", styled, StringComparison.Ordinal);
        Assert.Contains("   Also: #L42\n", styled, StringComparison.Ordinal);
    }
}
