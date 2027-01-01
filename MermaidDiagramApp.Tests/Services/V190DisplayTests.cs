using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.ViewModels;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The pure display helpers behind the v1.9 Plugin Manager and Command Palette (Converters/V190Display.cs,
/// used from x:Bind function bindings) and the item view models built on them (ViewModels/V190Items.cs).
/// </summary>
public class V190DisplayTests
{
    private const string DrawioFolder = "/b/drawio";

    private static PluginDescriptor Drawio(PluginState state, PluginSource source = PluginSource.Bundled)
    {
        var fs = new InMemoryPluginFileSystem();
        var json = PluginTestData.DrawioManifest;
        fs.AddFile(DrawioFolder + "/plugin.json", json);
        fs.AddFile(DrawioFolder + "/main.js", "x");
        var result = PluginManifestParser.Parse(json, DrawioFolder, fs, PluginTestData.App190, PluginSource.Bundled);
        Assert.NotNull(result.Manifest);
        return new PluginDescriptor(DrawioFolder, source, result.Manifest, result.Diagnostics, null, state, null);
    }

    // ---- PluginListItem ----

    [Fact]
    public void ListItem_FromDrawio()
    {
        var item = PluginListItem.From(Drawio(PluginState.Enabled), false);
        Assert.Equal("draw.io Interop", item.Name);
        Assert.Equal("dI", item.Monogram);
        Assert.Equal("1.0.0 · MermaidDiagram", item.PublisherText);
        Assert.Equal("draw.io Interop, version 1.0.0, built-in, web plugin, enabled", item.AccessibleName);
        Assert.Equal(item.AccessibleName, item.ToString());
        Assert.Equal(Visibility.Visible, item.OkChipVisibility);
        Assert.Equal(Visibility.Collapsed, item.WarnChipVisibility);
        Assert.Equal(Visibility.Collapsed, item.ErrorChipVisibility);
        Assert.True(item.IsEnabled);
        Assert.True(item.CanToggle);
        Assert.True(item.IsBuiltIn);
        Assert.Equal("Web", item.TierText);
        Assert.Equal("Enable draw.io Interop", item.ToggleAutomationName);
    }

    [Theory]
    [InlineData(PluginState.Faulted, true)]
    [InlineData(PluginState.Suspended, true)]
    [InlineData(PluginState.Disabled, false)]
    [InlineData(PluginState.NeedsReview, false)]
    public void ListItem_IsEnabled_FollowsTheOnStates(PluginState state, bool on)
    {
        Assert.Equal(on, PluginListItem.From(Drawio(state), false).IsEnabled);
        Assert.Equal(on, V190Display.IsOnState(state));
    }

    // ---- States ----

    [Theory]
    [InlineData(PluginState.Enabled, "ok", true)]
    [InlineData(PluginState.Invalid, "error", false)]
    [InlineData(PluginState.Incompatible, "error", false)]
    [InlineData(PluginState.NeedsReview, "warn", true)]
    [InlineData(PluginState.Conflict, "warn", false)]
    [InlineData(PluginState.Faulted, "warn", true)]
    [InlineData(PluginState.BlockedByStorePolicy, "attention", false)]
    [InlineData(PluginState.Disabled, "neutral", true)]
    [InlineData(PluginState.Suspended, "error", true)]
    public void States_ToneToggleAndChip(PluginState state, string tone, bool canToggle)
    {
        Assert.Equal(tone, V190Display.PluginStateTone(state));
        Assert.Equal(canToggle, V190Display.CanToggle(state));
        Assert.Equal(Visibility.Visible, V190Display.ChipVisibility(state, tone));
        Assert.Equal(Visibility.Collapsed, V190Display.ChipVisibility(state, tone == "ok" ? "error" : "ok"));
    }

    [Theory]
    [InlineData(PluginState.Enabled, "Enabled")]
    [InlineData(PluginState.Disabled, "Disabled")]
    [InlineData(PluginState.NeedsReview, "Needs review")]
    [InlineData(PluginState.BlockedByStorePolicy, "Blocked (Store edition)")]
    [InlineData(PluginState.Suspended, "Suspended")]
    public void StateLabels(PluginState state, string label)
    {
        Assert.Equal(label, V190Display.PluginStateLabel(state));
    }

    [Theory]
    [InlineData(PluginState.Enabled, false)]
    [InlineData(PluginState.Disabled, false)]
    [InlineData(PluginState.Invalid, true)]
    [InlineData(PluginState.Faulted, true)]
    [InlineData(PluginState.BlockedByStorePolicy, true)]
    public void ProblemStates(PluginState state, bool problem)
    {
        Assert.Equal(problem, V190Display.IsProblemState(state));
        Assert.Equal(problem, V190Display.MatchesFilter(Drawio(state), "problems"));
    }

    // ---- Labels ----

    [Fact]
    public void TierSourceAndEditionLabels()
    {
        Assert.Equal("Native", V190Display.TierLabel(PluginTier.Sidecar));
        Assert.Equal("Web", V190Display.TierLabel(PluginTier.Web));
        Assert.Equal("Native plugin", V190Display.TierBadgeText(PluginTier.Sidecar));
        Assert.Equal("Web plugin", V190Display.TierBadgeText(PluginTier.Web));
        Assert.Equal(V190Display.NativeTierGlyph, V190Display.TierGlyph(PluginTier.Sidecar));
        Assert.Equal("Built-in", V190Display.SourceLabel(PluginSource.Bundled));
        Assert.Equal("Installed", V190Display.SourceLabel(PluginSource.User));
        Assert.Equal("Microsoft Store edition", V190Display.EditionLabel(true));
        Assert.Equal("Standalone edition", V190Display.EditionLabel(false));
        Assert.Equal("Set", V190Display.SecretStatusText(true));
        Assert.Equal("Not set", V190Display.SecretStatusText(false));
        Assert.Equal("High risk", V190Display.PermissionRiskText(PluginPermissionRisk.High));
        Assert.Equal("Icon packs", V190Display.ContributionKindLabel(PluginContributionKind.IconPack));
    }

    [Fact]
    public void LocationText_BuiltInIsReadOnly_InstalledShowsTheFolder()
    {
        Assert.Equal("Built in (read-only)", V190Display.LocationText(PluginSource.Bundled, DrawioFolder));
        var windowsFolder = PluginTestData.Folder(PluginTestData.WindowsRoot, "acme.sample");
        Assert.Equal(windowsFolder, V190Display.LocationText(PluginSource.User, windowsFolder));
        var linuxFolder = PluginTestData.Folder(PluginTestData.LinuxRoot, "acme.sample");
        Assert.Equal(linuxFolder, V190Display.LocationText(PluginSource.User, linuxFolder));
        Assert.Equal(string.Empty, V190Display.LocationText(PluginSource.User, null));
    }

    [Theory]
    [InlineData(null, "?")]
    [InlineData("  ", "?")]
    [InlineData("PlantUML", "Pl")]
    [InlineData("PlantUML Bridge", "PB")]
    [InlineData("draw.io Interop", "dI")]
    [InlineData("x", "X")]
    [InlineData("acme-lint_tool", "al")]
    public void Monogram(string? name, string expected)
    {
        Assert.Equal(expected, V190Display.Monogram(name));
    }

    [Fact]
    public void Visibility_Helpers()
    {
        Assert.Equal(Visibility.Visible, V190Display.VisibleIf(true));
        Assert.Equal(Visibility.Collapsed, V190Display.VisibleIf(false));
        Assert.Equal(Visibility.Collapsed, V190Display.CollapsedIf(true));
        Assert.Equal(Visibility.Visible, V190Display.CollapsedIf(false));
        Assert.Equal(Visibility.Visible, V190Display.ShortcutVisibility("Ctrl+Shift+P"));
        Assert.Equal(Visibility.Collapsed, V190Display.ShortcutVisibility(" "));
        Assert.Equal(Visibility.Collapsed, V190Display.ShortcutVisibility(null));
    }

    // ---- Contributions, permissions, diagnostics ----

    [Fact]
    public void Contributions_Permissions_Diagnostics()
    {
        var d = Drawio(PluginState.Enabled);
        var c = PluginContributionItem.FromContributions(d.Manifest!.Contributes);
        Assert.Equal(4, c.Count);
        Assert.Contains("draw.io Diagram (.drawio, .drawio.xml, .drawio.svg, .xml)", c[0].ItemsText);
        Assert.Equal("1 importer, 2 exporters, 1 linter, 4 commands", V190Display.ContributionSummary(d.Manifest.Contributes));
        var p = PluginPermissionItem.FromPermissions(new[] { "secrets", "document.read", "bogus" }, new[] { "secrets" }, highRiskFirst: true);
        Assert.Equal("secrets", p[0].Name);
        Assert.Equal(Visibility.Visible, p[0].HighRiskVisibility);
        Assert.Equal(Visibility.Visible, p[0].NewBadgeVisibility);
        Assert.Equal("document.read", p[2].Name);
        var diag = PluginDiagnosticItem.FromDiagnostics(new[]
        {
            new PluginDiagnostic("W-X", PluginDiagnosticSeverity.Warning, "$.a", "w"),
            new PluginDiagnostic("E-Y", PluginDiagnosticSeverity.Error, "$.b", "e")
        });
        Assert.True(diag[0].IsError);
        Assert.Equal("E-Y  $.b", diag[0].CodeAndPath);
        Assert.Equal(V190Display.ErrorGlyph, diag[0].SeverityGlyph);
        Assert.Equal(V190Display.WarningGlyph, diag[1].SeverityGlyph);
    }

    [Fact]
    public void ContributionSummary_NothingForNullOrEmpty()
    {
        Assert.Equal("Nothing", V190Display.ContributionSummary(null));
        Assert.Equal("Nothing", V190Display.ContributionSummary(PluginContributions.Empty));
        Assert.Empty(V190Display.ContributionLines(null));
        Assert.Empty(PluginContributionItem.FromContributions(PluginContributions.Empty));
    }

    [Fact]
    public void PermissionLabel_FallsBackToTheRawName()
    {
        Assert.Equal("bogus.permission", V190Display.PermissionLabel("bogus.permission"));
        Assert.Equal(string.Empty, V190Display.PermissionLabel(null));
        Assert.NotEqual("document.read", V190Display.PermissionLabel("document.read"));
    }

    // ---- Secrets, palette, filter/search ----

    [Fact]
    public void Misc()
    {
        var s = new PluginSecretItem("a.b", "api-token", "Token", false);
        Assert.Equal("Not set", s.StatusText);
        s.IsSet = true;
        Assert.Equal("Set", s.StatusText);
        var cp = new CommandPaletteItem("x", "T", "Cat", null, "", false, "why");
        Assert.Equal(Visibility.Collapsed, cp.ShortcutVisibility);
        Assert.Equal(0.5, cp.ItemOpacity);
        Assert.Equal("Cat: T, unavailable: why", cp.AccessibleName);
        Assert.True(V190Display.MatchesFilter(Drawio(PluginState.Faulted), "problems"));
        Assert.False(V190Display.MatchesFilter(Drawio(PluginState.Enabled), "installed"));
        Assert.True(V190Display.MatchesSearch(Drawio(PluginState.Enabled), "DRAWIO"));
    }

    [Theory]
    [InlineData("all", PluginState.Disabled, true)]
    [InlineData("enabled", PluginState.Enabled, true)]
    [InlineData("enabled", PluginState.Disabled, false)]
    [InlineData("builtin", PluginState.Disabled, true)]
    [InlineData("installed", PluginState.Enabled, false)]
    public void MatchesFilter_ForABundledPlugin(string filter, PluginState state, bool expected)
    {
        Assert.Equal(expected, V190Display.MatchesFilter(Drawio(state), filter));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("interop", true)]
    [InlineData("MermaidDiagram", true)]
    [InlineData("com.mermaiddiagram", true)]
    [InlineData("plantuml", false)]
    public void MatchesSearch_NameIdPublisherDescription(string? query, bool expected)
    {
        Assert.Equal(expected, V190Display.MatchesSearch(Drawio(PluginState.Enabled), query));
    }

    [Fact]
    public void EmptyStateText_DependsOnTheFilter()
    {
        Assert.StartsWith("You haven't installed any plugins yet.", V190Display.EmptyStateText("installed"));
        Assert.Equal("No plugins match this filter.", V190Display.EmptyStateText("problems"));
    }

    [Fact]
    public void AccessibleName_ForAnInstalledNativePlugin()
    {
        Assert.Equal("Acme, version 2.0.0, installed, native plugin, needs review",
            V190Display.PluginAccessibleName("Acme", "2.0.0", false, PluginTier.Sidecar, PluginState.NeedsReview));
        Assert.Equal("Unnamed plugin, installed, invalid", V190Display.PluginAccessibleName(" ", null, false, null, PluginState.Invalid));
    }
}
