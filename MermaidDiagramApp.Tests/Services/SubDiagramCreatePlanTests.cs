using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// <see cref="SubDiagramNavigationService.PlanCreateAndLink"/>, <see cref="SubDiagramNavigationService.ValidateChildFileName"/>,
/// <see cref="SubDiagramNavigationService.ToRelativeHref"/> and <see cref="SubDiagramTemplates"/>: folder
/// modes, containment, collisions, name rules, hrefs with '/' on every OS, the single parent edit and
/// templates that parse as their type. Expected paths go through <see cref="N"/>; the fake
/// <c>fileExists</c> accepts the raw and the full form.
/// </summary>
public class SubDiagramCreatePlanTests
{
    private const string Root = "/ws";
    private const string Parent = "/ws/services/system.mmd";
    private const string ParentText = "flowchart LR\n  Web[Web App] --> Pay[Payments Service]\n  Pay --> Ledger[(Ledger)]";

    private static string N(string path) => Path.GetFullPath(path);

    private static readonly SubDiagramNavigationService Service = new(new CrossFileLinkResolverService(_ => false, _ => null, StringComparison.Ordinal));

    private static Func<string, bool> Exists(params string[] raw)
    {
        var set = new HashSet<string>(raw.Concat(raw.Select(N)), StringComparer.Ordinal);
        return path => set.Contains(path);
    }

    private static SubDiagramCreateRequest Request(
        string nodeId = "Pay", string title = "Payments Service", string? fileName = null,
        SubDiagramFolderMode mode = SubDiagramFolderMode.ParentStemSubfolder, string? custom = null,
        SubDiagramTemplate template = SubDiagramTemplate.Flowchart, string text = ParentText, bool isMarkdown = false,
        string? parent = Parent, string? root = Root, int diagramIndex = 0) =>
        new(text, isMarkdown, parent, root, diagramIndex, nodeId, title, fileName, mode, custom, template, "System Overview");

    private static SubDiagramCreationPlan Plan(SubDiagramCreateRequest request, Func<string, bool>? exists = null) =>
        Service.PlanCreateAndLink(request, exists ?? Exists());

    #region happy path and folders

    [Fact]
    public void DefaultRequest_PlansStemSubfolder_AndClickEdit()
    {
        var plan = Plan(Request());
        Assert.True(plan.Success, plan.Error);
        Assert.Null(plan.Error);
        Assert.Equal(N("/ws/services/system/payments-service.mmd"), plan.ChildFullPath);
        Assert.Equal("system/payments-service.mmd", plan.ChildRelativeHref);
        Assert.Equal("click Pay href \"system/payments-service.mmd\" \"Open Payments Service\"", plan.ClickLine);
        Assert.False(plan.ReplacesExistingLink);

        var edit = plan.ParentEdit!;
        Assert.True(MermaidSourceEditService.MatchesExpected(ParentText, edit));
        var updated = MermaidSourceEditService.Apply(ParentText, edit);
        Assert.EndsWith("\n  click Pay href \"system/payments-service.mmd\" \"Open Payments Service\"", updated);
    }

    [Fact]
    public void AppliedEdit_ParsesBackAsSubDiagramLink()
    {
        var plan = Plan(Request());
        var updated = MermaidSourceEditService.Apply(ParentText, plan.ParentEdit!);
        var link = Assert.Single(Service.ParseLinks(updated, false));
        Assert.Equal(("Pay", "system/payments-service.mmd", "Payments Service"), (link.NodeId, link.Target, link.Title));
    }

    [Fact]
    public void SameFolder_PutsChildNextToParent()
    {
        var plan = Plan(Request(mode: SubDiagramFolderMode.SameFolder));
        Assert.Equal(N("/ws/services/payments-service.mmd"), plan.ChildFullPath);
        Assert.Equal("payments-service.mmd", plan.ChildRelativeHref);
    }

