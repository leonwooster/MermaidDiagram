using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// <see cref="SubDiagramNavigationStack"/>: push / pop / jump, back and forward histories with their
/// caps, A→B→A cycle = jump back, self link = SameDiagram, the 12-level limit, CloneForChild and
/// ToMarkdown. Paths go through <see cref="N"/> so the rules hold on Windows too.
/// </summary>
public class SubDiagramNavigationStackTests
{
    private static string N(string path) => Path.GetFullPath(path);

    private static BreadcrumbItem Item(string name, int diagram = 0, string folder = "/ws") =>
        new(name.ToUpperInvariant(), N(folder + "/" + name + ".mmd"), name, diagram, 99);

    private static SubDiagramNavigationStack Rooted(params string[] names)
    {
        var stack = new SubDiagramNavigationStack(StringComparison.Ordinal);
        stack.Reset(Item(names[0]));
        foreach (var name in names.Skip(1)) Assert.Equal(DrillPushOutcome.Pushed, stack.Push(Item(name)));
        return stack;
    }

    private static string Trail(SubDiagramNavigationStack stack) => string.Join(">", stack.Items.Select(i => i.SourceNodeId));

    #region basics

    [Fact]
    public void New_IsEmpty()
    {
        var stack = new SubDiagramNavigationStack();
        Assert.Empty(stack.Items);
        Assert.Null(stack.Current);
        Assert.False(stack.IsActive);
        Assert.False(stack.CanBack);
        Assert.False(stack.CanForward);
        Assert.False(stack.CanUp);
    }

    [Fact]
    public void Reset_SetsRootAtDepthZero_AndClearsHistory()
    {
        var stack = Rooted("a", "b");
        stack.Back();
        stack.Reset(Item("r"));
        Assert.Equal("r", Trail(stack));
        Assert.Equal(0, stack.Current!.Depth);
        Assert.False(stack.CanBack);
        Assert.False(stack.CanForward);
        Assert.False(stack.IsActive);
    }

    [Fact]
    public void Push_OnEmptyStack_BecomesRoot()
    {
        var stack = new SubDiagramNavigationStack();
        Assert.Equal(DrillPushOutcome.Pushed, stack.Push(Item("a")));
        Assert.Equal("a", Trail(stack));
        Assert.False(stack.CanBack);
    }

    [Fact]
    public void Push_AppendsWithDepthEqualToIndex()
    {
        var stack = Rooted("a", "b", "c");
        Assert.Equal(new[] { 0, 1, 2 }, stack.Items.Select(i => i.Depth));
        Assert.Equal("c", stack.Current!.SourceNodeId);
        Assert.True(stack.IsActive);
        Assert.True(stack.CanUp);
        Assert.True(stack.CanBack);
        Assert.False(stack.CanForward);
    }

    [Fact]
    public void Push_SameDiagram_IsNoChange()
    {
        var stack = Rooted("a", "b");
        var back = stack.BackCount;
        Assert.Equal(DrillPushOutcome.SameDiagram, stack.Push(Item("b")));
        Assert.Equal("a>b", Trail(stack));
        Assert.Equal(back, stack.BackCount);
    }

    [Fact]
    public void Push_SameFile_OtherDiagram_IsPushed()
    {
        var stack = Rooted("a");
        Assert.Equal(DrillPushOutcome.Pushed, stack.Push(Item("a", diagram: 1)));
        Assert.Equal(2, stack.Items.Count);
    }

    [Fact]
    public void Push_SameNameOtherFolder_IsPushed()
    {
        var stack = Rooted("a");
        Assert.Equal(DrillPushOutcome.Pushed, stack.Push(Item("a", folder: "/ws/other")));
    }

    [Fact]
    public void Push_UnnormalizedPath_MatchesSameDiagram()
    {
        var stack = Rooted("a", "b");
        var same = new BreadcrumbItem("B", "/ws/sub/../b.mmd", "b", 0, 0);
        Assert.Equal(DrillPushOutcome.SameDiagram, stack.Push(same));
    }

    [Fact]
    public void Push_CaseDiffers_DependsOnComparison()
    {
        var ordinal = Rooted("a", "b");
        Assert.Equal(DrillPushOutcome.Pushed, ordinal.Push(new BreadcrumbItem("B", N("/ws/B.mmd"), "B", 0, 0)));

        var ignoreCase = new SubDiagramNavigationStack(StringComparison.OrdinalIgnoreCase);
        ignoreCase.Reset(Item("a"));
        ignoreCase.Push(Item("b"));
        Assert.Equal(DrillPushOutcome.SameDiagram, ignoreCase.Push(new BreadcrumbItem("B", N("/ws/B.mmd"), "B", 0, 0)));
    }

    [Fact]
    public void DefaultComparison_FollowsOs()
    {
        var stack = new SubDiagramNavigationStack();
        stack.Reset(Item("a"));
        stack.Push(Item("b"));
        var outcome = stack.Push(new BreadcrumbItem("B", N("/ws/B.mmd"), "B", 0, 0));
        Assert.Equal(OperatingSystem.IsWindows() ? DrillPushOutcome.SameDiagram : DrillPushOutcome.Pushed, outcome);
    }

