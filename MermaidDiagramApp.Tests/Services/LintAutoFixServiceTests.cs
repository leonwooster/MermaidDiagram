using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class LintAutoFixServiceTests
{
    private sealed record Doc(string Text, string[] Lines, DiagramBlock Block, LintDiagramResult Result, bool Markdown);

    private static Doc Load(string text, LintEffectiveConfig? cfg = null, bool md = false, int index = 0)
    {
        var doc = new LintEngine().LintDocument(md ? "d.md" : "d.mmd", text, md, cfg ?? LintEffectiveConfig.Default);
        var blocks = MermaidElementLocator.EnumerateBlocks(text, md);
        return new Doc(text, MarkdownFenceScanner.SplitLines(text), blocks[index], doc.Diagrams[index], md);
    }

    private static string Fix(string text, string fixId, LintEffectiveConfig? cfg = null, bool md = false)
    {
        var d = Load(text, cfg, md);
        Assert.True(LintAutoFixService.TryPlan(d.Lines, d.Block, d.Result, fixId, cfg ?? LintEffectiveConfig.Default, out var plan, out var error), error);
        Assert.True(MermaidSourceEditService.TryApply(text, plan!.Edit, out var updated));
        return updated;
    }

    /// <summary>Applies twice; the second run must be a no-op (idempotence).</summary>
    private static string FixTwice(string text, string fixId, LintEffectiveConfig? cfg = null)
    {
        var once = Fix(text, fixId, cfg);
        var d = Load(once, cfg);
        if (LintAutoFixService.TryPlan(d.Lines, d.Block, d.Result, fixId, cfg ?? LintEffectiveConfig.Default, out var plan, out var error))
        {
            Assert.True(MermaidSourceEditService.TryApply(once, plan!.Edit, out var twice));
            Assert.Equal(once, twice);
        }
        else
        {
            Assert.Equal(LintAutoFixService.NothingToFixMessage, error);
        }

        return once;
    }

    [Fact]
    public void AddDirection_AppendsTD_KeepingKeywordAndComment()
    {
        Assert.Equal("flowchart TD\n  A --> B", FixTwice("flowchart\n  A --> B", LintAutoFixService.AddDirection));
        Assert.Equal("graph TD %% main\n  A --> B", FixTwice("graph %% main\n  A --> B", LintAutoFixService.AddDirection));
        var lr = LintEffectiveConfig.Default with { DefaultDirection = "LR" };
        Assert.Equal("flowchart LR\n  A --> B", Fix("flowchart\n  A --> B", LintAutoFixService.AddDirection, lr));
    }

    [Fact]
    public void AddDirection_InMarkdown_PreservesCrlf()
    {
        const string md = "# T\r\n\r\n```mermaid\r\nflowchart\r\n  A --> B\r\n```\r\n";
        var fixedText = Fix(md, LintAutoFixService.AddDirection, md: true);
        Assert.Equal("# T\r\n\r\n```mermaid\r\nflowchart TD\r\n  A --> B\r\n```\r\n", fixedText);
    }

    [Fact]
    public void RemoveOrphans_Flowchart()
    {
        const string text = "flowchart TD\n  A --> B\n  C[Lonely]\n  D & E\n  E --> A\n  style C fill:#f00\n  class C,A hot\n  click D \"https://x.example\"";
        var result = FixTwice(text, LintAutoFixService.RemoveOrphans);
        Assert.Equal("flowchart TD\n  A --> B\n  E\n  E --> A\n  class A hot", result);
    }

    [Fact]
    public void RemoveOrphans_StatementsSharingALine()
    {
        Assert.Equal("flowchart TD\n  A --> B;", Fix("flowchart TD\n  A --> B; C", LintAutoFixService.RemoveOrphans));
        Assert.Equal("flowchart TD\n  A --> B", Fix("flowchart TD\n  C; A --> B", LintAutoFixService.RemoveOrphans));
    }

    [Fact]
    public void RemoveOrphans_Sequence_State_Class_Er()
    {
        Assert.Equal("sequenceDiagram\n  participant A\n  participant B\n  A->>B: hi",
            FixTwice("sequenceDiagram\n  participant A\n  participant B\n  participant C\n  A->>B: hi", LintAutoFixService.RemoveOrphans));
        Assert.Equal("stateDiagram-v2\n  [*] --> A",
            FixTwice("stateDiagram-v2\n  [*] --> A\n  state \"Other\" as B\n  B : more", LintAutoFixService.RemoveOrphans));
        Assert.Equal("classDiagram\n  A --> B", FixTwice("classDiagram\n  A --> B\n  class C", LintAutoFixService.RemoveOrphans));
        Assert.Equal("erDiagram\n  A ||--o{ B : has", FixTwice("erDiagram\n  A ||--o{ B : has\n  C", LintAutoFixService.RemoveOrphans));
    }

    [Fact]
    public void RemoveOrphans_KeepsClassesWithMembers()
    {
        var d = Load("classDiagram\n  A --> B\n  class C {\n    +x int\n  }");
        Assert.False(LintAutoFixService.TryPlan(d.Lines, d.Block, d.Result, LintAutoFixService.RemoveOrphans, LintEffectiveConfig.Default, out _, out var error));
        Assert.Equal(LintAutoFixService.NothingToFixMessage, error);
    }

    [Fact]
    public void DedupeLabels_NumbersLaterDuplicates()
    {
        var result = FixTwice("flowchart TD\n  A[Pay] --> B[Pay]\n  B --> C[pay]", LintAutoFixService.DedupeLabels);
        Assert.Equal("flowchart TD\n  A[Pay] --> B[\"Pay (2)\"]\n  B --> C[\"Pay (3)\"]", result);
    }

    [Fact]
    public void AnnotateDenseSubgraph_InsertsTheCommentOnce()
    {
        var text = "flowchart TD\n  subgraph Big\n" + string.Join("\n", Enumerable.Range(1, 13).Select(i => $"    N{i}")) + "\n  end\n  X --> N1";
        var result = FixTwice(text, LintAutoFixService.AnnotateDenseSubgraph);
        var lines = result.Split('\n');
        Assert.Equal("    %% mermaidlint ARCH004: subgraph Big has 13 nodes (max 12); consider splitting", lines[2]);
        Assert.Equal(text.Split('\n').Length + 1, lines.Length);
    }

    [Fact]
    public void SplitDenseSubgraph_PartitionsIntoNestedParts_AndVerifiesMembership()
    {
        var text = "flowchart TD\n  subgraph Big[Big group]\n" + string.Join("\n", Enumerable.Range(1, 13).Select(i => $"    N{i}")) + "\n    N1 --> N2\n  end\n  X --> N1";
        var result = FixTwice(text, LintAutoFixService.SplitDenseSubgraph);
        Assert.Contains("    subgraph Big_part1 [\"Big group (1/2)\"]", result);
        Assert.Contains("    subgraph Big_part2 [\"Big group (2/2)\"]", result);
        var lint = new LintEngine().LintDocument("d.mmd", result, false, LintEffectiveConfig.Default);
        Assert.DoesNotContain(lint.Diagrams[0].Issues, i => i.RuleId == "ARCH004");
        var block = MermaidElementLocator.EnumerateBlocks(result, false)[0];
        var lines = MarkdownFenceScanner.SplitLines(result);
        var ctx = LintContextBuilder.Build(block, lines, LintEffectiveConfig.Default)!;
        Assert.Equal("Big_part1", ctx.Node("N1")!.ParentId);
        Assert.Equal("Big_part1", ctx.Node("N2")!.ParentId);
        Assert.Equal("Big_part2", ctx.Node("N13")!.ParentId);
        Assert.Null(ctx.Node("X")!.ParentId);
    }

    [Fact]
    public void SplitDenseSubgraph_IsNotSafe_AndRefusedWithNestedSubgraphs()
    {
        Assert.False(LintAutoFixService.IsSafe(LintAutoFixService.SplitDenseSubgraph));
        Assert.False(LintAutoFixService.IsSafe(LintAutoFixService.NormalizeIdCasing));
        var text = "flowchart TD\n  subgraph Big\n" + string.Join("\n", Enumerable.Range(1, 13).Select(i => $"    N{i}")) + "\n    subgraph Inner\n      Q\n    end\n  end";
        var d = Load(text);
        Assert.DoesNotContain(LintAutoFixService.SplitDenseSubgraph, LintAutoFixService.AvailableFixes(d.Result));
        Assert.Contains(LintAutoFixService.AnnotateDenseSubgraph, LintAutoFixService.AvailableFixes(d.Result));
    }

    [Fact]
    public void NormalizeIdCasing_RenamesEverywhere_ButNotLabels()
    {
        const string text = "flowchart TD\n  userService --> orderService\n  orderService --> payService\n  payService --> cart_items[cart_items label]\n  style cart_items fill:#fff\n  click cart_items \"https://x.example\"\n  %% @link cart_items -> cart.md \"Cart\"";
        var result = FixTwice(text, LintAutoFixService.NormalizeIdCasing);
        Assert.Equal("flowchart TD\n  userService --> orderService\n  orderService --> payService\n  payService --> cartItems[cart_items label]\n  style cartItems fill:#fff\n  click cartItems \"https://x.example\"\n  %% @link cartItems -> cart.md \"Cart\"", result);
    }

    [Fact]
    public void NormalizeIdCasing_CollisionsGetASuffix()
    {
        const string text = "flowchart TD\n  userService --> cartItems\n  cartItems --> payService\n  payService --> cart_items";
        var result = Fix(text, LintAutoFixService.NormalizeIdCasing);
        Assert.Contains("payService --> cartItems_2", result);
    }

    [Fact]
    public void NormalizeIdCasing_GenericIdsFromLabels_WithStyle006()
    {
        var cfg = LintRulesTests.Enable("STYLE006", LintSeverity.Info);
        var result = Fix("flowchart TD\n  A[Payment service] --> B[Orders]", LintAutoFixService.NormalizeIdCasing, cfg);
        Assert.Equal("flowchart TD\n  paymentService[Payment service] --> orders[Orders]", result);
    }

    [Fact]
    public void NormalizeIdCasing_State()
    {
        const string text = "stateDiagram-v2\n  [*] --> idleState\n  idleState --> busyState : go\n  busyState --> done_state\n  done_state : finished";
        var result = Fix(text, LintAutoFixService.NormalizeIdCasing);
        Assert.Equal("stateDiagram-v2\n  [*] --> idleState\n  idleState --> busyState : go\n  busyState --> doneState\n  doneState : finished", result);
    }

    [Fact]
    public void StaleResult_IsRefused()
    {
        var d = Load("flowchart TD\n  A --> B\n  C");
        var changed = MarkdownFenceScanner.SplitLines("flowchart TD\n  A --> B\n  D");
        Assert.False(LintAutoFixService.TryPlan(changed, d.Block, d.Result, LintAutoFixService.RemoveOrphans, LintEffectiveConfig.Default, out _, out var error));
        Assert.Equal(LintAutoFixService.StaleMessage, error);
    }

    [Fact]
    public void StaleDocument_FailsToApply()
    {
        var d = Load("flowchart\n  A --> B");
        Assert.True(LintAutoFixService.TryPlan(d.Lines, d.Block, d.Result, LintAutoFixService.AddDirection, LintEffectiveConfig.Default, out var plan, out _));
        Assert.False(MermaidSourceEditService.TryApply("graph\n  A --> B", plan!.Edit, out _));
    }

    [Fact]
    public void ParserWarnings_BlockFixes()
    {
        var d = Load("flowchart\n  subgraph G\n    A --> B\n  C");
        Assert.False(LintAutoFixService.TryPlan(d.Lines, d.Block, d.Result, LintAutoFixService.AddDirection, LintEffectiveConfig.Default, out _, out var error));
        Assert.Equal(LintAutoFixService.ParserWarningMessage, error);
    }

    [Fact]
    public void UnknownFix_AndNothingToFix()
    {
        var d = Load("flowchart TD\n  A --> B");
        Assert.False(LintAutoFixService.TryPlan(d.Lines, d.Block, d.Result, "rewrite-everything", LintEffectiveConfig.Default, out _, out var e1));
        Assert.Equal(LintAutoFixService.UnknownFixMessage, e1);
        Assert.False(LintAutoFixService.TryPlan(d.Lines, d.Block, d.Result, LintAutoFixService.AddDirection, LintEffectiveConfig.Default, out _, out var e2));
        Assert.Equal(LintAutoFixService.NothingToFixMessage, e2);
    }

    [Fact]
    public void Plan_HasPreviewTitleAndFingerprints()
    {
        var d = Load("flowchart\n  A --> B");
        Assert.True(LintAutoFixService.TryPlan(d.Lines, d.Block, d.Result, LintAutoFixService.AddDirection, LintEffectiveConfig.Default, out var plan, out _));
        Assert.Equal("Add a direction", plan!.Title);
        Assert.True(plan.IsSafe);
        Assert.Contains("-flowchart", plan.PreviewUnifiedDiff);
        Assert.Contains("+flowchart TD", plan.PreviewUnifiedDiff);
        Assert.Equal(d.Result.Issues.Where(i => i.RuleId == "STYLE004").Select(i => i.Fingerprint), plan.ResolvedIssueFingerprints);
        Assert.Equal(new[] { "flowchart" }, plan.Edit.ExpectedOldLines);
    }

    [Fact]
    public void AvailableFixes_AreInCanonicalOrder()
    {
        var d = Load("flowchart\n  A[Pay] --> B[Pay]\n  C");
        Assert.Equal(new[] { LintAutoFixService.AddDirection, LintAutoFixService.RemoveOrphans, LintAutoFixService.DedupeLabels }, LintAutoFixService.AvailableFixes(d.Result));
    }

    [Fact]
    public void FixAllSafe_ComposesOneEdit_AcrossDiagrams()
    {
        const string md = "# Doc\n\n```mermaid\nflowchart\n  A[Pay] --> B[Pay]\n  C\n```\n\nmiddle\n\n```mermaid\ngraph\n  X --> Y\n```\n";
        var doc = new LintEngine().LintDocument("d.md", md, true, LintEffectiveConfig.Default);
        var blocks = MermaidElementLocator.EnumerateBlocks(md, true);
        Assert.True(LintAutoFixService.TryPlanAllSafe(MarkdownFenceScanner.SplitLines(md), blocks, doc.Diagrams, LintEffectiveConfig.Default, out var plan, out var error), error);
        Assert.True(MermaidSourceEditService.TryApply(md, plan!.Edit, out var updated));
        Assert.Equal("# Doc\n\n```mermaid\nflowchart TD\n  A[Pay] --> B[\"Pay (2)\"]\n```\n\nmiddle\n\n```mermaid\ngraph TD\n  X --> Y\n```\n", updated);
        Assert.Equal(LintAutoFixService.AllSafeFixId, plan.FixId);
        Assert.Equal(4, plan.ResolvedIssueFingerprints.Count);

        var again = new LintEngine().LintDocument("d.md", updated, true, LintEffectiveConfig.Default);
        Assert.False(LintAutoFixService.TryPlanAllSafe(MarkdownFenceScanner.SplitLines(updated), MermaidElementLocator.EnumerateBlocks(updated, true), again.Diagrams,
            LintEffectiveConfig.Default, out _, out var e2));
        Assert.Equal(LintAutoFixService.NothingToFixMessage, e2);
    }

    [Fact]
    public void FixAllSafe_NeverAppliesUnsafeFixes()
    {
        const string text = "flowchart TD\n  userService --> orderService\n  orderService --> payService\n  payService --> cart_items";
        var doc = new LintEngine().LintDocument("d.mmd", text, false, LintEffectiveConfig.Default);
        Assert.False(LintAutoFixService.TryPlanAllSafe(MarkdownFenceScanner.SplitLines(text), MermaidElementLocator.EnumerateBlocks(text, false), doc.Diagrams,
            LintEffectiveConfig.Default, out _, out var error));
        Assert.Equal(LintAutoFixService.NothingToFixMessage, error);
    }
}
