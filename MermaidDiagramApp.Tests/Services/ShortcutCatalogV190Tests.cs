using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.9 key bindings (§2.1, C1): Command Palette and Plugin Manager, no conflicts, older gestures unchanged.</summary>
public class ShortcutCatalogV190Tests
{
    [Theory]
    [InlineData("View.CommandPalette", "Ctrl+Shift+P")]
    [InlineData("Tools.PluginManager", "Ctrl+Shift+X")]
    public void NewGestures_AreDocumented(string commandId, string gesture)
    {
        var entry = ShortcutCatalog.FindWindowShortcut(commandId);
        Assert.NotNull(entry);
        Assert.Equal(gesture, entry!.Gesture);
        Assert.Equal(ShortcutScope.Window, entry.Scope);
    }

    [Fact]
    public void NoWindowConflicts() => Assert.Empty(ShortcutCatalog.FindWindowConflicts());

    [Theory]
    [InlineData("File.QuickOpen", "Ctrl+P")]
    [InlineData("View.StyleInspector", "Ctrl+Shift+L")]
    [InlineData("View.IconPacks", "Ctrl+Shift+K")]
    [InlineData("File.PublishSync", "Ctrl+Shift+U")]
    [InlineData("Tools.LanCoEdit", "Ctrl+Shift+H")]
    [InlineData("View.DrillBack", "Alt+Left")]
    [InlineData("Tools.AiCopilot", "Ctrl+Shift+A")]
    [InlineData("Edit.SearchInWorkspace", "Ctrl+Shift+F")]
    [InlineData("View.ToggleSidebar", "Ctrl+Shift+O")]
    public void OlderGestures_Unchanged(string commandId, string gesture) =>
        Assert.Equal(gesture, ShortcutCatalog.FindWindowShortcut(commandId)!.Gesture);

    [Theory]
    [InlineData("R")]
    [InlineData("Y")]
    [InlineData("Z")]
    [InlineData("I")]
    [InlineData("J")]
    [InlineData("D")]
    public void ReservedCtrlShiftKeys_StayUnboundInTheWindow(string key) =>
        Assert.DoesNotContain(ShortcutCatalog.InScope(ShortcutScope.Window), e =>
            e.Modifiers == (ShortcutModifiers.Ctrl | ShortcutModifiers.Shift) && string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void QuickOpen_AndCommandPalette_AreDistinctGestures()
    {
        var quickOpen = ShortcutCatalog.FindWindowShortcut("File.QuickOpen")!;
        var palette = ShortcutCatalog.FindWindowShortcut("View.CommandPalette")!;
        Assert.Equal(quickOpen.Key, palette.Key);
        Assert.NotEqual(quickOpen.Modifiers, palette.Modifiers);
    }

    [Fact]
    public void EachV190CommandAppearsOnce() =>
        Assert.All(new[] { "View.CommandPalette", "Tools.PluginManager" }, id => Assert.Single(ShortcutCatalog.All, e => e.CommandId == id));
}
