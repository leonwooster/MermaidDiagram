using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>Modifier keys of a catalogued shortcut.</summary>
    [Flags]
    public enum ShortcutModifiers
    {
        None = 0,
        Ctrl = 1,
        Shift = 2,
        Alt = 4
    }

    /// <summary>Where a shortcut is active.</summary>
    public enum ShortcutScope
    {
        /// <summary>Anywhere in the window (editor, preview via forwarding, sidebar).</summary>
        Window,

        /// <summary>Handled only inside the preview page (never forwarded to the host).</summary>
        Page,

        /// <summary>Only while Presentation Mode is running.</summary>
        Presentation,

        /// <summary>Only in the sidebar search query box.</summary>
        SearchBox,

        /// <summary>Only inside the Diagram Inspector popover.</summary>
        InspectorPopover,

        /// <summary>Only in sidebar result lists.</summary>
        SidebarList,

        /// <summary>TextControlBox built-ins.</summary>
        Editor,

        /// <summary>Only inside the AI Copilot panel (v1.7).</summary>
        AiPanel
    }

    /// <summary>One key binding: key name (<c>"F5"</c>, <c>"T"</c>, <c>"Backslash"</c>, …), modifiers, command and scope.</summary>
    public sealed record ShortcutEntry(string Key, ShortcutModifiers Modifiers, string CommandId, ShortcutScope Scope)
    {
        /// <summary>Display text such as "Ctrl+Shift+T".</summary>
        public string Gesture =>
            string.Concat(
                Modifiers.HasFlag(ShortcutModifiers.Ctrl) ? "Ctrl+" : string.Empty,
                Modifiers.HasFlag(ShortcutModifiers.Shift) ? "Shift+" : string.Empty,
                Modifiers.HasFlag(ShortcutModifiers.Alt) ? "Alt+" : string.Empty,
                Key == "Backslash" ? "\\" : Key);
    }

    /// <summary>
    /// Documentation of every key binding (v1.5 §2.1/§2.2, extended in v1.7 §2.1 of the design spec) plus the
    /// conflict check in its tests. Dispatch stays in the window's <c>TryHandle*</c> chain; this
    /// list is not used to route keys.
    /// </summary>
    public static class ShortcutCatalog
    {
        public static IReadOnlyList<ShortcutEntry> All { get; } = new[]
        {
            // Edit
            W("F", ShortcutModifiers.Ctrl, "Edit.Find"),
            W("H", ShortcutModifiers.Ctrl, "Edit.Replace"),
            W("F3", ShortcutModifiers.None, "Edit.FindNext"),
            W("F3", ShortcutModifiers.Shift, "Edit.FindPrevious"),
            W("C", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "Edit.CopyAsImage"),
            W("F7", ShortcutModifiers.None, "Tools.CheckMermaidSyntax"),
            W("K", ShortcutModifiers.Ctrl, "Edit.InsertSnippet"),
            W("F", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "Edit.SearchInWorkspace"),

            // View
            W("F8", ShortcutModifiers.None, "View.CyclePanelLayout"),
            W("O", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "View.ToggleSidebar"),
            W("F11", ShortcutModifiers.Ctrl, "View.FullScreenPreview"),
            W("F5", ShortcutModifiers.Ctrl, "View.RefreshPreview"),
            W("F11", ShortcutModifiers.None, "View.FocusMode"),
            W("F5", ShortcutModifiers.None, "View.PresentationMode"),
            W("F5", ShortcutModifiers.Shift, "View.PresentFromCurrentSlide"),
            W("Backslash", ShortcutModifiers.Ctrl, "View.ToggleSplitCompare"),
            W("=", ShortcutModifiers.Ctrl, "View.ZoomIn"),
            W("-", ShortcutModifiers.Ctrl, "View.ZoomOut"),
            W("0", ShortcutModifiers.Ctrl, "View.ZoomReset"),
            W("Escape", ShortcutModifiers.None, "View.EscapeChain"),

            // File / tabs
            W("P", ShortcutModifiers.Ctrl, "File.QuickOpen"),
            W("E", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "File.ExportPdf"),
            W("T", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "File.ReopenClosedTab"),
            W("Tab", ShortcutModifiers.Ctrl, "Tabs.Next"),
            W("Tab", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "Tabs.Previous"),

            // Tools / view (v1.6 entries documented in v1.7, plus the v1.7 commands)
            W("G", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "Tools.GitDiagramHistory"),
            W("M", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "View.CanvasEdit"),
            W("A", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "Tools.AiCopilot"),
            W("B", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "View.WorkspaceExplorer"),
            W("N", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "Tools.ModernDiagramStudio"),

            // v1.8: Tool Drawer, publish, co-edit and sub-diagram drill navigation (§2.1)
            W("L", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "View.StyleInspector"),
            W("K", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "View.IconPacks"),
            W("U", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "File.PublishSync"),
            W("H", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "Tools.LanCoEdit"),
            W("Left", ShortcutModifiers.Alt, "View.DrillBack"),
            W("Right", ShortcutModifiers.Alt, "View.DrillForward"),
            W("Up", ShortcutModifiers.Alt, "View.DrillUp"),

            // v1.9: Command Palette and Plugin Manager (§2.1, C1). Plugins can't register shortcuts.
            W("P", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "View.CommandPalette"),
            W("X", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "Tools.PluginManager"),

            // v2.0: walkthrough (C15; Alt+F5 is the only new window gesture)
            W("F5", ShortcutModifiers.Alt, "View.StartWalkthrough"),

            // v2.1: linter, workspace links and the Insights Dock (C24: Shift+F7, Alt+F7, Ctrl+Shift+Q)
            W("F7", ShortcutModifiers.Shift, "Tools.LintDiagram"),
            W("F7", ShortcutModifiers.Alt, "Tools.CheckWorkspaceLinks"),
            W("Q", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "View.InsightsDock"),

            // Page-only
            new ShortcutEntry("D", ShortcutModifiers.Ctrl | ShortcutModifiers.Shift, "Preview.DebugPanel", ShortcutScope.Page),
            // v2.1 visual diff view (page-local while the diff has focus)
            new ShortcutEntry("S", ShortcutModifiers.None, "Diff.SideBySide", ShortcutScope.Page),
            new ShortcutEntry("O", ShortcutModifiers.None, "Diff.Overlay", ShortcutScope.Page),
            new ShortcutEntry("F", ShortcutModifiers.None, "Diff.Fit", ShortcutScope.Page),
            new ShortcutEntry("0", ShortcutModifiers.None, "Diff.Reset", ShortcutScope.Page),

            // Presentation (page-local, with a window fallback while presenting)
            P("ArrowRight", ShortcutModifiers.None, "Presentation.Next"),
            P("ArrowDown", ShortcutModifiers.None, "Presentation.Next"),
            P("PageDown", ShortcutModifiers.None, "Presentation.Next"),
            P("Space", ShortcutModifiers.None, "Presentation.Next"),
            P("Enter", ShortcutModifiers.None, "Presentation.Next"),
            P("ArrowLeft", ShortcutModifiers.None, "Presentation.Previous"),
            P("ArrowUp", ShortcutModifiers.None, "Presentation.Previous"),
            P("PageUp", ShortcutModifiers.None, "Presentation.Previous"),
            P("Space", ShortcutModifiers.Shift, "Presentation.Previous"),
            P("Backspace", ShortcutModifiers.None, "Presentation.Previous"),
            P("Home", ShortcutModifiers.None, "Presentation.First"),
            P("End", ShortcutModifiers.None, "Presentation.Last"),
            P("Escape", ShortcutModifiers.None, "Presentation.Exit"),
            P("N", ShortcutModifiers.None, "Presentation.ToggleNotes"),
            P("F", ShortcutModifiers.None, "Presentation.FitDiagram"),

            // Search box
            new ShortcutEntry("C", ShortcutModifiers.Alt, "Search.ToggleMatchCase", ShortcutScope.SearchBox),
            new ShortcutEntry("W", ShortcutModifiers.Alt, "Search.ToggleWholeWord", ShortcutScope.SearchBox),
            new ShortcutEntry("R", ShortcutModifiers.Alt, "Search.ToggleRegex", ShortcutScope.SearchBox),
            new ShortcutEntry("Enter", ShortcutModifiers.None, "Search.RunOrNext", ShortcutScope.SearchBox),
            new ShortcutEntry("Escape", ShortcutModifiers.None, "Search.ClearOrReturn", ShortcutScope.SearchBox),

            // Inspector popover
            new ShortcutEntry("Enter", ShortcutModifiers.None, "Inspector.Apply", ShortcutScope.InspectorPopover),
            new ShortcutEntry("Escape", ShortcutModifiers.None, "Inspector.Close", ShortcutScope.InspectorPopover),

            // Sidebar lists
            new ShortcutEntry("ArrowUp", ShortcutModifiers.None, "Sidebar.PreviousResult", ShortcutScope.SidebarList),
            new ShortcutEntry("ArrowDown", ShortcutModifiers.None, "Sidebar.NextResult", ShortcutScope.SidebarList),
            new ShortcutEntry("Enter", ShortcutModifiers.None, "Sidebar.OpenResult", ShortcutScope.SidebarList),

            // Editor built-ins
            new ShortcutEntry("Z", ShortcutModifiers.Ctrl, "Editor.Undo", ShortcutScope.Editor),
            new ShortcutEntry("Y", ShortcutModifiers.Ctrl, "Editor.Redo", ShortcutScope.Editor),
            new ShortcutEntry("X", ShortcutModifiers.Ctrl, "Editor.Cut", ShortcutScope.Editor),
            new ShortcutEntry("C", ShortcutModifiers.Ctrl, "Editor.Copy", ShortcutScope.Editor),
            new ShortcutEntry("V", ShortcutModifiers.Ctrl, "Editor.Paste", ShortcutScope.Editor),
            new ShortcutEntry("A", ShortcutModifiers.Ctrl, "Editor.SelectAll", ShortcutScope.Editor),
            new ShortcutEntry("Tab", ShortcutModifiers.None, "Editor.Indent", ShortcutScope.Editor),

            // AI Copilot panel
            new ShortcutEntry("Enter", ShortcutModifiers.Ctrl, "AiCopilot.Run", ShortcutScope.AiPanel),
            new ShortcutEntry("Escape", ShortcutModifiers.None, "AiCopilot.Cancel", ShortcutScope.AiPanel)
        };

        /// <summary>Entries active in <paramref name="scope"/>.</summary>
        public static IReadOnlyList<ShortcutEntry> InScope(ShortcutScope scope) => All.Where(e => e.Scope == scope).ToList();

        /// <summary>Window-scope entries for a command (null when none).</summary>
        public static ShortcutEntry? FindWindowShortcut(string commandId) =>
            All.FirstOrDefault(e => e.Scope == ShortcutScope.Window && string.Equals(e.CommandId, commandId, StringComparison.Ordinal));

        /// <summary>Window-scope gestures bound to more than one entry (should be empty).</summary>
        public static IReadOnlyList<string> FindWindowConflicts() =>
            All.Where(e => e.Scope == ShortcutScope.Window)
                .GroupBy(e => (Key: e.Key.ToUpperInvariant(), e.Modifiers))
                .Where(g => g.Count() > 1)
                .Select(g => g.First().Gesture)
                .ToList();

        private static ShortcutEntry W(string key, ShortcutModifiers modifiers, string commandId) =>
            new(key, modifiers, commandId, ShortcutScope.Window);

        private static ShortcutEntry P(string key, ShortcutModifiers modifiers, string commandId) =>
            new(key, modifiers, commandId, ShortcutScope.Presentation);
    }
}
