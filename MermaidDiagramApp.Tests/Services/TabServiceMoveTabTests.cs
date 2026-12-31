using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Drag-and-drop tab reordering: <see cref="TabService.MoveTab(int, int)"/> and the drop-index
/// math in <see cref="TabStripNavigation.GetDropIndex"/>.
/// </summary>
public class TabServiceMoveTabTests
{
    private static readonly string Docs = Path.Combine(Path.GetTempPath(), "docs");

    /// <summary>Creates a service with tabs a.md, b.md, c.md, d.md (in that order).</summary>
    private static (TabService Service, TabState A, TabState B, TabState C, TabState D) CreateFourTabs()
    {
        var service = new TabService();
        var a = service.AddTab(Path.Combine(Docs, "a.md"), "# A", ContentType.Markdown);
        var b = service.AddTab(Path.Combine(Docs, "b.md"), "# B", ContentType.Markdown);
        var c = service.AddTab(Path.Combine(Docs, "c.mmd"), "graph TD", ContentType.Mermaid);
        var d = service.AddTab(string.Empty, string.Empty, ContentType.Unknown);
        return (service, a, b, c, d);
    }

    private static string Order(ITabService service) =>
        string.Join(",", service.Tabs.Select(t => t.FileName));

    [Fact]
    public void MoveTab_Forward_ShiftsTabsInBetweenLeft()
    {
        var (service, _, _, _, _) = CreateFourTabs();

        Assert.True(service.MoveTab(0, 2));

        Assert.Equal("b.md,c.mmd,a.md,Untitled", Order(service));
    }

    [Fact]
    public void MoveTab_Backward_ShiftsTabsInBetweenRight()
    {
        var (service, _, _, _, _) = CreateFourTabs();

        Assert.True(service.MoveTab(3, 1));

        Assert.Equal("a.md,Untitled,b.md,c.mmd", Order(service));
    }

    [Fact]
    public void MoveTab_ToStart()
    {
        var (service, _, _, _, _) = CreateFourTabs();

        Assert.True(service.MoveTab(2, 0));

        Assert.Equal("c.mmd,a.md,b.md,Untitled", Order(service));
    }

    [Fact]
    public void MoveTab_ToEnd()
    {
        var (service, _, _, _, _) = CreateFourTabs();

        Assert.True(service.MoveTab(0, 3));

        Assert.Equal("b.md,c.mmd,Untitled,a.md", Order(service));
    }

    [Fact]
    public void MoveTab_PreservesActiveTab_WhenMovingTheActiveTab()
    {
        var (service, _, b, _, _) = CreateFourTabs();
        service.SetActiveTab(b.Id);

        service.MoveTab(1, 3);

        Assert.Same(b, service.ActiveTab);
        Assert.Equal(3, service.Tabs.ToList().IndexOf(b));
    }

    [Fact]
    public void MoveTab_PreservesActiveTab_WhenMovingOtherTabs()
    {
        var (service, _, b, _, _) = CreateFourTabs();
        service.SetActiveTab(b.Id);

        service.MoveTab(0, 3);
        service.MoveTab(2, 0);

        Assert.Same(b, service.ActiveTab);
    }

    [Fact]
    public void MoveTab_DoesNotRaiseActiveTabChanged()
    {
        var (service, a, _, _, _) = CreateFourTabs();
        service.SetActiveTab(a.Id);
        var raised = 0;
        service.ActiveTabChanged += (_, _) => raised++;

        service.MoveTab(0, 2);

        Assert.Equal(0, raised);
    }

    [Fact]
    public void MoveTab_PreservesDirtyStateAndMetadata()
    {
        var (service, _, _, c, _) = CreateFourTabs();
        service.UpdateTabContent(c.Id, "graph LR\n  A-->B");
        service.MarkDirty(c.Id, true);
        service.UpdateScrollPosition(c.Id, 120.5, 7);

        service.MoveTab(2, 0);

        var moved = service.Tabs[0];
        Assert.Same(c, moved);
        Assert.Equal(c.Id, moved.Id);
        Assert.True(moved.IsDirty);
        Assert.Equal(Path.Combine(Docs, "c.mmd"), moved.FilePath);
        Assert.Equal("graph LR\n  A-->B", moved.EditorContent);
        Assert.Equal(ContentType.Mermaid, moved.ContentType);
        Assert.Equal(120.5, moved.ScrollTop);
        Assert.Equal(7, moved.ScrollLeft);
        Assert.False(service.Tabs[1].IsDirty);
    }

    [Fact]
    public void MoveTab_KeepsTabsFindableByFilePath()
    {
        var (service, a, _, _, _) = CreateFourTabs();

        service.MoveTab(0, 3);

        Assert.Same(a, service.FindTabByFilePath(Path.Combine(Docs, "A.MD")));
    }

