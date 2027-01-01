using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// G3: every v1.8 path helper accepts <c>/</c> (and <c>\</c> on Windows) input, emits <c>/</c> in
/// Mermaid hrefs and JSON, and compares paths the OS way. Expected full paths go through
/// <see cref="Path.GetFullPath(string)"/> so the same assertions hold on Linux and Windows.
/// </summary>
public sealed class PathNormalizationV180Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-g3-" + Guid.NewGuid().ToString("N"));

    public PathNormalizationV180Tests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private static string N(string path) => Path.GetFullPath(path);

    private string P(params string[] parts) => N(Path.Combine(new[] { _root }.Concat(parts).ToArray()));

    #region ToRelativeHref

    [Fact]
    public void RelativeHref_NestedChild_UsesForwardSlashes()
    {
        var href = SubDiagramNavigationService.ToRelativeHref(P("docs", "system.mmd"), P("docs", "system", "payments.mmd"));
        Assert.Equal("system/payments.mmd", href);
    }

    [Fact]
    public void RelativeHref_SiblingFolder_GoesUp()
    {
        var href = SubDiagramNavigationService.ToRelativeHref(P("docs", "a", "parent.mmd"), P("docs", "b", "child.mmd"));
        Assert.Equal("../b/child.mmd", href);
        Assert.DoesNotContain('\\', href);
    }

    [Fact]
    public void RelativeHref_Spaces_AreEncoded_NeverRooted()
    {
        var href = SubDiagramNavigationService.ToRelativeHref(P("my docs", "p.mmd"), P("my docs", "sub dir", "c d.mmd"));
        Assert.Equal("sub%20dir/c%20d.mmd", href);
        Assert.False(href.StartsWith('/'));
    }

    [Fact]
    public void RelativeHref_WindowsBackslashInput()
    {
        if (!OperatingSystem.IsWindows()) return;
        var href = SubDiagramNavigationService.ToRelativeHref(@"C:\ws\docs\p.mmd", @"C:\ws\docs\sub\c.mmd");
        Assert.Equal("sub/c.mmd", href);
    }

    #endregion

    #region Resolve + create plan

    [Fact]
    public void Resolve_ForwardSlashLink_GivesOsFullPath()
    {
        var child = P("services", "payments.mmd");
        var resolver = new CrossFileLinkResolverService(p => string.Equals(N(p), child, StringComparison.OrdinalIgnoreCase));
        var service = new SubDiagramNavigationService(resolver);
        var link = new SubDiagramLink(0, "Pay", "services/payments.mmd", null, SubDiagramLinkSource.ClickDirective, 3);

        var resolution = service.Resolve(link, P("system.mmd"), _root);

        Assert.Equal(SubDiagramLinkState.Ok, resolution.State);
        Assert.Equal(child, N(resolution.FullPath!));
    }

    [Fact]
    public void Resolve_TraversalOutsideRoot_Blocked()
    {
        var service = new SubDiagramNavigationService(new CrossFileLinkResolverService(_ => true));
        var link = new SubDiagramLink(0, "Pay", "../../outside.mmd", null, SubDiagramLinkSource.ClickDirective, 3);

        var resolution = service.Resolve(link, P("docs", "system.mmd"), P("docs"));

        Assert.NotEqual(SubDiagramLinkState.Ok, resolution.State);
    }

    [Fact]
    public void CreatePlan_SubfolderMode_HrefForwardSlash_PathUnderParentStem()
    {
        var service = new SubDiagramNavigationService(new CrossFileLinkResolverService(_ => false));
        var request = new SubDiagramCreateRequest(
            "flowchart LR\n  Pay[Payments]\n", false, P("docs", "system.mmd"), _root,
            0, "Pay", "Payments Service", null, SubDiagramFolderMode.ParentStemSubfolder, null,
            SubDiagramTemplate.Flowchart, "System");

        var plan = service.PlanCreateAndLink(request, _ => false);

        Assert.True(plan.Success, plan.Error);
        Assert.Equal(P("docs", "system", "payments-service.mmd"), N(plan.ChildFullPath!));
        Assert.Equal("system/payments-service.mmd", plan.ChildRelativeHref);
        Assert.Contains("\"system/payments-service.mmd\"", plan.ClickLine);
    }

    [Fact]
    public void CreatePlan_CustomFolderWithBackslashesOrSlashes_StaysInside()
    {
        var service = new SubDiagramNavigationService(new CrossFileLinkResolverService(_ => false));
        SubDiagramCreationPlan Plan(string folder) => service.PlanCreateAndLink(new SubDiagramCreateRequest(
            "flowchart LR\n  Pay[Payments]\n", false, P("docs", "system.mmd"), _root,
            0, "Pay", "Pay", "pay.mmd", SubDiagramFolderMode.Custom, folder,
            SubDiagramTemplate.Blank, "System"), _ => false);

        var slash = Plan("parts/pay");
        Assert.True(slash.Success, slash.Error);
        Assert.Equal(P("docs", "parts", "pay", "pay.mmd"), N(slash.ChildFullPath!));
        Assert.Equal("parts/pay/pay.mmd", slash.ChildRelativeHref);

        Assert.False(Plan("../../escape").Success);
    }

    #endregion

    #region Navigation stack

    [Fact]
    public void Stack_SameFileDifferentSpelling_IsSameDiagram()
    {
        var stack = new SubDiagramNavigationStack();
        var file = P("a", "root.mmd");
        stack.Reset(new BreadcrumbItem("Root", file, null, 0, 0));

        var dotted = Path.Combine(_root, "a", ".", "root.mmd");
        Assert.Equal(DrillPushOutcome.SameDiagram, stack.Push(new BreadcrumbItem("Root", dotted, null, 0, 1)));
    }

    [Fact]
    public void Stack_CaseInsensitiveOnWindowsOnly()
    {
        var stack = new SubDiagramNavigationStack();
        stack.Reset(new BreadcrumbItem("Root", P("Root.mmd"), null, 0, 0));
        var outcome = stack.Push(new BreadcrumbItem("root", P("root.mmd"), null, 0, 1));

        Assert.Equal(OperatingSystem.IsWindows() ? DrillPushOutcome.SameDiagram : DrillPushOutcome.Pushed, outcome);
    }

    #endregion

    #region Icon packs

    [Fact]
    public void LocalPack_ManifestFileWithBackslashes_Loads()
    {
        var pack = P("pack");
        Directory.CreateDirectory(Path.Combine(pack, "icons"));
        File.WriteAllText(Path.Combine(pack, "icons", "api.svg"),
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M4 4h16v16H4z\"/></svg>");
        File.WriteAllText(Path.Combine(pack, "pack.json"),
            "{\"schema\":1,\"id\":\"acme\",\"name\":\"Acme\",\"icons\":[{\"file\":\"icons\\\\api.svg\",\"name\":\"api\"}]}");

        var result = new LocalIconPackLoaderService().LoadFolder(pack);

        Assert.True(result.Success, result.Error);
        Assert.Contains(result.Pack!.Icons, i => i.Name == "api");
    }

    [Fact]
    public void LocalPack_ManifestTraversal_Skipped()
    {
        var pack = P("pack2");
        Directory.CreateDirectory(pack);
        File.WriteAllText(P("outside.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M1 1h2\"/></svg>");
        File.WriteAllText(Path.Combine(pack, "ok.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M1 1h2\"/></svg>");
        File.WriteAllText(Path.Combine(pack, "pack.json"),
            "{\"schema\":1,\"id\":\"x\",\"icons\":[{\"file\":\"../outside.svg\",\"name\":\"bad\"},{\"file\":\"ok.svg\",\"name\":\"ok\"}]}");

        var result = new LocalIconPackLoaderService().LoadFolder(pack);

        Assert.DoesNotContain(result.Pack?.Icons ?? Array.Empty<IconDefinition>(), i => i.Name == "bad");
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void IconPackSettings_FolderPaths_RoundTripVerbatim()
    {
        var store = new InMemoryKeyValueStore();
        var settings = new IconPackSettingsService(store);
        Assert.True(settings.AddFolder(P("packs", "acme")));
        Assert.True(settings.AddFolder(@"C:\packs\corp"));

        Assert.Equal(new[] { P("packs", "acme"), @"C:\packs\corp" }, new IconPackSettingsService(store).LoadFolders());
    }

    #endregion
}
