using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.7 shortcut additions (spec §2.1, conflicts C1–C3).</summary>
public class ShortcutCatalogV170Tests
{
    [Theory]
    [InlineData("Tools.AiCopilot", "Ctrl+Shift+A")]
    [InlineData("View.WorkspaceExplorer", "Ctrl+Shift+B")]
    [InlineData("Tools.ModernDiagramStudio", "Ctrl+Shift+N")]
    [InlineData("Tools.GitDiagramHistory", "Ctrl+Shift+G")]
    [InlineData("View.CanvasEdit", "Ctrl+Shift+M")]
    [InlineData("File.ExportPdf", "Ctrl+Shift+E")]
    public void WindowGestures_AreAssigned(string commandId, string gesture)
    {
        var entry = ShortcutCatalog.FindWindowShortcut(commandId);
        Assert.NotNull(entry);
        Assert.Equal(gesture, entry!.Gesture);
    }

    [Fact]
    public void NoWindowConflicts()
    {
        Assert.Empty(ShortcutCatalog.FindWindowConflicts());
    }

    [Theory]
    [InlineData("E", "File.ExportPdf")]
    [InlineData("M", "View.CanvasEdit")]
    [InlineData("D", "Preview.DebugPanel")]
    public void TakenGestures_KeepTheirOwners(string key, string commandId)
    {
        var owners = ShortcutCatalog.All
            .Where(e => e.Key == key && e.Modifiers == (ShortcutModifiers.Ctrl | ShortcutModifiers.Shift))
            .Select(e => e.CommandId)
            .ToList();
        Assert.Equal(new[] { commandId }, owners);
    }

    [Fact]
    public void DevToolsGestures_AreNotUsed()
    {
        // Ctrl+Shift+I / J open DevTools in the preview (AreDevToolsEnabled = true)
        Assert.DoesNotContain(ShortcutCatalog.All,
            e => (e.Key == "I" || e.Key == "J") && e.Modifiers == (ShortcutModifiers.Ctrl | ShortcutModifiers.Shift));
    }

    [Fact]
    public void AiPanelScope_HasRunAndCancel()
    {
        var panel = ShortcutCatalog.InScope(ShortcutScope.AiPanel);
        Assert.Contains(panel, e => e.CommandId == "AiCopilot.Run" && e.Gesture == "Ctrl+Enter");
        Assert.Contains(panel, e => e.CommandId == "AiCopilot.Cancel" && e.Gesture == "Escape");
        Assert.Equal(2, panel.Count);
    }

    [Fact]
    public void AiPanelEntries_AreNotWindowScoped()
    {
        Assert.Null(ShortcutCatalog.FindWindowShortcut("AiCopilot.Run"));
        Assert.Null(ShortcutCatalog.FindWindowShortcut("AiCopilot.Cancel"));
    }
}
