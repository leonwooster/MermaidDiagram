using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.ViewModels;
using Microsoft.UI.Xaml;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>V160Display x:Bind function-binding helpers and the GitCommitItem view model.</summary>
public class V160DisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(DiagramChangeKind.Added, "+", "Added")]
    [InlineData(DiagramChangeKind.Removed, "−", "Removed")]
    [InlineData(DiagramChangeKind.Modified, "~", "Modified")]
    [InlineData(DiagramChangeKind.Unchanged, "", "Unchanged")]
    public void StatusGlyphAndText(DiagramChangeKind kind, string glyph, string text)
    {
        Assert.Equal(glyph, V160Display.StatusGlyph(kind));
        Assert.Equal(text, V160Display.StatusText(kind));
    }

    [Theory]
    [InlineData(1, "node", "1 node")]
    [InlineData(3, "node", "3 nodes")]
    [InlineData(0, "edge", "0 edges")]
    [InlineData(-2, "file", "0 files")]
    [InlineData(2, "match", "2 matches")]
    [InlineData(2, "entity", "2 entities")]
    [InlineData(2, "day", "2 days")]
    [InlineData(2, "", "2 items")]
    public void CountBadge_Pluralizes(int count, string noun, string expected) =>
        Assert.Equal(expected, V160Display.CountBadge(count, noun));

    [Fact]
    public void VisibleIf_MapsBool()
    {
        Assert.Equal(Visibility.Visible, V160Display.VisibleIf(true));
        Assert.Equal(Visibility.Collapsed, V160Display.VisibleIf(false));
    }

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(-3600, "just now")] // future (clock skew)
    [InlineData(59, "just now")]
    [InlineData(60, "1 minute ago")]
    [InlineData(5 * 60, "5 minutes ago")]
    [InlineData(3600, "1 hour ago")]
    [InlineData(23 * 3600, "23 hours ago")]
    [InlineData(26 * 3600, "yesterday")]
    [InlineData(3 * 86400, "3 days ago")]
    [InlineData(7 * 86400, "1 week ago")]
    [InlineData(20 * 86400, "2 weeks ago")]
    [InlineData(45 * 86400, "1 month ago")]
    [InlineData(200 * 86400, "6 months ago")]
    [InlineData(400 * 86400, "1 year ago")]
    [InlineData(800 * 86400, "2 years ago")]
    public void RelativeDate_Buckets(int secondsAgo, string expected) =>
        Assert.Equal(expected, V160Display.RelativeDate(Now.AddSeconds(-secondsAgo), Now));

    [Fact]
    public void BadgeTexts_FollowTheSpecWording()
    {
        var summary = new DiagramDiffSummary(AddedNodes: 3, RemovedNodes: 2, ModifiedNodes: 1, AddedEdges: 1, RemovedEdges: 0, ModifiedEdges: 2,
            UnchangedNodes: 4, UnchangedEdges: 4);

        Assert.Equal("+3 nodes, +1 edge", V160Display.AddedBadgeText(summary));
        Assert.Equal("−2 nodes", V160Display.RemovedBadgeText(summary));
        Assert.Equal("~1 node, ~2 edges", V160Display.ModifiedBadgeText(summary));
        Assert.Equal("+3 nodes, +1 edge", V160Display.AddedOrNoChangesText(summary));
        Assert.Equal(Visibility.Visible, V160Display.RemovedBadgeVisibility(summary));
    }

    [Fact]
    public void BadgeTexts_EmptyCountsCollapse()
    {
        var summary = new DiagramDiffSummary(0, 0, 0, 2, 0, 0, 1, 1);

        Assert.Equal("+2 edges", V160Display.AddedBadgeText(summary));
        Assert.Equal(string.Empty, V160Display.RemovedBadgeText(summary));
        Assert.Equal(string.Empty, V160Display.ModifiedBadgeText(summary));
        Assert.Equal(Visibility.Visible, V160Display.AddedBadgeVisibility(summary));
        Assert.Equal(Visibility.Collapsed, V160Display.RemovedBadgeVisibility(summary));
        Assert.Equal(Visibility.Collapsed, V160Display.ModifiedBadgeVisibility(summary));
    }

    [Fact]
    public void NoChanges_ShowsNeutralTextInTheAddedBadge()
    {
        var summary = new DiagramDiffSummary(0, 0, 0, 0, 0, 0, 5, 4);

        Assert.Equal("No diagram changes", V160Display.AddedOrNoChangesText(summary));
        Assert.Equal("No diagram changes", V160Display.AddedOrNoChangesText(null));
        Assert.Equal(Visibility.Visible, V160Display.AddedBadgeVisibility(summary));
        Assert.Equal(Visibility.Collapsed, V160Display.RemovedBadgeVisibility(summary));
        Assert.Equal(string.Empty, V160Display.AddedBadgeText(null));
    }

    [Fact]
    public void GitCommitItem_FormatsMetaAndPickerText()
    {
        var commit = new GitCommitInfo("a1b2c3d4e5f60718293a4b5c6d7e8f9012345678", "a1b2c3d", "Ada Lovelace",
            Now.AddDays(-3), "Add login flow", "docs/flow.md");

        var item = GitCommitItem.FromCommit(commit, Now);

        Assert.Equal("a1b2c3d4e5f60718293a4b5c6d7e8f9012345678", item.Hash);
        Assert.Equal("a1b2c3d", item.ShortHash);
        Assert.Equal("Add login flow", item.Subject);
        Assert.Equal("a1b2c3d · Ada Lovelace · 3 days ago", item.MetaLine);
        Assert.Equal("a1b2c3d · Add login flow (2026-12-28)", item.PickerText);
        Assert.Equal("a1b2c3d (2026-12-28)", item.ShortLabel);
        Assert.Equal("docs/flow.md", item.PathAtCommit);
    }

    [Fact]
    public void GitCommitItem_EmptySubjectGetsPlaceholder()
    {
        var commit = new GitCommitInfo(new string('a', 40), "aaaaaaa", "A", Now, "  ", "a.md");
        Assert.Equal("(no message)", GitCommitItem.FromCommit(commit, Now).Subject);
        Assert.Throws<ArgumentNullException>(() => GitCommitItem.FromCommit(null!, Now));
    }
}
