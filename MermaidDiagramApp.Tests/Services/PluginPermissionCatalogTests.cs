using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>The §3.2.3 permission catalog as data.</summary>
public class PluginPermissionCatalogTests
{
    [Fact]
    public void Catalog_HasFifteenUniquePermissions()
    {
        Assert.Equal(16, PluginPermissionCatalog.All.Count);
        Assert.Equal(16, PluginPermissionCatalog.Names.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("document.read", PluginTierMask.Both, PluginPermissionRisk.Medium, "Read the active document and its diagrams")]
    [InlineData("document.write", PluginTierMask.Both, PluginPermissionRisk.Medium, "Change the active document (each change can be undone)")]
    [InlineData("files.import", PluginTierMask.Both, PluginPermissionRisk.Low, "Open files you choose for import")]
    [InlineData("files.export", PluginTierMask.Both, PluginPermissionRisk.Low, "Save exports to files you choose")]
    [InlineData("clipboard.write", PluginTierMask.Both, PluginPermissionRisk.Low, "Copy text to the clipboard when you run its commands")]
    [InlineData("ui.notify", PluginTierMask.Web, PluginPermissionRisk.Low, "Show notifications")]
    [InlineData("ui.overlay", PluginTierMask.Web, PluginPermissionRisk.Low, "Add badges to the preview")]
    [InlineData("ui.theme", PluginTierMask.Web, PluginPermissionRisk.Low, "Add diagram themes")]
    [InlineData("ui.iconPack", PluginTierMask.Web, PluginPermissionRisk.Low, "Add icon packs")]
    [InlineData("storage", PluginTierMask.Both, PluginPermissionRisk.Low, "Store its own settings")]
    [InlineData("host.drawio", PluginTierMask.Web, PluginPermissionRisk.Low, "Use the built-in draw.io converter and open draw.io")]
    [InlineData("fs.workspace.read", PluginTierMask.Sidecar, PluginPermissionRisk.High, "Read files in the open workspace folder")]
    [InlineData("fs.workspace.write", PluginTierMask.Sidecar, PluginPermissionRisk.High, "Write files in the open workspace folder (asks each time)")]
    [InlineData("network.mediated", PluginTierMask.Sidecar, PluginPermissionRisk.High, "Connect to the internet")]
    [InlineData("secrets", PluginTierMask.Sidecar, PluginPermissionRisk.High, "Use secrets you enter for this plugin")]
    [InlineData("host.plantuml", PluginTierMask.Web, PluginPermissionRisk.Low, "Use the built-in PlantUML converter")]
    public void Row_MatchesSpec(string name, PluginTierMask tiers, PluginPermissionRisk risk, string label)
    {
        Assert.True(PluginPermissionCatalog.TryGet(name, out var info));
        Assert.Equal(tiers, info.Tiers);
        Assert.Equal(risk, info.Risk);
        Assert.Equal(label, info.Label);
        Assert.Equal(label, PluginPermissionCatalog.LabelFor(name));
        Assert.Equal(tiers.HasFlag(PluginTierMask.Web), PluginPermissionCatalog.IsAllowedForTier(name, PluginTier.Web));
        Assert.Equal(tiers.HasFlag(PluginTierMask.Sidecar), PluginPermissionCatalog.IsAllowedForTier(name, PluginTier.Sidecar));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("network")]
    [InlineData("Document.Read")]
    [InlineData("document.read ")]
    public void Unknown_IsNotKnown(string? name)
    {
        Assert.False(PluginPermissionCatalog.IsKnown(name));
        Assert.Null(PluginPermissionCatalog.Find(name));
        Assert.False(PluginPermissionCatalog.IsAllowedForTier(name, PluginTier.Web));
    }

    [Fact]
    public void UnknownPermission_LabelIsRawName_RiskHigh()
    {
        Assert.Equal("weird", PluginPermissionCatalog.LabelFor("weird"));
        Assert.Equal(PluginPermissionRisk.High, PluginPermissionCatalog.RiskFor("weird"));
    }

    [Fact]
    public void HighRisk_IsExactlyTheSidecarOnlyPermissions()
    {
        var high = PluginPermissionCatalog.All.Where(p => p.Risk == PluginPermissionRisk.High).Select(p => p.Name);
        var sidecarOnly = PluginPermissionCatalog.All.Where(p => p.Tiers == PluginTierMask.Sidecar).Select(p => p.Name);
        Assert.Equal(sidecarOnly, high);
        Assert.True(PluginPermissionCatalog.IsHighRisk("secrets"));
        Assert.False(PluginPermissionCatalog.IsHighRisk("storage"));
    }

    [Theory]
    [InlineData(PluginContributionKind.Importer, new[] { "files.import", "document.write" })]
    [InlineData(PluginContributionKind.Exporter, new[] { "files.export", "document.read" })]
    [InlineData(PluginContributionKind.Linter, new[] { "document.read" })]
    [InlineData(PluginContributionKind.Overlay, new[] { "document.read", "ui.overlay" })]
    [InlineData(PluginContributionKind.Theme, new string[0])]
    [InlineData(PluginContributionKind.IconPack, new string[0])]
    [InlineData(PluginContributionKind.Command, new string[0])]
    public void ContributionRequirements(PluginContributionKind kind, string[] expected) =>
        Assert.Equal(expected, PluginPermissionCatalog.RequiredFor(kind));

    [Fact]
    public void RequiredPermissions_AreAllKnown()
    {
        foreach (var kind in Enum.GetValues<PluginContributionKind>())
        {
            Assert.All(PluginPermissionCatalog.RequiredFor(kind), p => Assert.True(PluginPermissionCatalog.IsKnown(p)));
        }
    }

    [Fact]
    public void Added_ReturnsNewPermissionsInCatalogOrder()
    {
        var added = PluginPermissionCatalog.Added(new[] { "document.read" }, new[] { "storage", "document.read", "document.write" });
        Assert.Equal(new[] { "document.write", "storage" }, added);
    }

    [Fact]
    public void Subset_AndSetEquality()
    {
        Assert.True(PluginPermissionCatalog.IsSubset(new[] { "storage" }, new[] { "storage", "ui.notify" }));
        Assert.False(PluginPermissionCatalog.IsSubset(new[] { "storage", "secrets" }, new[] { "storage" }));
        Assert.True(PluginPermissionCatalog.IsSubset(Array.Empty<string>(), null));
        Assert.True(PluginPermissionCatalog.SetEquals(new[] { "a", "b" }, new[] { "b", "a", "a" }));
        Assert.False(PluginPermissionCatalog.SetEquals(new[] { "a" }, new[] { "a", "b" }));
    }

    [Fact]
    public void Order_UnknownLast()
    {
        Assert.Equal(new[] { "document.read", "storage", "zzz" }, PluginPermissionCatalog.Order(new[] { "zzz", "storage", "document.read" }));
    }

    [Fact]
    public void NativeWarning_IsTheFixedSpecText() =>
        Assert.Equal("Native plugins run with your Windows account's rights. MermaidDiagram can't stop them from reading files or using the network directly. Install only plugins you trust.",
            PluginPermissionCatalog.NativePluginWarning);

    [Fact]
    public void Constants_MatchNames()
    {
        Assert.Equal(new[]
        {
            PluginPermissionCatalog.DocumentRead, PluginPermissionCatalog.DocumentWrite, PluginPermissionCatalog.FilesImport, PluginPermissionCatalog.FilesExport,
            PluginPermissionCatalog.ClipboardWrite, PluginPermissionCatalog.UiNotify, PluginPermissionCatalog.UiOverlay, PluginPermissionCatalog.UiTheme,
            PluginPermissionCatalog.UiIconPack, PluginPermissionCatalog.Storage, PluginPermissionCatalog.HostDrawio, PluginPermissionCatalog.FsWorkspaceRead,
            PluginPermissionCatalog.FsWorkspaceWrite, PluginPermissionCatalog.NetworkMediated, PluginPermissionCatalog.Secrets, PluginPermissionCatalog.HostPlantUml,
        }, PluginPermissionCatalog.Names);
    }
}
