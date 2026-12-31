using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.ViewModels;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Display values the v1.6 UI shows without converters: the Diagram History badges and timeline rows
/// and the status bar auto-export badge.
/// </summary>
public class V160ItemsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(BatchExportFormat.Png, "Auto-export: PNG")]
    [InlineData(BatchExportFormat.Svg, "Auto-export: SVG")]
    [InlineData(BatchExportFormat.Html, "Auto-export: HTML")]
    [InlineData(BatchExportFormat.Pdf, "Auto-export: PDF")]
    [InlineData(BatchExportFormat.Deck, "Auto-export: Slide Deck")]
    [InlineData(BatchExportFormat.Pptx, "Auto-export: PowerPoint")]
    [InlineData(BatchExportFormat.Pack, "Auto-export: Markdown Pack")]
    public void AutoExportBadgeText_NamesTheFormat(BatchExportFormat format, string expected)
    {
        Assert.Equal(expected, V160Display.AutoExportBadgeText(format, failed: false));
    }

    [Fact]
    public void AutoExportBadgeText_AfterAFailure_SaysSo()
    {
        Assert.Equal("Auto-export failed", V160Display.AutoExportBadgeText(BatchExportFormat.Pptx, failed: true));
    }

    [Fact]
    public void AutoExportFormatName_CoversEveryFormat()
    {
        foreach (var format in Enum.GetValues<BatchExportFormat>())
        {
            Assert.False(string.IsNullOrWhiteSpace(V160Display.AutoExportFormatName(format)));
        }
    }

    [Fact]
    public void TimelineItem_MetaLine_IsShortHashAuthorAndRelativeDate()
    {
        var commit = new GitCommitInfo(new string('a', 40), "aaaaaaa", "Ada Lovelace", Now.AddDays(-3), "Add billing flow", "docs/flow.md");
        var item = GitCommitItem.FromCommit(commit, Now);

        Assert.Equal("aaaaaaa · Ada Lovelace · 3 days ago", item.MetaLine);
        Assert.Equal("Add billing flow", item.Subject);
        Assert.Equal("aaaaaaa · Add billing flow (2026-12-28)", item.PickerText);
        Assert.Equal("aaaaaaa (2026-12-28)", item.ShortLabel);
        Assert.Equal("docs/flow.md", item.PathAtCommit);
    }

    [Fact]
    public void DiagramHistoryBadges_ForATypicalChange()
    {
        var summary = new DiagramDiffSummary(AddedNodes: 3, RemovedNodes: 2, ModifiedNodes: 1, AddedEdges: 1, RemovedEdges: 0, ModifiedEdges: 2,
            UnchangedNodes: 4, UnchangedEdges: 5);

        Assert.Equal("+3 nodes, +1 edge", V160Display.AddedOrNoChangesText(summary));
        Assert.Equal("−2 nodes", V160Display.RemovedBadgeText(summary));
        Assert.Equal("~1 node, ~2 edges", V160Display.ModifiedBadgeText(summary));
    }

    [Fact]
    public void DiagramHistoryBadges_WithNoChanges_ShowTheNeutralText()
    {
        var summary = new DiagramDiffSummary(0, 0, 0, 0, 0, 0, 3, 2);

        Assert.Equal("No diagram changes", V160Display.AddedOrNoChangesText(summary));
        Assert.Equal(string.Empty, V160Display.RemovedBadgeText(summary));
        Assert.Equal(string.Empty, V160Display.ModifiedBadgeText(summary));
    }
}
