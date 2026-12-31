using MermaidDiagramApp.Services;
using Microsoft.UI.Windowing;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Focus / Presentation Mode (F11): the layout captured on entry, idempotent enter/exit, exact
/// restoration on exit, and when Esc may leave the mode.
/// </summary>
public class FocusModeControllerTests
{
    private static FocusModeLayout Layout(
        AppWindowPresenterKind presenter = AppWindowPresenterKind.Overlapped,
        bool menu = true,
        bool toolbar = true,
        bool tabs = true,
        bool sidebar = false,
        PanelLayoutMode panel = PanelLayoutMode.Split,
        bool status = true) =>
        new(presenter, menu, toolbar, tabs, sidebar, panel, status);

    [Fact]
    public void StartsInactive()
    {
        var controller = new FocusModeController();

        Assert.False(controller.IsActive);
        Assert.Null(controller.PriorLayout);
    }

    [Fact]
    public void Enter_CapturesPriorLayout_AndReturnsFocusedLayout()
    {
        var controller = new FocusModeController();
        var prior = Layout(sidebar: true, panel: PanelLayoutMode.EditorOnly);

        var applied = controller.Enter(prior);

        Assert.True(controller.IsActive);
        Assert.Same(prior, controller.PriorLayout);
        Assert.Equal(FocusModeLayout.Focused, applied);
    }

    [Fact]
    public void FocusedLayout_IsFullScreenPreviewWithoutChrome()
    {
        var focused = FocusModeLayout.Focused;

        Assert.Equal(AppWindowPresenterKind.FullScreen, focused.PresenterKind);
        Assert.False(focused.IsMenuBarVisible);
        Assert.False(focused.IsToolbarVisible);
        Assert.False(focused.IsTabStripVisible);
        Assert.False(focused.IsSidebarOpen);
        Assert.False(focused.IsStatusBarVisible);
        Assert.Equal(PanelLayoutMode.PreviewOnly, focused.PanelMode);
    }

    [Fact]
    public void Enter_Twice_KeepsTheFirstCapturedLayout()
    {
        var controller = new FocusModeController();
        var original = Layout(panel: PanelLayoutMode.Split, sidebar: true);

        controller.Enter(original);
        var second = controller.Enter(FocusModeLayout.Focused);

        Assert.Null(second);
        Assert.Same(original, controller.PriorLayout);
    }

    [Theory]
    [InlineData(PanelLayoutMode.Split, true)]
    [InlineData(PanelLayoutMode.EditorOnly, false)]
    [InlineData(PanelLayoutMode.PreviewOnly, true)]
    public void Exit_RestoresExactPriorLayout(PanelLayoutMode panel, bool sidebar)
    {
        var controller = new FocusModeController();
        var prior = Layout(AppWindowPresenterKind.Overlapped, menu: true, toolbar: true, tabs: true, sidebar: sidebar, panel: panel, status: true);
        controller.Enter(prior);

        var restored = controller.Exit();

        Assert.Equal(prior, restored);
        Assert.False(controller.IsActive);
        Assert.Null(controller.PriorLayout);
    }

    [Fact]
    public void Exit_RestoresHiddenChromeAsHidden()
    {
        // Chrome the user had hidden before (e.g. the menu bar in Ctrl+F11 preview) must stay hidden
        var controller = new FocusModeController();
        var prior = Layout(menu: false, toolbar: true, tabs: false, status: false);
        controller.Enter(prior);

        var restored = controller.Exit()!;

        Assert.False(restored.IsMenuBarVisible);
        Assert.True(restored.IsToolbarVisible);
        Assert.False(restored.IsTabStripVisible);
        Assert.False(restored.IsStatusBarVisible);
    }

    [Fact]
    public void Exit_WhenInactive_DoesNothing()
    {
        var controller = new FocusModeController();

        Assert.Null(controller.Exit());
        controller.Enter(Layout());
        controller.Exit();
        Assert.Null(controller.Exit());
        Assert.False(controller.IsActive);
    }

