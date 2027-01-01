using System.ComponentModel;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.ViewModels;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The item view models behind the v1.8.0 UI (icon tiles and macros, local packs, publish profiles,
/// sync badge, dry-run calls, co-edit peers, style swatches and targets, diagram pickers). Only the
/// pure formatting is tested: nothing here creates a WinRT brush or image source.
/// </summary>
public class V180ItemsTests
{
    private static IconDefinition Icon(string pack, string name, string title = "") =>
        new(pack, name, title, Array.Empty<string>(), IconCategory.Compute, "0 0 24 24", "<path d=\"M0 0h24v24H0z\"/>", "server");

    private static IconMacro Macro(string pack, string name, params string[] placeholders) =>
        new(pack, name, "", "Three tier app", "flowchart", "flowchart LR", placeholders);

    // ---------- Icons ----------

    [Fact]
    public void IconTile_UsesTitle_PackLabel_AndFallbackUntilAThumbnailArrives()
    {
        var item = new IconTileItem(Icon("aws", "lambda", "Lambda"));

        Assert.Equal("aws:lambda", item.Id);
        Assert.Equal("Lambda", item.Title);
        Assert.Equal("AWS", item.PackLabel);
        Assert.Equal("aws:lambda", item.ToolTip);
        Assert.Equal("Lambda (AWS)", item.AccessibleName);
        Assert.Null(item.Thumbnail);
        Assert.Equal(Visibility.Visible, item.FallbackVisibility);
        Assert.False(string.IsNullOrEmpty(item.FallbackGlyph));
    }

    [Fact]
    public void IconTile_BlankTitle_FallsBackToTheName()
    {
        Assert.Equal("pod", new IconTileItem(Icon("k8s", "pod", "  ")).Title);
    }

    [Theory]
    [InlineData("aws", "AWS")]
    [InlineData("gcp", "GCP")]
    [InlineData("azure", "Azure")]
    [InlineData("k8s", "Kubernetes")]
    [InlineData("system", "System")]
    [InlineData("local-acme", "local-acme")]
    [InlineData("", "Custom")]
    [InlineData(null, "Custom")]
    public void PackDisplayName_KnowsTheBuiltInPacks(string? packId, string expected)
    {
        Assert.Equal(expected, IconTileItem.PackDisplayName(packId));
    }

    [Fact]
    public void IconMacro_ListsItsFields()
    {
        var item = new IconMacroItem(Macro("aws", "three-tier", "web", "db"));
        Assert.Equal("aws:three-tier", item.Id);
        Assert.Equal("three-tier", item.Title);
        Assert.Equal("Three tier app", item.Description);
        Assert.Equal("Fields: web, db", item.PlaceholderText);
        Assert.Equal("Macro three-tier (AWS)", item.AccessibleName);
        Assert.Equal(string.Empty, new IconMacroItem(Macro("aws", "plain")).PlaceholderText);
    }

    [Fact]
    public void LocalPack_ShowsCounts_AndWarningsOnlyWhenThereAreSome()
    {
        var pack = new IconPack("local-acme", "Acme", IconPackKind.LocalFolder,
            new[] { Icon("local-acme", "a"), Icon("local-acme", "b") }, new[] { Macro("local-acme", "m") }, "/packs/acme");

        var clean = new LocalIconPackItem(pack, 0);
        Assert.Equal("local-acme", clean.PackId);
        Assert.Equal("Acme", clean.DisplayName);
        Assert.Equal("2 icons · 1 macro", clean.CountText);
        Assert.Equal("/packs/acme", clean.SourceFolder);
        Assert.Equal(string.Empty, clean.WarningText);
        Assert.Equal(Visibility.Collapsed, clean.WarningVisibility);
        Assert.Equal("Acme, 2 icons · 1 macro", clean.AccessibleName);

        Assert.Equal("1 file skipped or cleaned", new LocalIconPackItem(pack, 1).WarningText);
        var warned = new LocalIconPackItem(pack with { SourceFolder = null }, 3);
        Assert.Equal("3 files skipped or cleaned", warned.WarningText);
        Assert.Equal(Visibility.Visible, warned.WarningVisibility);
        Assert.Equal(string.Empty, warned.SourceFolder);
        Assert.Equal(0, new LocalIconPackItem(pack, -4).WarningCount);
    }

    // ---------- Publish ----------

    [Fact]
    public void PublishProfile_Confluence_SummarisesHostAndPage_AndNeverHoldsAToken()
    {
        var profile = new PublishTargetProfile("p1", "Eng Wiki", PublishProviderKind.ConfluenceCloud)
        {
            BaseUrl = "https://acme.atlassian.net/wiki",
            PageId = "12345"
        };
        var item = new PublishProfileItem(profile, hasToken: true);

        Assert.Equal("Confluence Cloud · Eng Wiki", item.DisplayText);
        Assert.Equal("acme.atlassian.net · page 12345", item.Summary);
        Assert.Equal("Token saved", item.TokenStatusText);
        Assert.Equal("Confluence Cloud · Eng Wiki, Token saved", item.AccessibleName);
        Assert.DoesNotContain(typeof(PublishProfileItem).GetProperties(), p => p.Name.Contains("Secret") || p.Name == "Token");
    }

    [Fact]
    public void PublishProfile_GitHubAndNotion_Summaries()
    {
        var github = new PublishTargetProfile("g", "API", PublishProviderKind.GitHubPullRequest) { Repository = "acme/api", PullRequestNumber = 42 };
        Assert.Equal("acme/api · PR #42", new PublishProfileItem(github, false).Summary);
        Assert.Equal("No token", new PublishProfileItem(github, false).TokenStatusText);
        Assert.Equal("(no repository)", new PublishProfileItem(github with { Repository = null, PullRequestNumber = null }, false).Summary);

        var notion = new PublishTargetProfile("n", "Docs", PublishProviderKind.Notion) { PageId = "1a2b3c4d5e6f" };
        Assert.Equal("Notion page 1a2b3c4d…", new PublishProfileItem(notion, false).Summary);
        Assert.Equal("Notion (no page)", new PublishProfileItem(notion with { PageId = null }, false).Summary);

        var server = new PublishTargetProfile("s", "DC", PublishProviderKind.ConfluenceServer) { BaseUrl = "not a url" };
        Assert.Equal("(no base URL)", new PublishProfileItem(server, false).Summary);
    }

    [Theory]
    [InlineData(PublishSyncState.UpToDate, "Synced")]
    [InlineData(PublishSyncState.OutOfSync, "Out of sync")]
    [InlineData(PublishSyncState.Failed, "Publish failed")]
    [InlineData(PublishSyncState.NeverPublished, "Not published")]
    public void PublishStatus_ShortLabels(PublishSyncState state, string expected)
    {
        Assert.Equal(expected, new PublishStatusItem(state).ShortLabel);
    }

    [Fact]
    public void PublishStatus_DetailGoesIntoTheTooltipAndAccessibleName()
    {
        var plain = new PublishStatusItem(PublishSyncState.UpToDate);
        Assert.Equal("Up to date", plain.ToolTip);
        Assert.Equal("Sync status: Up to date", plain.AccessibleName);
        Assert.Equal(string.Empty, plain.Detail);

        var failed = new PublishStatusItem(PublishSyncState.Failed, "401 Unauthorized");
        Assert.Equal("Publish failed: 401 Unauthorized", failed.ToolTip);
        Assert.Equal("Sync status: Publish failed: 401 Unauthorized", failed.AccessibleName);
    }

    [Fact]
    public void PublishCall_FormatsHeadersAndSize()
    {
        var call = new PublishPlannedCall("PUT", "https://acme.atlassian.net/wiki/rest/api/content/1",
            new[] { new KeyValuePair<string, string>("Authorization", "Basic ***"), new KeyValuePair<string, string>("X-Atlassian-Token", "no-check") },
            "{…}", 2048, "Update the page");
        var item = new PublishCallItem(2, call);

        Assert.Equal("2.", item.NumberText);
        Assert.Equal("Authorization: Basic ***\nX-Atlassian-Token: no-check", item.HeadersText);
        Assert.Equal("2 KB", item.SizeText);
        Assert.Equal("Step 2: PUT https://acme.atlassian.net/wiki/rest/api/content/1. Update the page", item.AccessibleName);
        Assert.Equal(string.Empty, new PublishCallItem(1, call with { BodyBytes = null }).SizeText);
        Assert.Equal("512 B", PublishCallItem.FormatBytes(512));
        Assert.Equal("1.5 KB", PublishCallItem.FormatBytes(1536));
    }

    // ---------- Co-edit ----------

    [Fact]
    public void CoEditPeer_SelfAndHostActions()
    {
        var self = new CoEditPeerItem(new CoEditPeer("p1", "Dana Lee", CoEditRole.Host, 1), isSelf: true, viewerIsHost: true);
        Assert.Equal("DL", self.Initials);
        Assert.Equal(1, self.ColorSlot);
        Assert.Equal("Host (you)", self.RoleText);
        Assert.Equal(Visibility.Visible, self.SelfRingVisibility);
        Assert.Equal(Visibility.Collapsed, self.OtherRingVisibility);
        Assert.Equal(Visibility.Collapsed, self.HostActionsVisibility);
        Assert.Equal("Dana Lee, Host (you)", self.AccessibleName);

        var guest = new CoEditPeerItem(new CoEditPeer("p2", "sam", CoEditRole.Editor, 10), isSelf: false, viewerIsHost: true);
        Assert.Equal(2, guest.ColorSlot);
        Assert.Equal(Visibility.Visible, guest.HostActionsVisibility);
        Assert.Equal("Make viewer", guest.RoleToggleText);

        var asGuest = new CoEditPeerItem(new CoEditPeer("p2", "sam", CoEditRole.Editor, 2), isSelf: false, viewerIsHost: false);
        Assert.Equal(Visibility.Collapsed, asGuest.HostActionsVisibility);
    }

    [Fact]
    public void CoEditPeer_RoleAndCursorChanges_RaisePropertyChanged()
    {
        var item = new CoEditPeerItem(new CoEditPeer("p2", "Sam", CoEditRole.Editor, 3), isSelf: false, viewerIsHost: true);
        var raised = new List<string?>();
        ((INotifyPropertyChanged)item).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        item.Role = CoEditRole.ReadOnlyViewer;
        Assert.Equal("Viewer", item.RoleText);
        Assert.Equal("Make editor", item.RoleToggleText);
        Assert.Contains(nameof(CoEditPeerItem.Role), raised);
        Assert.Contains(nameof(CoEditPeerItem.RoleText), raised);
        Assert.Contains(nameof(CoEditPeerItem.AccessibleName), raised);

        raised.Clear();
        item.Role = CoEditRole.ReadOnlyViewer;
        Assert.Empty(raised);

        item.UpdateCursor(12, 4);
        Assert.Equal(12, item.Line);
        Assert.Equal(4, item.Column);
        Assert.Equal("Ln 12, Col 4", item.CursorText);
        Assert.Equal("Sam, Viewer, Ln 12, Col 4", item.AccessibleName);
        Assert.Contains(nameof(CoEditPeerItem.CursorText), raised);
    }

    [Fact]
    public void CoEditBindOption_ShowsItsLabel()
    {
        var option = new CoEditBindOption("This computer only", "loopback");
        Assert.Equal("This computer only", option.ToString());
        Assert.Equal("loopback", option.Value);
    }

    // ---------- Style ----------

    [Theory]
    [InlineData("#FFAA00", 255, 0xFF, 0xAA, 0x00)]
    [InlineData("#fa0", 255, 0xFF, 0xAA, 0x00)]
    [InlineData("#11223380", 0x80, 0x11, 0x22, 0x33)]
    public void Swatch_ParsesHexWithoutTouchingTheBrush(string hex, byte a, byte r, byte g, byte b)
    {
        var item = new StyleSwatchItem(hex);
        Assert.Equal(hex.ToLowerInvariant(), item.Hex);
        Assert.Equal(a, item.Color.A);
        Assert.Equal(r, item.Color.R);
        Assert.Equal(g, item.Color.G);
        Assert.Equal(b, item.Color.B);
        Assert.Equal("Colour " + hex.ToLowerInvariant(), item.AccessibleName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("red")]
    [InlineData("#12")]
    [InlineData("#12345")]
    [InlineData("#ggg")]
    [InlineData("123456")]
    public void Swatch_RejectsAnythingButHex(string hex)
    {
        Assert.False(StyleSwatchItem.TryParseHex(hex, out _));
        Assert.Throws<ArgumentException>(() => new StyleSwatchItem(hex));
    }

    [Fact]
    public void StyleTarget_DisplayTextPerKind()
    {
        Assert.Equal("Node  Pay \"Payments\"", new StyleTargetItem(new StyleTarget(StyleTargetKind.Node, "Pay"), "Payments").DisplayText);
        Assert.Equal("Node  Pay", new StyleTargetItem(new StyleTarget(StyleTargetKind.Node, "Pay"), "Pay").DisplayText);
        Assert.Equal("Subgraph  Core", new StyleTargetItem(new StyleTarget(StyleTargetKind.Subgraph, "Core")).DisplayText);
        Assert.Equal("Class  hot", new StyleTargetItem(new StyleTarget(StyleTargetKind.ClassDef, "hot")).DisplayText);
        var edge = new StyleTargetItem(new StyleTarget(StyleTargetKind.Edge, "A-->B", 2), null, "A", "B");
        Assert.Equal("Edge #2  A → B", edge.DisplayText);
        Assert.Equal("Edge #2 A → B", edge.AccessibleName);
        Assert.Equal(edge.DisplayText, edge.ToString());
    }

    [Fact]
    public void DiagramChoice_IsOneBased_AndNamesUntitledDiagrams()
    {
        Assert.Equal("#1 System Overview", new DiagramChoiceItem(0, " System Overview ").DisplayText);
        Assert.Equal("#3 Untitled diagram", new DiagramChoiceItem(2, null).DisplayText);
        Assert.Equal(2, new DiagramChoiceItem(2, "x").Index);
    }

    [Fact]
    public void ToolDrawerTabs_AreStyleIconsPublish()
    {
        Assert.Equal(new[] { "Style", "Icons", "Publish" }, Enum.GetNames<ToolDrawerTab>());
    }
}
