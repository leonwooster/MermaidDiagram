using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Conflict checks for the v1.5 shortcut catalog (§2 of the design spec).
/// </summary>
public sealed class ShortcutCatalogTests
{
    [Fact]
    public void WindowScope_HasNoDuplicateGestures()
    {
        Assert.Empty(ShortcutCatalog.FindWindowConflicts());
    }

    [Fact]
    public void F5Variants_AreThreeDistinctCommands()
    {
        var f5 = ShortcutCatalog.InScope(ShortcutScope.Window).Where(e => e.Key == "F5").ToList();

        // v2.0 adds Alt+F5 (Start Walkthrough, spec §2.1); the three v1.5 variants are unchanged
        Assert.Equal(4, f5.Count);
        Assert.Equal("View.StartWalkthrough", f5.Single(e => e.Modifiers == ShortcutModifiers.Alt).CommandId);
        Assert.Equal("View.PresentationMode", f5.Single(e => e.Modifiers == ShortcutModifiers.None).CommandId);
        Assert.Equal("View.RefreshPreview", f5.Single(e => e.Modifiers == ShortcutModifiers.Ctrl).CommandId);
        Assert.Equal("View.PresentFromCurrentSlide", f5.Single(e => e.Modifiers == ShortcutModifiers.Shift).CommandId);
    }

    [Fact]
    public void F11_IsFocusMode_AndCtrlF11_IsFullScreen()
    {
        Assert.Equal("F11", ShortcutCatalog.FindWindowShortcut("View.FocusMode")!.Gesture);
        Assert.Equal("Ctrl+F11", ShortcutCatalog.FindWindowShortcut("View.FullScreenPreview")!.Gesture);
    }

    [Fact]
    public void CtrlShiftD_IsReservedForThePageDebugPanel()
    {
        var entries = ShortcutCatalog.All.Where(e => e.Key == "D" && e.Modifiers == (ShortcutModifiers.Ctrl | ShortcutModifiers.Shift)).ToList();

        var entry = Assert.Single(entries);
        Assert.Equal(ShortcutScope.Page, entry.Scope);
    }

    [Fact]
    public void NewV150Bindings_ArePresent()
    {
        Assert.Equal("Ctrl+Shift+T", ShortcutCatalog.FindWindowShortcut("File.ReopenClosedTab")!.Gesture);
        Assert.Equal("Ctrl+\\", ShortcutCatalog.FindWindowShortcut("View.ToggleSplitCompare")!.Gesture);
        Assert.Equal("Ctrl+Shift+F", ShortcutCatalog.FindWindowShortcut("Edit.SearchInWorkspace")!.Gesture);
        Assert.Equal(3, ShortcutCatalog.InScope(ShortcutScope.SearchBox).Count(e => e.Modifiers == ShortcutModifiers.Alt));
    }

    [Fact]
    public void NoWindowShortcut_UsesCtrlAlt()
    {
        // AltGr = Ctrl+Alt on European layouts would swallow characters
        Assert.DoesNotContain(ShortcutCatalog.InScope(ShortcutScope.Window),
            e => e.Modifiers.HasFlag(ShortcutModifiers.Ctrl) && e.Modifiers.HasFlag(ShortcutModifiers.Alt));
    }

    [Fact]
    public void AltLetters_AreNotWindowShortcuts()
    {
        // v1.8 adds Alt+Left/Right/Up (drill navigation); Alt+letter stays reserved for the search
        // box toggles and menu access keys.
        Assert.DoesNotContain(ShortcutCatalog.InScope(ShortcutScope.Window),
            e => e.Modifiers == ShortcutModifiers.Alt && e.Key.Length == 1 && char.IsLetter(e.Key[0]));
    }

    [Fact]
    public void PresentationKeys_HaveNoDuplicates()
    {
        var duplicates = ShortcutCatalog.InScope(ShortcutScope.Presentation)
            .GroupBy(e => (e.Key, e.Modifiers))
            .Where(g => g.Count() > 1);
        Assert.Empty(duplicates);
    }

    [Fact]
    public void CommandIdsAreUniquePerScope()
    {
        // A command may have several keys only in the Presentation scope (→ ↓ PgDn Space Enter = Next)
        var duplicated = ShortcutCatalog.All
            .Where(e => e.Scope != ShortcutScope.Presentation && e.Scope != ShortcutScope.Window)
            .GroupBy(e => (e.Scope, e.CommandId))
            .Where(g => g.Count() > 1);
        Assert.Empty(duplicated);
        Assert.Empty(ShortcutCatalog.InScope(ShortcutScope.Window)
            .Where(e => e.CommandId != "View.EscapeChain")
            .GroupBy(e => e.CommandId)
            .Where(g => g.Count() > 1));
    }
}