    [Theory]
    [InlineData("parts", "/ws/services/parts/payments-service.mmd", "parts/payments-service.mmd")]
    [InlineData("parts/deep", "/ws/services/parts/deep/payments-service.mmd", "parts/deep/payments-service.mmd")]
    [InlineData("parts\\deep", "/ws/services/parts/deep/payments-service.mmd", "parts/deep/payments-service.mmd")]
    [InlineData("../shared", "/ws/shared/payments-service.mmd", "../shared/payments-service.mmd")]
    [InlineData("/top", "/ws/top/payments-service.mmd", "../top/payments-service.mmd")]
    [InlineData("./", "/ws/services/payments-service.mmd", "payments-service.mmd")]
    [InlineData("", "/ws/services/payments-service.mmd", "payments-service.mmd")]
    [InlineData("my docs", "/ws/services/my docs/payments-service.mmd", "my%20docs/payments-service.mmd")]
    public void CustomFolder_RelativeToParent_OrRootWithSlash(string custom, string expectedFull, string expectedHref)
    {
        var plan = Plan(Request(mode: SubDiagramFolderMode.Custom, custom: custom));
        Assert.True(plan.Success, plan.Error);
        Assert.Equal(N(expectedFull), plan.ChildFullPath);
        Assert.Equal(expectedHref, plan.ChildRelativeHref);
    }

    [Theory]
    [InlineData("../../outside")]
    [InlineData("..\\..\\outside")]
    [InlineData("/../etc")]
    public void CustomFolder_OutsideWorkspace_IsRefused(string custom)
    {
        var plan = Plan(Request(mode: SubDiagramFolderMode.Custom, custom: custom));
        Assert.False(plan.Success);
        Assert.Contains("inside the workspace", plan.Error);
        Assert.Null(plan.ParentEdit);
    }

    [Theory]
    [InlineData("//server/share")]
    [InlineData("C:/Windows")]
    [InlineData("a:b")]
    [InlineData("bad|name")]
    [InlineData("con")]
    [InlineData("trailing.")]
    public void CustomFolder_InvalidForms_AreRefused(string custom)
    {
        var plan = Plan(Request(mode: SubDiagramFolderMode.Custom, custom: custom));
        Assert.False(plan.Success);
        Assert.NotNull(plan.Error);
    }

    [Fact]
    public void NoWorkspace_ContainsInParentFolder()
    {
        Assert.True(Plan(Request(root: null, mode: SubDiagramFolderMode.Custom, custom: "sub")).Success);
        var outside = Plan(Request(root: null, mode: SubDiagramFolderMode.Custom, custom: "../x"));
        Assert.False(outside.Success);
        Assert.Contains("parent file's folder", outside.Error);
        var rootRelative = Plan(Request(root: null, mode: SubDiagramFolderMode.Custom, custom: "/x"));
        Assert.Equal(CrossFileLinkResolverService.RootRelativeNeedsWorkspaceMessage, rootRelative.Error);
    }

    [Fact]
    public void ParentOutsideWorkspace_ContainsInParentFolder()
    {
        var plan = Plan(Request(parent: "/elsewhere/sys.mmd", mode: SubDiagramFolderMode.SameFolder));
        Assert.True(plan.Success, plan.Error);
        Assert.Equal(N("/elsewhere/payments-service.mmd"), plan.ChildFullPath);
    }

    #endregion

    #region collisions

    [Fact]
    public void Collision_AddsNumberSuffix()
    {
        var plan = Plan(Request(), Exists("/ws/services/system/payments-service.mmd"));
        Assert.Equal(N("/ws/services/system/payments-service-2.mmd"), plan.ChildFullPath);
        Assert.Equal("system/payments-service-2.mmd", plan.ChildRelativeHref);
    }

    [Fact]
    public void Collision_SkipsTakenSuffixes()
    {
        var plan = Plan(Request(), Exists("/ws/services/system/payments-service.mmd", "/ws/services/system/payments-service-2.mmd",
            "/ws/services/system/payments-service-3.mmd"));
        Assert.Equal(N("/ws/services/system/payments-service-4.mmd"), plan.ChildFullPath);
    }

    [Fact]
    public void Collision_AllNinetyNineTaken_IsAnError()
    {
        var plan = Service.PlanCreateAndLink(Request(), path => path.Contains("payments-service", StringComparison.Ordinal));
        Assert.False(plan.Success);
        Assert.Contains("already exist", plan.Error);
    }