    #endregion

    #region cycles and depth

    [Fact]
    public void Cycle_ABA_JumpsBackToA()
    {
        var stack = Rooted("a", "b");
        Assert.Equal(DrillPushOutcome.JumpedBackToAncestor, stack.Push(Item("a")));
        Assert.Equal("a", Trail(stack));
        Assert.Equal("A", stack.Current!.Title);
    }

    [Fact]
    public void Cycle_ToMiddleAncestor_TruncatesAfterIt()
    {
        var stack = Rooted("a", "b", "c", "d");
        Assert.Equal(DrillPushOutcome.JumpedBackToAncestor, stack.Push(Item("b")));
        Assert.Equal("a>b", Trail(stack));
        Assert.Equal(1, stack.Current!.Depth);
    }

    [Fact]
    public void Cycle_RecordsHistory_SoBackRestoresLongTrail()
    {
        var stack = Rooted("a", "b", "c");
        stack.Push(Item("a"));
        Assert.True(stack.Back());
        Assert.Equal("a>b>c", Trail(stack));
    }

    [Fact]
    public void RepeatedCycles_NeverGrow()
    {
        var stack = Rooted("a");
        for (var i = 0; i < 100; i++)
        {
            stack.Push(Item("b"));
            stack.Push(Item("a"));
        }
        Assert.Single(stack.Items);
    }

    [Fact]
    public void DepthLimit_IsTwelve()
    {
        var names = Enumerable.Range(0, SubDiagramNavigationService.MaxDepth).Select(i => "n" + i).ToArray();
        var stack = Rooted(names);
        Assert.Equal(12, stack.Items.Count);
        var back = stack.BackCount;
        Assert.Equal(DrillPushOutcome.DepthLimitReached, stack.Push(Item("overflow")));
        Assert.Equal(12, stack.Items.Count);
        Assert.Equal(back, stack.BackCount);
        Assert.Equal(11, stack.Current!.Depth);
    }

    [Fact]
    public void DepthLimit_StillAllowsJumpBack()
    {
        var names = Enumerable.Range(0, SubDiagramNavigationService.MaxDepth).Select(i => "n" + i).ToArray();
        var stack = Rooted(names);
        Assert.Equal(DrillPushOutcome.JumpedBackToAncestor, stack.Push(Item("n3")));
        Assert.Equal(4, stack.Items.Count);
    }

    #endregion

    #region PopTo / Up

    [Theory]
    [InlineData(0, "a")]
    [InlineData(1, "a>b")]
    [InlineData(2, "a>b>c")]
    public void PopTo_TruncatesTrail(int index, string expected)
    {
        var stack = Rooted("a", "b", "c", "d");
        Assert.True(stack.PopTo(index));
        Assert.Equal(expected, Trail(stack));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(100)]
    public void PopTo_OutOfRangeOrCurrent_IsFalse(int index)
    {
        var stack = Rooted("a", "b", "c", "d");
        var back = stack.BackCount;
        Assert.False(stack.PopTo(index));
        Assert.Equal("a>b>c>d", Trail(stack));
        Assert.Equal(back, stack.BackCount);
    }

    [Fact]
    public void Up_GoesToParent_AndFalseAtRoot()
    {
        var stack = Rooted("a", "b", "c");
        Assert.True(stack.Up());
        Assert.Equal("a>b", Trail(stack));
        Assert.True(stack.Up());
        Assert.Equal("a", Trail(stack));
        Assert.False(stack.CanUp);
        Assert.False(stack.Up());
    }

    #endregion

    #region Back / Forward

    [Fact]
    public void Back_RestoresPreviousTrail_ThenForwardRedoes()
    {
        var stack = Rooted("a", "b", "c");
        Assert.True(stack.Back());
        Assert.Equal("a>b", Trail(stack));
        Assert.True(stack.CanForward);
        Assert.True(stack.Back());
        Assert.Equal("a", Trail(stack));
        Assert.False(stack.CanBack);
        Assert.False(stack.Back());
        Assert.True(stack.Forward());
        Assert.Equal("a>b", Trail(stack));
        Assert.True(stack.Forward());
        Assert.Equal("a>b>c", Trail(stack));
        Assert.False(stack.Forward());
    }

    [Fact]
    public void Back_AfterPopTo_RestoresDeepTrail()
    {
        var stack = Rooted("a", "b", "c");
        stack.PopTo(0);
        Assert.True(stack.Back());
        Assert.Equal("a>b>c", Trail(stack));
    }

    [Fact]
    public void NewPush_ClearsForwardHistory()
    {
        var stack = Rooted("a", "b", "c");
        stack.Back();
        Assert.True(stack.CanForward);
        stack.Push(Item("x"));
        Assert.False(stack.CanForward);
        Assert.Equal("a>b>x", Trail(stack));
    }