    [Fact]
    public void Toggle_EntersThenExits_CapturingLazily()
    {
        var controller = new FocusModeController();
        var captures = 0;
        var prior = Layout(panel: PanelLayoutMode.EditorOnly);

        var entered = controller.Toggle(() => { captures++; return prior; });
        var exited = controller.Toggle(() => { captures++; return FocusModeLayout.Focused; });

        Assert.Equal(FocusModeLayout.Focused, entered);
        Assert.Equal(prior, exited);
        Assert.Equal(1, captures); // exiting never re-captures (that would save the focused layout)
    }

    [Fact]
    public void RepeatedCycles_AlwaysRestoreTheLatestPriorLayout()
    {
        var controller = new FocusModeController();

        controller.Enter(Layout(panel: PanelLayoutMode.Split));
        Assert.Equal(PanelLayoutMode.Split, controller.Exit()!.PanelMode);

        controller.Enter(Layout(panel: PanelLayoutMode.EditorOnly, sidebar: true));
        var second = controller.Exit()!;
        Assert.Equal(PanelLayoutMode.EditorOnly, second.PanelMode);
        Assert.True(second.IsSidebarOpen);
    }

    [Fact]
    public void ActiveChanged_RaisedOnRealTransitionsOnly()
    {
        var controller = new FocusModeController();
        var events = new List<bool>();
        controller.ActiveChanged += (_, active) => events.Add(active);

        controller.Enter(Layout());
        controller.Enter(Layout());
        controller.Exit();
        controller.Exit();

        Assert.Equal(new[] { true, false }, events);
    }

    [Fact]
    public void Enter_RequiresLayout()
    {
        Assert.Throws<ArgumentNullException>(() => new FocusModeController().Enter(null!));
        Assert.Throws<ArgumentNullException>(() => new FocusModeController().Toggle(null!));
    }

    // ---------- Esc ----------

    [Fact]
    public void Escape_ExitsOnlyWhenActive_AndNothingElseIsOpen()
    {
        var controller = new FocusModeController();
        Assert.False(controller.ShouldExitOnEscape(isModalOpen: false, isFindBarOpen: false));

        controller.Enter(Layout());

        Assert.True(controller.ShouldExitOnEscape(isModalOpen: false, isFindBarOpen: false));
        Assert.False(controller.ShouldExitOnEscape(isModalOpen: true, isFindBarOpen: false));
        Assert.False(controller.ShouldExitOnEscape(isModalOpen: false, isFindBarOpen: true));
        Assert.False(controller.ShouldExitOnEscape(isModalOpen: true, isFindBarOpen: true));
    }

    [Fact]
    public void Escape_CheckDoesNotChangeState()
    {
        var controller = new FocusModeController();
        controller.Enter(Layout());

        controller.ShouldExitOnEscape(false, false);

        Assert.True(controller.IsActive);
    }

    // ---------- Presenter ----------

    [Theory]
    [InlineData(AppWindowPresenterKind.Overlapped, AppWindowPresenterKind.Overlapped)]
    [InlineData(AppWindowPresenterKind.Default, AppWindowPresenterKind.Overlapped)]
    [InlineData(AppWindowPresenterKind.FullScreen, AppWindowPresenterKind.FullScreen)]
    [InlineData(AppWindowPresenterKind.CompactOverlay, AppWindowPresenterKind.CompactOverlay)]
    public void GetRestorePresenter_MapsPriorPresenter(AppWindowPresenterKind prior, AppWindowPresenterKind expected)
    {
        Assert.Equal(expected, FocusModeController.GetRestorePresenter(Layout(presenter: prior)));
    }

    [Fact]
    public void EnterHint_MentionsHowToExit()
    {
        Assert.Contains("F11", FocusModeController.EnterHint);
        Assert.Contains("Esc", FocusModeController.EnterHint);
    }
}