    [Fact]
    public void Collision_ExplicitFileNameKeepsExtension()
    {
        var plan = Plan(Request(fileName: "flow.mermaid"), Exists("/ws/services/system/flow.mermaid"));
        Assert.Equal(N("/ws/services/system/flow-2.mermaid"), plan.ChildFullPath);
    }

    [Fact]
    public void FileExistsThatThrows_IsTreatedAsTaken()
    {
        var calls = 0;
        var plan = Service.PlanCreateAndLink(Request(), _ => ++calls == 1 ? throw new IOException("denied") : false);
        Assert.Equal(N("/ws/services/system/payments-service-2.mmd"), plan.ChildFullPath);
    }

    [Fact]
    public void ChildNeverEqualsParent()
    {
        var plan = Plan(Request(fileName: "system.mmd", mode: SubDiagramFolderMode.SameFolder));
        Assert.Equal(N("/ws/services/system-2.mmd"), plan.ChildFullPath);
    }

    #endregion

    #region validation

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void UnsavedParent_IsRefused(string? parent)
    {
        var plan = Plan(Request(parent: parent));
        Assert.False(plan.Success);
        Assert.Equal(SubDiagramNavigationService.SaveFirstError, plan.Error);
    }

    [Fact]
    public void SequenceDiagram_IsRefused()
    {
        var plan = Plan(Request(nodeId: "A", text: "sequenceDiagram\n  participant A\n  A->>B: hi"));
        Assert.False(plan.Success);
        Assert.Equal(SubDiagramNavigationService.UnsupportedDiagramError, plan.Error);
    }

    [Fact]
    public void ClassDiagram_IsAllowed()
    {
        var plan = Plan(Request(nodeId: "Order", title: "Order Model", text: "classDiagram\n  class Order\n  class Invoice\n  Order --> Invoice"));
        Assert.True(plan.Success, plan.Error);
        Assert.Equal("click Order href \"system/order-model.mmd\" \"Open Order Model\"", plan.ClickLine);
    }

