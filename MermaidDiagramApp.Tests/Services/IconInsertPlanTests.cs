using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class IconInsertPlanTests
{
    private static readonly IconPackCatalogService Catalog = new();

    private static IconInsertRequest Req(string text, bool md, int line, IconInsertMode mode, string icon = "aws:lambda",
        string? label = null, string? nodeId = null, int? diagram = null) =>
        new(text, md, line, 1, mode, icon, label, nodeId, diagram);

    private static string Apply(string text, MermaidInsertionPlan plan)
    {
        Assert.True(plan.Success, plan.Error);
        Assert.NotNull(plan.Edit);
        Assert.True(MermaidSourceEditService.MatchesExpected(text, plan.Edit!));
        return MermaidSourceEditService.Apply(text, plan.Edit!);
    }

    private const string Flow = "flowchart TD\n    A[Start] --> B[End]\n";
    private const string Arch = "architecture-beta\n    group api(cloud)[API]\n    service db(database)[Database] in api\n";

    // ------------------------------------------------------------ Node with icon

    [Fact]
    public void NodeWithIcon_InFlowchartMmd_InsertsNodeAndDirectiveAtCaret()
    {
        var result = Apply(Flow, Catalog.PlanInsert(Req(Flow, false, 2, IconInsertMode.NodeWithIcon)));
        Assert.Equal("flowchart TD\n    A[Start] --> B[End]\n    lambda1[Lambda]\n    %% @icon lambda1 aws:lambda\n", result);
    }

    [Fact]
    public void NodeWithIcon_GeneratesUniqueIds()
    {
        var text = "flowchart TD\n    lambda1[Lambda] --> lambda2\n";
        var result = Apply(text, Catalog.PlanInsert(Req(text, false, 2, IconInsertMode.NodeWithIcon)));
        Assert.Contains("lambda3[Lambda]", result);
        Assert.Contains("%% @icon lambda3 aws:lambda", result);
    }

    [Fact]
    public void NodeWithIcon_DashedIconNameBecomesUnderscoreId()
    {
        var result = Apply(Flow, Catalog.PlanInsert(Req(Flow, false, 2, IconInsertMode.NodeWithIcon, "aws:api-gateway")));
        Assert.Contains("api_gateway1[API Gateway]", result);
    }

    [Fact]
    public void NodeWithIcon_UsesGivenIdAndLabel()
    {
        var result = Apply(Flow, Catalog.PlanInsert(Req(Flow, false, 2, IconInsertMode.NodeWithIcon, label: "Resize images", nodeId: "resize")));
        Assert.Contains("resize[Resize images]", result);
        Assert.Contains("%% @icon resize aws:lambda", result);
    }

    [Fact]
    public void NodeWithIcon_EscapesSpecialLabels()
    {
        var result = Apply(Flow, Catalog.PlanInsert(Req(Flow, false, 2, IconInsertMode.NodeWithIcon, label: "Say \"hi\" [now]")));
        Assert.Contains("lambda1[\"Say #quot;hi#quot; [now]\"]", result);
    }

    [Theory]
    [InlineData("A", "already exists")]
    [InlineData("end", "reserved")]
    [InlineData("1abc", "Use letters")]
    [InlineData("a b", "Use letters")]
    public void NodeWithIcon_InvalidIds_Fail(string id, string message)
    {
        var plan = Catalog.PlanInsert(Req(Flow, false, 2, IconInsertMode.NodeWithIcon, nodeId: id));
        Assert.False(plan.Success);
        Assert.Contains(message, plan.Error);
    }

    [Fact]
    public void NodeWithIcon_MultilineLabel_Fails()
    {
        var plan = Catalog.PlanInsert(Req(Flow, false, 2, IconInsertMode.NodeWithIcon, label: "a\nb"));
        Assert.False(plan.Success);
        Assert.Contains("line breaks", plan.Error);
    }

    [Fact]
    public void NodeWithIcon_InMarkdownFence_InsertsInsideTheFence()
    {
        var text = "# Doc\n\n```mermaid\nflowchart LR\n  A --> B\n```\n\nAfter\n";
        var result = Apply(text, Catalog.PlanInsert(Req(text, true, 5, IconInsertMode.NodeWithIcon, "k8s:pod")));
        Assert.Equal("# Doc\n\n```mermaid\nflowchart LR\n  A --> B\n  pod1[Pod]\n  %% @icon pod1 k8s:pod\n```\n\nAfter\n", result);
    }

    [Fact]
    public void NodeWithIcon_MarkdownOutsideFence_CreatesNewFlowchartFence()
    {
        var text = "# Title\n\nSome text\n";
        var plan = Catalog.PlanInsert(Req(text, true, 3, IconInsertMode.NodeWithIcon));
        var result = Apply(text, plan);
        Assert.Equal(InsertionMode.NewFenceAtCursor, plan.Mode);
        Assert.Contains("```mermaid\nflowchart TD\n    lambda1[Lambda]\n    %% @icon lambda1 aws:lambda\n```", result);
    }

    [Fact]
    public void NodeWithIcon_EmptyMmd_WritesNewFlowchart()
    {
        var plan = Catalog.PlanInsert(Req(string.Empty, false, 1, IconInsertMode.NodeWithIcon, "system:user"));
        var result = Apply(string.Empty, plan);
        Assert.Equal(InsertionMode.RawAtCursor, plan.Mode);
        Assert.StartsWith("flowchart TD\n    user1[User]\n    %% @icon user1 system:user", result);
    }

    [Fact]
    public void NodeWithIcon_InSequenceDiagram_Fails()
    {
        var text = "sequenceDiagram\n    A->>B: hi\n";
        var plan = Catalog.PlanInsert(Req(text, false, 2, IconInsertMode.NodeWithIcon));
        Assert.False(plan.Success);
        Assert.Equal(IconPackCatalogService.NeedsFlowchartMessage, plan.Error);
    }

    [Fact]
    public void UnknownIcon_Fails()
    {
        var plan = Catalog.PlanInsert(Req(Flow, false, 2, IconInsertMode.NodeWithIcon, "aws:nope"));
        Assert.False(plan.Success);
        Assert.Equal(IconPackCatalogService.UnknownIconMessage, plan.Error);
    }

    // ------------------------------------------------------------ Architecture service

    [Fact]
    public void ArchitectureService_UsesFallbackIconAndDirective()
    {
        var result = Apply(Arch, Catalog.PlanInsert(Req(Arch, false, 3, IconInsertMode.ArchitectureService, "aws:rds")));
        Assert.Contains("    service rds1(database)[RDS]\n    %% @icon rds1 aws:rds", result);
    }

    [Fact]
    public void ArchitectureService_AvoidsExistingServiceIds()
    {
        var text = "architecture-beta\n    service lambda1(server)[Fn]\n";
        var result = Apply(text, Catalog.PlanInsert(Req(text, false, 2, IconInsertMode.ArchitectureService, label: "Worker")));
        Assert.Contains("service lambda2(server)[Worker]", result);
    }

    [Fact]
    public void ArchitectureService_RejectsBracketsInLabel()
    {
        var plan = Catalog.PlanInsert(Req(Arch, false, 3, IconInsertMode.ArchitectureService, label: "a]b"));
        Assert.False(plan.Success);
        Assert.Contains("brackets", plan.Error);
    }

    [Fact]
    public void ArchitectureService_InFlowchart_Fails()
    {
        var plan = Catalog.PlanInsert(Req(Flow, false, 2, IconInsertMode.ArchitectureService));
        Assert.False(plan.Success);
        Assert.Equal(IconPackCatalogService.NeedsArchitectureMessage, plan.Error);
    }

    [Fact]
    public void ArchitectureService_MarkdownOutsideFence_CreatesArchitectureFence()
    {
        var text = "Intro\n";
        var result = Apply(text, Catalog.PlanInsert(Req(text, true, 1, IconInsertMode.ArchitectureService, "gcp:cloud-storage")));
        Assert.Contains("```mermaid\narchitecture-beta\n    service cloud_storage1(disk)[Cloud Storage]\n    %% @icon cloud_storage1 gcp:cloud-storage\n```", result);
    }

    [Fact]
    public void ArchitectureService_InMarkdownArchitectureFence()
    {
        var text = "```mermaid\narchitecture-beta\n    service a(server)[A]\n```\n";
        var result = Apply(text, Catalog.PlanInsert(Req(text, true, 3, IconInsertMode.ArchitectureService, "system:cdn")));
        Assert.Contains("    service cdn1(internet)[CDN]\n    %% @icon cdn1 system:cdn\n```", result);
    }

    // ------------------------------------------------------------ Icon on node

    [Fact]
    public void IconOnNode_AppendsDirectiveAfterLastContentLine()
    {
        var plan = Catalog.PlanInsert(Req(Flow, false, 1, IconInsertMode.IconOnNode, "aws:s3", nodeId: "B", diagram: 0));
        Assert.Equal("flowchart TD\n    A[Start] --> B[End]\n    %% @icon B aws:s3\n", Apply(Flow, plan));
    }

    [Fact]
    public void IconOnNode_ReplacesExistingDirective()
    {
        var text = "flowchart TD\n    A --> B\n    %% @icon B aws:s3\n";
        var plan = Catalog.PlanInsert(Req(text, false, 1, IconInsertMode.IconOnNode, "aws:rds", nodeId: "B", diagram: 0));
        Assert.Equal("flowchart TD\n    A --> B\n    %% @icon B aws:rds\n", Apply(text, plan));
    }

    [Fact]
    public void IconOnNode_FindsDiagramFromCaretWhenIndexMissing()
    {
        var text = "```mermaid\nflowchart TD\n  A --> B\n```\n\n```mermaid\nflowchart LR\n  C --> D\n```\n";
        var plan = Catalog.PlanInsert(Req(text, true, 8, IconInsertMode.IconOnNode, "k8s:pod", nodeId: "D"));
        var result = Apply(text, plan);
        Assert.Contains("  C --> D\n  %% @icon D k8s:pod\n```", result);
    }

    [Fact]
    public void IconOnNode_WithoutSelectedNode_Fails()
    {
        var plan = Catalog.PlanInsert(Req(Flow, false, 1, IconInsertMode.IconOnNode, nodeId: null, diagram: 0));
        Assert.False(plan.Success);
        Assert.Equal(IconPackCatalogService.NeedsSelectedNodeMessage, plan.Error);
    }

    [Fact]
    public void IconOnNode_UnknownNode_Fails()
    {
        var plan = Catalog.PlanInsert(Req(Flow, false, 1, IconInsertMode.IconOnNode, nodeId: "Zed", diagram: 0));
        Assert.False(plan.Success);
        Assert.Contains("not in this diagram", plan.Error);
    }

    [Fact]
    public void IconOnNode_ArchitectureService()
    {
        var plan = Catalog.PlanInsert(Req(Arch, false, 1, IconInsertMode.IconOnNode, "aws:rds", nodeId: "db", diagram: 0));
        Assert.EndsWith("    service db(database)[Database] in api\n    %% @icon db aws:rds\n", Apply(Arch, plan));
    }

    // ------------------------------------------------------------ SetNodeIcon placement

    [Fact]
    public void SetNodeIcon_PlacesAfterLastStyleDirective()
    {
        var text = "flowchart TD\n    A --> B\n    classDef hot fill:#f00\n    class A hot\n    B --> C\n";
        var r = Catalog.SetNodeIcon(text, false, 0, "C", "system:cache");
        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal("flowchart TD\n    A --> B\n    classDef hot fill:#f00\n    class A hot\n    %% @icon C system:cache\n    B --> C\n", r.UpdatedSource);
        Assert.Equal(5, r.ModifiedLine);
        Assert.NotNull(r.Edit);
    }

    [Fact]
    public void SetNodeIcon_NeverInsideASubgraph()
    {
        var text = "flowchart TD\n    subgraph S\n        A --> B\n        style A fill:#fff\n    end\n";
        var r = Catalog.SetNodeIcon(text, false, 0, "B", "aws:ec2");
        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal("flowchart TD\n    subgraph S\n        A --> B\n        style A fill:#fff\n    end\n    %% @icon B aws:ec2\n", r.UpdatedSource);
    }

    [Fact]
    public void SetNodeIcon_BeforeClosingFence_AndKeepsCrlf()
    {
        var text = "```mermaid\r\ngraph LR\r\n  A --> B\r\n```\r\n";
        var r = Catalog.SetNodeIcon(text, true, 0, "A", "aws:iam");
        Assert.True(r.Success, r.ErrorMessage);
        Assert.Equal("```mermaid\r\ngraph LR\r\n  A --> B\r\n  %% @icon A aws:iam\r\n```\r\n", r.UpdatedSource);
    }

    [Fact]
    public void SetNodeIcon_NullIcon_RemovesAllDirectivesForTheNode()
    {
        var text = "flowchart TD\n    A --> B\n    %% @icon B aws:s3\n    %% @icon A aws:ec2\n    %% @icon B aws:rds\n";
        var r = Catalog.SetNodeIcon(text, false, 0, "B", null);
        Assert.True(r.Success);
        Assert.Equal("flowchart TD\n    A --> B\n    %% @icon A aws:ec2\n", r.UpdatedSource);
        var again = Catalog.SetNodeIcon(r.UpdatedSource, false, 0, "B", null);
        Assert.True(again.Success);
        Assert.Null(again.Edit);
    }

    [Theory]
    [InlineData(1, "aws:lambda", "changed")]
    [InlineData(-1, "aws:lambda", "changed")]
    [InlineData(0, "aws:../x", "Pick an icon")]
    [InlineData(0, "aws:unknown", "Pick an icon")]
    public void SetNodeIcon_InvalidInput_Fails(int index, string icon, string message)
    {
        var r = Catalog.SetNodeIcon(Flow, false, index, "A", icon);
        Assert.False(r.Success);
        Assert.Contains(message, r.ErrorMessage);
        Assert.Equal(Flow, r.UpdatedSource);
    }

    [Fact]
    public void SetNodeIcon_UnsupportedDiagram_Fails()
    {
        var r = Catalog.SetNodeIcon("sequenceDiagram\n  A->>B: x\n", false, 0, "A", "aws:lambda");
        Assert.False(r.Success);
        Assert.Equal(IconPackCatalogService.IconTargetUnsupportedMessage, r.ErrorMessage);
    }

    // ------------------------------------------------------------ Macros

    private static IconMacro Macro(string id) => Catalog.FindMacro(id)!;

    [Fact]
    public void PlanMacro_OutsideDiagram_InsertsFullDiagramWithValues()
    {
        var macro = Macro("aws:serverless-api");
        var values = new Dictionary<string, string> { ["api"] = "Public API", ["function"] = "Orders \"v2\"", ["table"] = "Orders" };
        var text = "# Notes\n";
        var result = Apply(text, Catalog.PlanMacro(text, true, 1, 1, macro, values));
        Assert.Contains("api[\"Public API\"] --> fn[\"Orders #quot;v2#quot;\"] --> table[(\"Orders\")]", result);
        Assert.Contains("%% @icon fn aws:lambda", result);
        Assert.Contains("```mermaid\nflowchart LR", result);
    }

    [Fact]
    public void PlanMacro_InsideFlowchart_InsertsBodyOnly()
    {
        var macro = Macro("gcp:cloud-run-service");
        var values = new Dictionary<string, string> { ["cdn"] = "CDN", ["service"] = "Svc", ["database"] = "DB" };
        var result = Apply(Flow, Catalog.PlanMacro(Flow, false, 2, 1, macro, values));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(result, "flowchart"));
        Assert.Contains("    cdn[\"CDN\"] --> svc[\"Svc\"] --> sql[(\"DB\")]", result);
    }

    [Fact]
    public void PlanMacro_MissingValue_Fails()
    {
        var plan = Catalog.PlanMacro(string.Empty, false, 1, 1, Macro("azure:web-app-with-db"), new Dictionary<string, string> { ["app"] = "A" });
        Assert.False(plan.Success);
        Assert.Contains("Fill in", plan.Error);
    }

    [Fact]
    public void PlanMacro_UnknownPlaceholderValue_Fails()
    {
        var macro = Macro("k8s:deployment-service-ingress");
        var values = macro.Placeholders.ToDictionary(p => p, p => "x");
        values["bogus"] = "y";
        var plan = Catalog.PlanMacro(string.Empty, false, 1, 1, macro, values);
        Assert.False(plan.Success);
        Assert.Contains("Unknown placeholder", plan.Error);
    }

    [Fact]
    public void PlanMacro_UndeclaredPlaceholderInTemplate_Fails()
    {
        var macro = new IconMacro("local-x", "m", "M", "", "flowchart", "flowchart TD\n    a[\"${label}\"] --> b[\"${other}\"]", new[] { "label" });
        var plan = Catalog.PlanMacro(string.Empty, false, 1, 1, macro, new Dictionary<string, string> { ["label"] = "L" });
        Assert.False(plan.Success);
        Assert.Contains("other", plan.Error);
    }

    [Fact]
    public void PlanMacro_InvalidValue_Fails()
    {
        var macro = Macro("system:three-tier-web");
        var values = macro.Placeholders.ToDictionary(p => p, p => "ok");
        values["app"] = "two\nlines";
        var plan = Catalog.PlanMacro(string.Empty, false, 1, 1, macro, values);
        Assert.False(plan.Success);
        Assert.Contains("app", plan.Error);
    }

    [Fact]
    public void PlanMacro_InWrongDiagramKind_Fails()
    {
        var macro = Macro("system:three-tier-web");
        var values = macro.Placeholders.ToDictionary(p => p, p => "ok");
        var plan = Catalog.PlanMacro(Arch, false, 2, 1, macro, values);
        Assert.False(plan.Success);
        Assert.Contains("flowchart", plan.Error);
    }
}