    [Fact]
    public void MoveTab_SameIndex_IsNoOp()
    {
        var (service, _, _, _, _) = CreateFourTabs();
        var raised = 0;
        service.TabMoved += (_, _) => raised++;

        Assert.False(service.MoveTab(1, 1));

        Assert.Equal("a.md,b.md,c.mmd,Untitled", Order(service));
        Assert.Equal(0, raised);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(4, 0)]
    [InlineData(0, 4)]
    [InlineData(10, 10)]
    [InlineData(int.MinValue, int.MaxValue)]
    public void MoveTab_OutOfRange_ReturnsFalseAndLeavesOrder(int fromIndex, int toIndex)
    {
        var (service, _, _, _, _) = CreateFourTabs();
        var raised = 0;
        service.TabMoved += (_, _) => raised++;

        Assert.False(service.MoveTab(fromIndex, toIndex));

        Assert.Equal("a.md,b.md,c.mmd,Untitled", Order(service));
        Assert.Equal(0, raised);
    }

    [Fact]
    public void MoveTab_NoTabs_ReturnsFalse()
    {
        var service = new TabService();

        Assert.False(service.MoveTab(0, 0));
        Assert.False(service.MoveTab(Guid.NewGuid(), 0));
    }

    [Fact]
    public void MoveTab_RaisesTabMovedWithIndices()
    {
        var (service, _, b, _, _) = CreateFourTabs();
        var events = new List<TabMovedEventArgs>();
        service.TabMoved += (_, e) => events.Add(e);

        service.MoveTab(1, 3);

        var moved = Assert.Single(events);
        Assert.Same(b, moved.Tab);
        Assert.Equal(1, moved.OldIndex);
        Assert.Equal(3, moved.NewIndex);
    }

    [Fact]
    public void MoveTab_ById_MovesTab()
    {
        var (service, _, _, _, d) = CreateFourTabs();

        Assert.True(service.MoveTab(d.Id, 0));

        Assert.Equal("Untitled,a.md,b.md,c.mmd", Order(service));
    }

    [Fact]
    public void MoveTab_ById_UnknownTabOrSamePosition_ReturnsFalse()
    {
        var (service, _, b, _, _) = CreateFourTabs();

        Assert.False(service.MoveTab(Guid.NewGuid(), 0));
        Assert.False(service.MoveTab(b.Id, 1));
        Assert.False(service.MoveTab(b.Id, 4));
        Assert.Equal("a.md,b.md,c.mmd,Untitled", Order(service));
    }

    [Fact]
    public void MoveTab_ThenMoveBack_RestoresOriginalOrder()
    {
        for (var from = 0; from < 4; from++)
        {
            for (var to = 0; to < 4; to++)
            {
                if (from == to) continue;

                var (service, _, _, _, _) = CreateFourTabs();
                Assert.True(service.MoveTab(from, to));
                Assert.True(service.MoveTab(to, from));
                Assert.Equal("a.md,b.md,c.mmd,Untitled", Order(service));
            }
        }
    }

    [Fact]
    public void RemoveTab_AfterMove_SelectsNeighbourInNewOrder()
    {
        var (service, a, b, c, _) = CreateFourTabs();
        service.MoveTab(0, 2); // b, c, a, d
        service.SetActiveTab(a.Id);

        service.RemoveTab(a.Id);

        Assert.Equal("b.md,c.mmd,Untitled", Order(service));
        Assert.Equal("Untitled", service.ActiveTab?.FileName);
        Assert.NotSame(b, service.ActiveTab);
        Assert.NotSame(c, service.ActiveTab);
    }

    #region TabStripNavigation.GetDropIndex

    [Theory]
    [InlineData(0, 2, false, 1)] // before c: a lands between b and c
    [InlineData(0, 2, true, 2)]  // after c
    [InlineData(0, 3, true, 3)]  // after the last tab
    [InlineData(3, 0, false, 0)] // before the first tab
    [InlineData(3, 0, true, 1)]
    [InlineData(2, 1, false, 1)]
    public void GetDropIndex_ReturnsFinalIndex(int fromIndex, int targetIndex, bool insertAfter, int expected)
    {
        Assert.Equal(expected, TabStripNavigation.GetDropIndex(fromIndex, targetIndex, insertAfter, count: 4));
    }

    [Theory]
    [InlineData(1, 1, false)] // onto itself
    [InlineData(1, 1, true)]
    [InlineData(0, 1, false)] // before the next tab: already there
    [InlineData(2, 1, true)]  // after the previous tab: already there
    [InlineData(-1, 0, false)]
    [InlineData(0, 4, false)]
    public void GetDropIndex_NoMove_ReturnsMinusOne(int fromIndex, int targetIndex, bool insertAfter)
    {
        Assert.Equal(-1, TabStripNavigation.GetDropIndex(fromIndex, targetIndex, insertAfter, count: 4));
    }

    [Fact]
    public void GetDropIndex_FeedsMoveTab()
    {
        var (service, a, _, _, _) = CreateFourTabs();

        // Drag a.md over the right half of c.mmd
        var toIndex = TabStripNavigation.GetDropIndex(0, 2, insertAfter: true, service.Tabs.Count);

        Assert.True(service.MoveTab(0, toIndex));
        Assert.Equal("b.md,c.mmd,a.md,Untitled", Order(service));
        Assert.Same(a, service.Tabs[2]);
    }

    #endregion
}