    [Theory]
    [InlineData("Nope")]
    [InlineData("")]
    public void UnknownNode_IsRefused(string nodeId)
    {
        var plan = Plan(Request(nodeId: nodeId));
        Assert.False(plan.Success);
        Assert.Contains("isn't in this diagram", plan.Error);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void MissingDiagram_IsRefused(int index)
    {
        Assert.False(Plan(Request(diagramIndex: index)).Success);
    }

    [Fact]
    public void InvalidFileName_IsRefused()
    {
        var plan = Plan(Request(fileName: "bad:name.mmd"));
        Assert.False(plan.Success);
        Assert.Equal(SubDiagramNavigationService.ValidateChildFileName("bad:name.mmd"), plan.Error);
    }

    [Fact]
    public void FileNameWithoutExtension_GetsMmd()
    {
        Assert.Equal(N("/ws/services/system/ledger.mmd"), Plan(Request(fileName: "ledger")).ChildFullPath);
    }

    [Fact]
    public void ExistingClickLine_IsReplaced()
    {
        var text = ParentText + "\n  click Pay href \"old.mmd\"";
        var plan = Plan(Request(text: text));
        Assert.True(plan.ReplacesExistingLink);
        Assert.Equal(4, plan.ParentEdit!.StartLine);
        Assert.Equal(1, plan.ParentEdit.RemoveLineCount);
        Assert.Equal(new[] { "  click Pay href \"old.mmd\"" }, plan.ParentEdit.ExpectedOldLines);
    }

    [Fact]
    public void MarkdownParent_InsertsBeforeClosingFence_AndHrefIsRelativeToFile()
    {
        var text = "# Doc\n\n```mermaid\nflowchart LR\n  A --> Pay\n```\n\n```mermaid\nflowchart TB\n  X --> Y\n```\n";
        var plan = Plan(Request(nodeId: "Y", title: "Why", text: text, isMarkdown: true, parent: "/ws/docs/readme.md", diagramIndex: 1));
        Assert.True(plan.Success, plan.Error);
        Assert.Equal("readme/why.mmd", plan.ChildRelativeHref);
        var updated = MermaidSourceEditService.Apply(text, plan.ParentEdit!);
        Assert.Contains("  X --> Y\n  click Y href \"readme/why.mmd\" \"Open Why\"\n```", updated);
    }

    [Fact]
    public void TitleWithQuotes_IsEncodedInTooltip()
    {
        var plan = Plan(Request(title: "The \"core\""));
        Assert.True(plan.Success, plan.Error);
        Assert.Equal("click Pay href \"system/the-core.mmd\" \"Open The #quot;core#quot;\"", plan.ClickLine);
    }

    [Fact]
    public void BlankTitle_FallsBackToNodeId()
    {
        var plan = Plan(Request(title: "   "));
        Assert.Equal(N("/ws/services/system/pay.mmd"), plan.ChildFullPath);
    }

    [Fact]
    public void NullRequest_IsAFailure()
    {
        Assert.False(Service.PlanCreateAndLink(null!, Exists()).Success);
    }

    #endregion

    #region file names and hrefs

    [Theory]
    [InlineData("payments.mmd")]
    [InlineData("payments.mermaid")]
    [InlineData("Payments.MMD")]
    [InlineData("payments")]
    [InlineData("a b c.mmd")]
    [InlineData("com10.mmd")]
    public void ValidFileNames(string name)
    {
        Assert.Null(SubDiagramNavigationService.ValidateChildFileName(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b.mmd")]
    [InlineData("a\\b.mmd")]
    [InlineData("a:b.mmd")]
    [InlineData("a*b.mmd")]
    [InlineData("a?b.mmd")]
    [InlineData("a\"b.mmd")]
    [InlineData("a<b.mmd")]
    [InlineData("a>b.mmd")]
    [InlineData("a|b.mmd")]
    [InlineData("a\tb.mmd")]
    [InlineData(" lead.mmd")]
    [InlineData("trail.mmd ")]
    [InlineData(".hidden.mmd")]
    [InlineData("trail.")]
    [InlineData("CON")]
    [InlineData("con.mmd")]
    [InlineData("Prn.mermaid")]
    [InlineData("aux.x.mmd")]
    [InlineData("NUL.mmd")]
    [InlineData("COM1.mmd")]
    [InlineData("lpt9.mmd")]
    [InlineData("notes.md")]
    [InlineData("notes.txt")]
    [InlineData("my.diagram")]
    public void InvalidFileNames(string? name)
    {
        Assert.NotNull(SubDiagramNavigationService.ValidateChildFileName(name));
    }

    [Fact]
    public void FileNameLength_LimitIsOneHundred()
    {
        Assert.Null(SubDiagramNavigationService.ValidateChildFileName(new string('a', 96) + ".mmd"));
        Assert.NotNull(SubDiagramNavigationService.ValidateChildFileName(new string('a', 97) + ".mmd"));
        Assert.NotNull(SubDiagramNavigationService.ValidateChildFileName(new string('a', 97)));
    }

    [Theory]
    [InlineData("/ws/a/parent.mmd", "/ws/a/b/child.mmd", "b/child.mmd")]
    [InlineData("/ws/a/parent.mmd", "/ws/child.mmd", "../child.mmd")]
    [InlineData("/ws/a/parent.mmd", "/ws/a/my child.mmd", "my%20child.mmd")]
    [InlineData("/ws/a/parent.mmd", "/ws/a/x#1.mmd", "x%231.mmd")]
    [InlineData("/ws/a/parent.mmd", "/ws/a/100%.mmd", "100%25.mmd")]
    [InlineData("/ws/a/parent.md", "/ws/b/c/d.mmd", "../b/c/d.mmd")]
    public void ToRelativeHref_UsesSlashesAndEncoding(string parent, string child, string expected)
    {
        var href = SubDiagramNavigationService.ToRelativeHref(N(parent), N(child));
        Assert.Equal(expected, href);
        Assert.DoesNotContain('\\', href);
        Assert.False(href.StartsWith('/'));
    }

    [Fact]
    public void ToRelativeHref_EncodedHref_ResolvesBackThroughResolver()
    {
        var child = N("/ws/a/my child#1.mmd");
        var resolver = new CrossFileLinkResolverService(p => p == child, _ => null, StringComparison.Ordinal);
        var href = SubDiagramNavigationService.ToRelativeHref(N("/ws/a/parent.mmd"), child);
        var r = resolver.Resolve(href, N("/ws/a/parent.mmd"), N("/ws"));
        Assert.Equal(CrossFileLinkKind.LocalFile, r.Kind);
        Assert.Equal(child, r.FullPath);
    }

    [Fact]
    public void ToRelativeHref_WindowsSeparators_BecomeSlashes()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal("sub/deep/c.mmd", SubDiagramNavigationService.ToRelativeHref(@"C:\ws\p.mmd", @"C:\ws\sub\deep\c.mmd"));
    }

    #endregion

    #region templates

    [Theory]
    [InlineData(SubDiagramTemplate.Flowchart, "flowchart")]
    [InlineData(SubDiagramTemplate.Sequence, "sequence")]
    [InlineData(SubDiagramTemplate.Architecture, "architecture")]
    [InlineData(SubDiagramTemplate.Blank, "flowchart")]
    public void Templates_ParseAsTheirType(SubDiagramTemplate template, string type)
    {
        var plan = Plan(Request(template: template));
        var content = plan.ChildContent!;
        var block = Assert.Single(MermaidElementLocator.EnumerateBlocks(content, false));
        Assert.Equal(type, block.Type);
        Assert.StartsWith("---\ntitle: Payments Service\n---\n%% @parent ../system.mmd \"System Overview\"\n", content);
        Assert.DoesNotContain('\r', content);
        Assert.EndsWith("\n", content);
    }

    [Fact]
    public void FlowchartTemplate_HasStartNodeWithTitle()
    {
        var content = Plan(Request()).ChildContent!;
        Assert.Contains("  start([Payments Service]) --> step1[First step]\n", content);
        var ids = MermaidElementLocator.EnumerateElements(content, false).Select(e => e.Id).ToList();
        Assert.Contains("start", ids);
        Assert.Contains("step1", ids);
    }

    [Fact]
    public void SequenceTemplate_HasTwoParticipants()
    {
        var content = Plan(Request(template: SubDiagramTemplate.Sequence)).ChildContent!;
        var participants = MermaidElementLocator.EnumerateElements(content, false).Select(e => e.Id).ToList();
        Assert.Equal(new[] { "C", "S" }, participants);
        Assert.Contains("C->>S: Request", content);
    }

    [Fact]
    public void ArchitectureTemplate_UsesBuiltInIcons()
    {
        var content = Plan(Request(template: SubDiagramTemplate.Architecture)).ChildContent!;
        Assert.Contains("group main(cloud)[Payments Service]", content);
        Assert.Contains("service api(server)[API] in main", content);
        Assert.Contains("service db(database)[Database] in main", content);
    }

    [Fact]
    public void Template_TitleAndParentPointer_RoundTrip()
    {
        var plan = Plan(Request(title: "Pay: \"the core\" #1"));
        var content = plan.ChildContent!;
        Assert.Contains("title: \"Pay: \\\"the core\\\" #1\"\n", content);
        Assert.Equal("Pay: \"the core\" #1", Service.DeriveTitle(content, false, 0, plan.ChildFullPath));
        var pointer = SubDiagramNavigationService.ParseParentPointer(content);
        Assert.Equal("../system.mmd", pointer!.Target);

        // The pointer resolves back to the parent from the child
        var resolver = new CrossFileLinkResolverService(p => p == N(Parent), _ => null, StringComparison.Ordinal);
        var resolution = new SubDiagramNavigationService(resolver).Resolve(pointer, plan.ChildFullPath, N(Root));
        Assert.Equal(SubDiagramLinkState.Ok, resolution.State);
        Assert.Equal(N(Parent), resolution.FullPath);
    }

    [Fact]
    public void Template_SpecialTitle_KeepsDiagramValid()
    {
        var plan = Plan(Request(title: "A [b] (c); d", template: SubDiagramTemplate.Flowchart));
        var block = Assert.Single(MermaidElementLocator.EnumerateBlocks(plan.ChildContent!, false));
        Assert.Equal("flowchart", block.Type);
        Assert.Contains("start([\"A [b] (c); d\"])", plan.ChildContent);
        var sequence = Plan(Request(title: "A [b] (c); d", template: SubDiagramTemplate.Sequence)).ChildContent!;
        Assert.Contains("participant S as A b c d\n", sequence);
    }

    #endregion
}