    [Fact]
    public void SameDiagramPush_KeepsForwardHistory()
    {
        var stack = Rooted("a", "b");
        stack.Back();
        stack.Push(Item("a"));
        Assert.True(stack.CanForward);
    }

    [Fact]
    public void BackHistory_IsCappedAtFifty()
    {
        var stack = Rooted("a");
        for (var i = 0; i < 80; i++)
        {
            stack.Push(Item("b"));
            stack.Up();
        }
        Assert.Equal(SubDiagramNavigationService.MaxHistory, stack.BackCount);
        var steps = 0;
        while (stack.Back()) steps++;
        Assert.Equal(50, steps);
    }

    [Fact]
    public void ForwardHistory_IsCappedAtFifty()
    {
        var stack = Rooted("a");
        for (var i = 0; i < 60; i++)
        {
            stack.Push(Item("b"));
            stack.Up();
        }
        while (stack.Back()) { }
        Assert.Equal(SubDiagramNavigationService.MaxHistory, stack.ForwardCount);
    }

    [Fact]
    public void Back_KeepsDepthsConsistent()
    {
        var stack = Rooted("a", "b", "c");
        stack.Back();
        Assert.Equal(new[] { 0, 1 }, stack.Items.Select(i => i.Depth));
    }

    #endregion

    #region Clone and Markdown

    [Fact]
    public void CloneForChild_CopiesTrailAndHistory()
    {
        var stack = Rooted("a", "b", "c");
        stack.Back();
        var clone = stack.CloneForChild();
        Assert.Equal(Trail(stack), Trail(clone));
        Assert.Equal(stack.BackCount, clone.BackCount);
        Assert.Equal(stack.ForwardCount, clone.ForwardCount);
        Assert.True(clone.Forward());
        Assert.Equal("a>b>c", Trail(clone));
    }

    [Fact]
    public void CloneForChild_IsIndependent()
    {
        var stack = Rooted("a", "b");
        var clone = stack.CloneForChild();
        clone.Push(Item("c"));
        clone.Back();
        clone.Back();
        Assert.Equal("a>b", Trail(stack));
        Assert.Equal(1, stack.BackCount);
        stack.Push(Item("z"));
        Assert.Equal("a", Trail(clone));
    }

    [Fact]
    public void CloneForChild_KeepsComparison()
    {
        var stack = new SubDiagramNavigationStack(StringComparison.OrdinalIgnoreCase);
        stack.Reset(Item("a"));
        var clone = stack.CloneForChild();
        Assert.Equal(DrillPushOutcome.SameDiagram, clone.Push(new BreadcrumbItem("A", N("/ws/A.mmd"), "A", 0, 0)));
    }

    [Fact]
    public void ToMarkdown_LinksRelativeToCurrentFolder()
    {
        var stack = new SubDiagramNavigationStack(StringComparison.Ordinal);
        stack.Reset(new BreadcrumbItem("System Overview", N("/ws/system.mmd"), null, 0, 0));
        stack.Push(new BreadcrumbItem("Payments Service", N("/ws/system/payments service.mmd"), "Pay", 0, 0));
        stack.Push(new BreadcrumbItem("Ledger Flow", N("/ws/docs/ledger.md"), "Ledger", 1, 0));
        Assert.Equal(
            "[System Overview](../system.mmd) › [Payments Service](../system/payments%20service.mmd) › [Ledger Flow](ledger.md#diagram-2)",
            stack.ToMarkdown());
    }

    [Fact]
    public void ToMarkdown_ExplicitBaseFolder_AndEscapedTitles()
    {
        var stack = new SubDiagramNavigationStack(StringComparison.Ordinal);
        stack.Reset(new BreadcrumbItem("A [x]", N("/ws/a.mmd"), null, 0, 0));
        stack.Push(new BreadcrumbItem("B_c", N("/ws/sub/b.mmd"), "B", 0, 0));
        Assert.Equal("[A \\[x\\]](a.mmd) › [B\\_c](sub/b.mmd)", stack.ToMarkdown(N("/ws")));
    }

    [Fact]
    public void ToMarkdown_Empty_IsEmptyString()
    {
        Assert.Equal(string.Empty, new SubDiagramNavigationStack().ToMarkdown());
    }

    [Fact]
    public void ToMarkdown_UsesSlashesOnEveryOs()
    {
        var stack = Rooted("a");
        stack.Push(Item("deep", folder: "/ws/x/y"));
        var markdown = stack.ToMarkdown(N("/ws"));
        Assert.Contains("(x/y/deep.mmd)", markdown);
        Assert.DoesNotContain("\\", markdown.Replace("\\[", "").Replace("\\]", ""));
    }

    [Fact]
    public void NullArguments_Throw()
    {
        var stack = new SubDiagramNavigationStack();
        Assert.Throws<ArgumentNullException>(() => stack.Reset(null!));
        Assert.Throws<ArgumentNullException>(() => stack.Push(null!));
    }

    #endregion
}
