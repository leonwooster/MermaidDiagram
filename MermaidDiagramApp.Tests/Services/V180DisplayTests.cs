using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Pure formatting of <see cref="V180Display"/> (x:Bind function bindings of the v1.8.0 UI).</summary>
public class V180DisplayTests
{
    [Theory]
    [InlineData(PublishSyncState.UpToDate, "Up to date")]
    [InlineData(PublishSyncState.OutOfSync, "Out of sync (edited)")]
    [InlineData(PublishSyncState.Failed, "Publish failed")]
    [InlineData(PublishSyncState.NeverPublished, "Never published")]
    public void PublishStateLabel_NamesEveryState(PublishSyncState state, string expected)
    {
        Assert.Equal(expected, V180Display.PublishStateLabel(state));
    }

    [Fact]
    public void PublishStateGlyph_IsDistinctPerState_SoColourIsNeverTheOnlySignal()
    {
        var glyphs = Enum.GetValues<PublishSyncState>().Select(V180Display.PublishStateGlyph).ToList();
        Assert.All(glyphs, g => Assert.False(string.IsNullOrEmpty(g)));
        Assert.Equal(glyphs.Count, glyphs.Distinct().Count());
    }

    [Theory]
    [InlineData(PublishProviderKind.ConfluenceCloud, "Confluence Cloud")]
    [InlineData(PublishProviderKind.ConfluenceServer, "Confluence Server/DC")]
    [InlineData(PublishProviderKind.GitHubPullRequest, "GitHub PR")]
    [InlineData(PublishProviderKind.Notion, "Notion")]
    [InlineData(PublishProviderKind.JiraCloud, "Jira Cloud")]
    public void ProviderLabel_NamesEveryProvider(PublishProviderKind kind, string expected)
    {
        Assert.Equal(expected, V180Display.ProviderLabel(kind));
    }

    [Theory]
    [InlineData(CoEditRole.Host, "Host")]
    [InlineData(CoEditRole.Editor, "Editor")]
    [InlineData(CoEditRole.ReadOnlyViewer, "Viewer")]
    public void RoleLabel_NamesEveryRole(CoEditRole role, string expected)
    {
        Assert.Equal(expected, V180Display.RoleLabel(role));
    }

    [Theory]
    [InlineData(12, 4, "Ln 12, Col 4")]
    [InlineData(1, 1, "Ln 1, Col 1")]
    [InlineData(0, 4, "")]
    [InlineData(3, 0, "")]
    [InlineData(-1, -1, "")]
    public void PeerCursorText_IsEmptyUntilTheCursorIsKnown(int line, int column, string expected)
    {
        Assert.Equal(expected, V180Display.PeerCursorText(line, column));
    }

    [Theory]
    [InlineData("Dana Lee", "DL")]
    [InlineData("dana", "D")]
    [InlineData("ana-maria lopez", "AM")]
    [InlineData("  sam  ", "S")]
    [InlineData("", "?")]
    [InlineData("   ", "?")]
    [InlineData(null, "?")]
    public void PeerInitials_TakesUpToTwoLetters(string? name, string expected)
    {
        Assert.Equal(expected, V180Display.PeerInitials(name));
    }

    [Theory]
    [InlineData(0, 0, "No icons")]
    [InlineData(1, 0, "1 icon")]
    [InlineData(42, 0, "42 icons")]
    [InlineData(42, 1, "42 icons · 1 macro")]
    [InlineData(2, 3, "2 icons · 3 macros")]
    [InlineData(-5, -1, "No icons")]
    public void IconCountText_UsesSingularsAndPlurals(int icons, int macros, string expected)
    {
        Assert.Equal(expected, V180Display.IconCountText(icons, macros));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(-2, "")]
    [InlineData(1, "depth 1")]
    [InlineData(3, "depth 3")]
    public void DepthText_IsEmptyBelowOne(int depth, string expected)
    {
        Assert.Equal(expected, V180Display.DepthText(depth));
    }

    [Fact]
    public void VisibleIf_And_CollapsedIfEmpty()
    {
        Assert.Equal(Visibility.Visible, V180Display.VisibleIf(true));
        Assert.Equal(Visibility.Collapsed, V180Display.VisibleIf(false));
        Assert.Equal(Visibility.Collapsed, V180Display.CollapsedIfEmpty(null));
        Assert.Equal(Visibility.Collapsed, V180Display.CollapsedIfEmpty("  "));
        Assert.Equal(Visibility.Visible, V180Display.CollapsedIfEmpty("x"));
    }

    [Fact]
    public void LayoutPresetCaption_MentionsElkWhenNeeded()
    {
        var plain = new LayoutPreset("compact", "Compact", "Tight spacing.", null, "dagre", 20, 30, null, null, false);
        var elk = new LayoutPreset("elk-hierarchical", "ELK Hierarchical", "Layered.", "TB", "elk", 50, 60, null, null, true);
        var missing = elk with { IsAvailable = false };

        Assert.Equal(string.Empty, V180Display.LayoutPresetCaption(null));
        Assert.Equal("Tight spacing.", V180Display.LayoutPresetCaption(plain));
        Assert.Equal("Layered. Previewed with the built-in layout (ELK isn't bundled).", V180Display.LayoutPresetCaption(elk));
        Assert.Equal("ELK Hierarchical (not available: ELK isn't bundled)", V180Display.LayoutPresetCaption(missing));
    }

    [Fact]
    public void LayoutPresetCaption_CoversEveryShippedPreset()
    {
        foreach (var preset in MermaidLayoutPresetService.GetPresets())
        {
            Assert.False(string.IsNullOrWhiteSpace(V180Display.LayoutPresetCaption(preset)), preset.Id);
        }
    }

    [Theory]
    [InlineData("K7MQ2P", "K7M-Q2P")]
    [InlineData("k7mq2p", "K7M-Q2P")]
    [InlineData("K7M-Q2P", "K7M-Q2P")]
    [InlineData(" k7m q2p ", "K7M-Q2P")]
    [InlineData("abc", "ABC")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void RoomCodeDisplay_InsertsTheDash(string? code, string expected)
    {
        Assert.Equal(expected, V180Display.RoomCodeDisplay(code));
    }

    [Theory]
    [InlineData(true, false, "true")]
    [InlineData(false, false, "false, true")]
    [InlineData(true, true, "false")]
    [InlineData(false, true, "false")]
    public void DrillBadgesPageArguments_HiddenBadgesKeepTheBar_PresentationHidesBoth(bool showBadges, bool presenting, string expected)
    {
        Assert.Equal(expected, V180Display.DrillBadgesPageArguments(showBadges, presenting));
    }
}
