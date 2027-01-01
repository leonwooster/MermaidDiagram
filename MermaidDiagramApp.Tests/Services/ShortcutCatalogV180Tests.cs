using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.8 key bindings (§2.1, C1): new gestures, no window conflicts, v1.7 gestures unchanged.</summary>
public class ShortcutCatalogV180Tests
{
    [Theory]
    [InlineData("View.StyleInspector", "Ctrl+Shift+L")]
    [InlineData("View.IconPacks", "Ctrl+Shift+K")]
    [InlineData("File.PublishSync", "Ctrl+Shift+U")]
    [InlineData("Tools.LanCoEdit", "Ctrl+Shift+H")]
    [InlineData("View.DrillBack", "Alt+Left")]
    [InlineData("View.DrillForward", "Alt+Right")]
    [InlineData("View.DrillUp", "Alt+Up")]
    public void NewGestures_AreDocumented(string commandId, string gesture)
    {
        var entry = ShortcutCatalog.FindWindowShortcut(commandId);
        Assert.NotNull(entry);
        Assert.Equal(gesture, entry!.Gesture);
    }

    [Theory]
    [InlineData("Tools.AiCopilot", "Ctrl+Shift+A")]
    [InlineData("View.WorkspaceExplorer", "Ctrl+Shift+B")]
    [InlineData("Tools.ModernDiagramStudio", "Ctrl+Shift+N")]
    [InlineData("View.CanvasEdit", "Ctrl+Shift+M")]
    [InlineData("Tools.GitDiagramHistory", "Ctrl+Shift+G")]
    [InlineData("File.ExportPdf", "Ctrl+Shift+E")]
    [InlineData("File.ReopenClosedTab", "Ctrl+Shift+T")]
    public void V170Gestures_Unchanged(string commandId, string gesture) =>
        Assert.Equal(gesture, ShortcutCatalog.FindWindowShortcut(commandId)!.Gesture);

    [Fact]
    public void NoWindowConflicts() => Assert.Empty(ShortcutCatalog.FindWindowConflicts());

    [Theory]
    [InlineData("R")]
    [InlineData("Y")]
    [InlineData("Z")]
    public void ReservedCtrlShiftKeys_StayUnbound(string key) =>
        Assert.DoesNotContain(ShortcutCatalog.All, e => e.Scope == ShortcutScope.Window
            && e.Modifiers == (ShortcutModifiers.Ctrl | ShortcutModifiers.Shift)
            && string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void DrillKeys_UseAltOnly()
    {
        foreach (var id in new[] { "View.DrillBack", "View.DrillForward", "View.DrillUp" })
        {
            Assert.Equal(ShortcutModifiers.Alt, ShortcutCatalog.FindWindowShortcut(id)!.Modifiers);
        }
    }

    [Fact]
    public void NoAltDown_Binding() =>
        Assert.DoesNotContain(ShortcutCatalog.All, e => e.Modifiers == ShortcutModifiers.Alt && e.Key is "Down" or "ArrowDown");

    [Fact]
    public void SearchBoxAltEntries_StillThree() =>
        Assert.Equal(3, ShortcutCatalog.InScope(ShortcutScope.SearchBox).Count(e => e.Modifiers == ShortcutModifiers.Alt));
}
