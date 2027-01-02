using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services;

/// <summary>
/// One palette command. <see cref="IsAvailable"/> null = always available; when it returns false the command is listed
/// disabled with <see cref="UnavailableReason"/> (never hidden). Plugin commands use the namespaced id
/// <c>pluginId/commandId</c> and the title "&lt;Plugin name&gt;: &lt;title&gt;".
/// </summary>
public sealed record PaletteCommand(string Id, string Title, string Category, string? ShortcutText = null, Func<bool>? IsAvailable = null, string? UnavailableReason = null)
{
    public bool IsPlugin { get; init; }
    public string? PluginId { get; init; }

    /// <summary>The text that is fuzzy-matched: "&lt;category&gt;: &lt;title&gt;" (title alone without a category).</summary>
    public string SearchText => string.IsNullOrEmpty(Category) ? Title : Category + ": " + Title;
}

/// <summary>A ranked palette row. Disabled rows carry the reason shown in the status text.</summary>
public sealed record PaletteMatch(PaletteCommand Command, int Score, bool IsEnabled, string? DisabledReason, bool IsRecent);

/// <summary>A curated built-in palette entry (spec §2.3); <c>MainWindow.CommandPalette.cs</c> maps ids to click handlers.</summary>
public sealed record BuiltInPaletteEntry(string Id, string Title, string Category, bool StandaloneOnly = false)
{
    /// <summary>v2.0: reason shown when the window's availability check returns false (null = the default reason).</summary>
    public string? UnavailableReason { get; init; }
}

/// <summary>
/// Pure Command Palette model (spec §4.4, C2): built-ins registered by the window, plugin commands from the registry,
/// fuzzy search with <see cref="WorkspaceIndexService.FuzzyScore"/> over "&lt;category&gt;: &lt;title&gt;" (ties by title),
/// recently used first on an empty query (<c>CommandPalette.Recent</c>, ≤ 8 ids). Never throws on bad input.
/// </summary>
public sealed class CommandPaletteService
{
    public const int DefaultMaxResults = 50;
    public const string DefaultUnavailableReason = "Not available right now.";

    private readonly PluginSettingsService? _settings;
    private readonly List<PaletteCommand> _builtIns = new();
    private List<PaletteCommand> _pluginCommands = new();
    private List<string> _recent;

    public CommandPaletteService()
        : this(new PluginSettingsService())
    {
    }

    /// <summary>Null settings keep recents in memory only (tests).</summary>
    public CommandPaletteService(PluginSettingsService? settings)
    {
        _settings = settings;
        _recent = (settings?.LoadCommandPaletteRecent() ?? Array.Empty<string>()).ToList();
    }

    /// <summary>All commands: built-ins in registration order, then plugin commands.</summary>
    public IReadOnlyList<PaletteCommand> Commands => _builtIns.Concat(_pluginCommands).ToList();

    public IReadOnlyList<PaletteCommand> PluginCommands => _pluginCommands;

    /// <summary>Recently used ids, most recent first.</summary>
    public IReadOnlyList<string> RecentIds => _recent;

    /// <summary>Adds or replaces (same id) a built-in command.</summary>
    public void Register(PaletteCommand command)
    {
        if (command == null || string.IsNullOrWhiteSpace(command.Id)) return;
        var index = _builtIns.FindIndex(c => c.Id == command.Id);
        if (index >= 0) _builtIns[index] = command;
        else _builtIns.Add(command);
    }

    public bool Unregister(string id) => _builtIns.RemoveAll(c => c.Id == id) > 0;

    /// <summary>Replaces every plugin command (called on each registry change). Duplicate ids keep the first.</summary>
    public void SetPluginCommands(IEnumerable<PaletteCommand>? commands)
    {
        var list = new List<PaletteCommand>();
        var ids = new HashSet<string>(_builtIns.Select(b => b.Id), StringComparer.Ordinal);
        foreach (var command in commands ?? Array.Empty<PaletteCommand>())
        {
            if (command == null || string.IsNullOrWhiteSpace(command.Id) || !ids.Add(command.Id)) continue;
            list.Add(command.IsPlugin ? command : command with { IsPlugin = true });
        }
        _pluginCommands = list;
    }

    /// <summary>Builds palette commands from registry commands (title "&lt;Plugin name&gt;: &lt;title&gt;", category = the command's category or "Plugins").</summary>
    public static IReadOnlyList<PaletteCommand> FromRegistry(IEnumerable<RegisteredCommand> commands, Func<RegisteredCommand, bool>? isAvailable = null, string? unavailableReason = null)
    {
        var list = new List<PaletteCommand>();
        foreach (var c in commands ?? Array.Empty<RegisteredCommand>())
        {
            var captured = c;
            list.Add(new PaletteCommand(c.Key, c.PaletteTitle, string.IsNullOrWhiteSpace(c.Contribution.Category) ? "Plugins" : c.Contribution.Category!, null,
                isAvailable == null ? null : () => isAvailable(captured),
                unavailableReason ?? (c.Contribution.When == Models.PluginCommandWhen.BridgeActive ? "Open the diagram in draw.io first." : "Open a document with a diagram first."))
            {
                IsPlugin = true,
                PluginId = c.PluginId,
            });
        }
        return list;
    }

    public PaletteCommand? Find(string? id) => id == null ? null : Commands.FirstOrDefault(c => c.Id == id);

    /// <summary>
    /// Ranks commands. Empty query: recently used (in recency order) then everything by category/title.
    /// Otherwise fuzzy score over <see cref="PaletteCommand.SearchText"/> (title matches weigh more), ties by title.
    /// Unavailable commands stay in the list, disabled, with their reason.
    /// </summary>
    public IReadOnlyList<PaletteMatch> Search(string? query, int max = DefaultMaxResults)
    {
        if (max <= 0) return Array.Empty<PaletteMatch>();
        var all = Commands;
        var q = (query ?? string.Empty).Trim();
        if (q.StartsWith(">", StringComparison.Ordinal)) q = q.Substring(1).TrimStart();

        var results = new List<PaletteMatch>();
        if (q.Length == 0)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in _recent)
            {
                var command = all.FirstOrDefault(c => c.Id == id);
                if (command == null || !used.Add(id)) continue;
                results.Add(ToMatch(command, 0, isRecent: true));
            }
            foreach (var command in all.Where(c => !used.Contains(c.Id))
                         .OrderBy(c => c.Category, StringComparer.CurrentCultureIgnoreCase)
                         .ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase)
                         .ThenBy(c => c.Id, StringComparer.Ordinal))
            {
                results.Add(ToMatch(command, 0, isRecent: false));
            }
            return results.Take(max).ToList();
        }

        foreach (var command in all)
        {
            var fullScore = WorkspaceIndexService.FuzzyScore(q, command.SearchText);
            var titleScore = WorkspaceIndexService.FuzzyScore(q, command.Title);
            if (fullScore == null && titleScore == null) continue;
            var score = System.Math.Max(fullScore ?? int.MinValue, titleScore.HasValue ? titleScore.Value + 10 : int.MinValue);
            if (_recent.Contains(command.Id, StringComparer.Ordinal)) score += 3;
            results.Add(ToMatch(command, score, _recent.Contains(command.Id, StringComparer.Ordinal)));
        }
        return results
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Command.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(m => m.Command.Id, StringComparer.Ordinal)
            .Take(max)
            .ToList();
    }

    /// <summary>Whether a command can run now, with the reason when it can't.</summary>
    public static bool CanRun(PaletteCommand command, out string? reason)
    {
        bool available;
        try
        {
            available = command.IsAvailable?.Invoke() ?? true;
        }
        catch (Exception)
        {
            available = false;
        }
        reason = available ? null : command.UnavailableReason ?? DefaultUnavailableReason;
        return available;
    }

    /// <summary>Moves an id to the front of the recents (≤ 8) and persists it. Unknown ids are still recorded (plugin commands may return).</summary>
    public void RecordUsed(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _recent = PluginSettingsService.NormalizeRecent(new[] { id }.Concat(_recent)).ToList();
        _settings?.SaveCommandPaletteRecent(_recent);
    }

    public void ClearRecent()
    {
        _recent = new List<string>();
        _settings?.SaveCommandPaletteRecent(_recent);
    }

    private static PaletteMatch ToMatch(PaletteCommand command, int score, bool isRecent)
    {
        var enabled = CanRun(command, out var reason);
        return new PaletteMatch(command, score, enabled, reason, isRecent);
    }

    #region Built-in catalog

    /// <summary>Window shortcuts that are kept out of the palette as noise (spec §2.3).</summary>
    public static IReadOnlyList<string> ExcludedShortcutCommands { get; } = new[]
    {
        "View.EscapeChain", "Tabs.Next", "Tabs.Previous", "View.ZoomIn", "View.ZoomOut", "View.ZoomReset", "Edit.FindNext", "Edit.FindPrevious",
        "View.CommandPalette", "Tools.PluginManager",
    };

    /// <summary>Palette ids whose shortcut text comes from another catalog command.</summary>
    public static IReadOnlyDictionary<string, string> ShortcutAliases { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Plugins.Manage"] = "Tools.PluginManager",
    };

    /// <summary>
    /// The curated built-in list (spec §2.3): every window shortcut except <see cref="ExcludedShortcutCommands"/>, plus
    /// menu-only commands. Dynamic <c>File.Import.*</c> entries are added at runtime from enabled importers.
    /// </summary>
    public static IReadOnlyList<BuiltInPaletteEntry> BuiltInCatalog { get; } = new[]
    {
        // Shortcut commands
        new BuiltInPaletteEntry("Edit.Find", "Find…", "Edit"),
        new BuiltInPaletteEntry("Edit.Replace", "Replace…", "Edit"),
        new BuiltInPaletteEntry("Edit.CopyAsImage", "Copy Diagram Image (High-DPI)", "Edit"),
        new BuiltInPaletteEntry("Tools.CheckMermaidSyntax", "Check & Fix Mermaid Syntax", "Tools"),
        new BuiltInPaletteEntry("Edit.InsertSnippet", "Insert Snippet…", "Edit"),
        new BuiltInPaletteEntry("Edit.SearchInWorkspace", "Search in Workspace…", "Edit"),
        new BuiltInPaletteEntry("View.CyclePanelLayout", "Cycle Panel Layout", "View"),
        new BuiltInPaletteEntry("View.ToggleSidebar", "Toggle Sidebar", "View"),
        new BuiltInPaletteEntry("View.FullScreenPreview", "Full Screen Preview", "View"),
        new BuiltInPaletteEntry("View.RefreshPreview", "Refresh Preview", "View"),
        new BuiltInPaletteEntry("View.FocusMode", "Focus Mode", "View"),
        new BuiltInPaletteEntry("View.PresentationMode", "Start Presentation", "View"),
        new BuiltInPaletteEntry("View.PresentFromCurrentSlide", "Present from Current Slide", "View"),
        new BuiltInPaletteEntry("View.ToggleSplitCompare", "Toggle Split Compare", "View"),
        new BuiltInPaletteEntry("File.QuickOpen", "Quick Open…", "File"),
        new BuiltInPaletteEntry("File.ExportPdf", "Export PDF…", "File"),
        new BuiltInPaletteEntry("File.ReopenClosedTab", "Reopen Closed Tab", "File"),
        new BuiltInPaletteEntry("Tools.GitDiagramHistory", "Git Diagram History", "Tools"),
        new BuiltInPaletteEntry("View.CanvasEdit", "Canvas Edit", "View"),
        new BuiltInPaletteEntry("Tools.AiCopilot", "AI Copilot", "Tools"),
        new BuiltInPaletteEntry("View.WorkspaceExplorer", "Workspace Explorer", "View"),
        new BuiltInPaletteEntry("Tools.ModernDiagramStudio", "Modern Diagram Studio", "Tools"),
        new BuiltInPaletteEntry("View.StyleInspector", "Style Inspector", "View"),
        new BuiltInPaletteEntry("View.IconPacks", "Icon Packs", "View"),
        new BuiltInPaletteEntry("File.PublishSync", "Publish & Sync…", "File"),
        new BuiltInPaletteEntry("Tools.LanCoEdit", "LAN Co-Edit…", "Tools"),
        new BuiltInPaletteEntry("View.DrillBack", "Drill Back", "View"),
        new BuiltInPaletteEntry("View.DrillForward", "Drill Forward", "View"),
        new BuiltInPaletteEntry("View.DrillUp", "Drill Up", "View"),
        new BuiltInPaletteEntry("View.StartWalkthrough", "Start walkthrough", "View"),

        // Menu-only commands
        new BuiltInPaletteEntry("File.New.Class", "New Class Diagram", "File"),
        new BuiltInPaletteEntry("File.New.Sequence", "New Sequence Diagram", "File"),
        new BuiltInPaletteEntry("File.New.State", "New State Diagram", "File"),
        new BuiltInPaletteEntry("File.New.Activity", "New Activity Diagram", "File"),
        new BuiltInPaletteEntry("File.New.Flowchart", "New Flowchart", "File"),
        new BuiltInPaletteEntry("File.New.Gantt", "New Gantt Chart", "File"),
        new BuiltInPaletteEntry("File.New.Pie", "New Pie Chart", "File"),
        new BuiltInPaletteEntry("File.New.GitGraph", "New Git Graph", "File"),
        new BuiltInPaletteEntry("File.Open", "Open…", "File"),
        new BuiltInPaletteEntry("File.OpenFolder", "Open Folder…", "File"),
        new BuiltInPaletteEntry("File.Save", "Save", "File"),
        new BuiltInPaletteEntry("File.ExportSvg", "Export Diagram as SVG…", "File"),
        new BuiltInPaletteEntry("File.ExportPng", "Export Diagram as PNG…", "File"),
        new BuiltInPaletteEntry("File.ExportWord", "Export Word Document…", "File"),
        new BuiltInPaletteEntry("File.ExportSlideDeck", "Export Slide Deck (HTML)…", "File"),
        new BuiltInPaletteEntry("File.ExportPptx", "Export PowerPoint Deck (.pptx)…", "File"),
        new BuiltInPaletteEntry("File.ExportPortablePack", "Export Portable Markdown Pack…", "File"),
        new BuiltInPaletteEntry("File.BatchExport", "Batch Export Workspace…", "File"),
        new BuiltInPaletteEntry("File.ExportCommentableSnapshot", "Export Commentable Snapshot…", "File"),
        new BuiltInPaletteEntry("Tools.GenerateFromFolder", "Generate from Folder…", "Tools"),
        new BuiltInPaletteEntry("Tools.WatchAutoExport", "Watch & Auto-Export…", "Tools"),
        new BuiltInPaletteEntry("Tools.SmartLayout.compact", "Smart Layout: Compact", "Tools"),
        new BuiltInPaletteEntry("Tools.SmartLayout.balanced", "Smart Layout: Balanced", "Tools"),
        new BuiltInPaletteEntry("Tools.SmartLayout.spacious", "Smart Layout: Spacious", "Tools"),
        new BuiltInPaletteEntry("Tools.SmartLayout.swimlane", "Smart Layout: Swimlane", "Tools"),
        new BuiltInPaletteEntry("Tools.SmartLayout.elk_hierarchical", "Smart Layout: ELK Hierarchical", "Tools"),
        new BuiltInPaletteEntry("Tools.SmartLayout.dagre_tb", "Smart Layout: Dagre TB", "Tools"),
        new BuiltInPaletteEntry("Tools.SmartLayout.dagre_lr", "Smart Layout: Dagre LR", "Tools"),
        new BuiltInPaletteEntry("Help.About", "About", "Help"),
        new BuiltInPaletteEntry("Help.CheckForUpdates", "Check for App Updates…", "Help", StandaloneOnly: true),
        new BuiltInPaletteEntry("Help.OpenLogFolder", "Open Log Folder", "Help"),
        new BuiltInPaletteEntry("Plugins.Manage", "Manage Plugins", "Plugins"),
        new BuiltInPaletteEntry("Plugins.InstallFromFolder", "Install Plugin from Folder…", "Plugins"),
        new BuiltInPaletteEntry("Plugins.InstallFromZip", "Install Plugin from .zip…", "Plugins"),
        new BuiltInPaletteEntry("Plugins.ReloadAll", "Reload All Plugins", "Plugins"),

        // v2.0 (spec §2.3)
        new BuiltInPaletteEntry("Ai.Generate", "AI: Generate diagram from description", "AI"),
        new BuiltInPaletteEntry("Ai.FixError", "AI: Fix current syntax error", "AI") { UnavailableReason = "No syntax error in the current diagram" },
        new BuiltInPaletteEntry("Ai.Explain", "AI: Explain this diagram", "AI"),
        new BuiltInPaletteEntry("Ai.Refactor", "AI: Refactor diagram…", "AI"),
        new BuiltInPaletteEntry("Ai.CleanLayout", "AI: Clean up layout", "AI"),
        new BuiltInPaletteEntry("Tools.RefreshImportedDiagram", "Refresh imported diagram", "Tools") { UnavailableReason = "The diagram at the caret has no import metadata" },
        new BuiltInPaletteEntry("Tools.GenerateWalkthroughSteps", "Generate walkthrough steps", "Tools"),
        new BuiltInPaletteEntry("File.ExportWalkthroughHtml", "Export walkthrough (HTML)", "File"),
        new BuiltInPaletteEntry("File.ExportWalkthroughPng", "Export walkthrough (PNG sequence)", "File"),
        new BuiltInPaletteEntry("Plugins.Marketplace", "Browse plugin marketplace", "Plugins"),
        // v2.1 (§7.4)
        new BuiltInPaletteEntry("Tools.LintDiagram", "Lint & Health: Current Document", "Tools"),
        new BuiltInPaletteEntry("Tools.LintWorkspace", "Lint Workspace", "Tools"),
        new BuiltInPaletteEntry("Tools.LintFixAll", "Lint: Fix All Safe Problems", "Tools"),
        new BuiltInPaletteEntry("Tools.CreateLintConfig", "Create .mermaidlint.json", "Tools"),
        new BuiltInPaletteEntry("Tools.CheckWorkspaceLinks", "Check Workspace Links", "Tools"),
        new BuiltInPaletteEntry("Tools.SaveLocalVersion", "Save Local Version", "Tools"),
        new BuiltInPaletteEntry("View.InsightsDock", "Toggle Insights Dock", "View"),
        new BuiltInPaletteEntry("View.DiffSideBySide", "Diff: Side-by-Side", "View"),
        new BuiltInPaletteEntry("View.DiffOverlay", "Diff: Overlay", "View"),
        new BuiltInPaletteEntry("File.ExportPrReview", "Export PR Review (Markdown + PNG)", "File"),
        new BuiltInPaletteEntry("File.WorkspaceBatchExport", "Export Workspace…", "File"),
        new BuiltInPaletteEntry("File.ExportWalkthroughPptx", "Export Walkthrough as PowerPoint", "File"),
        new BuiltInPaletteEntry("File.ExportWiki", "Export Diagram to Wiki File…", "File"),
        new BuiltInPaletteEntry("File.ImportFromWiki", "Import Diagram from Wiki File…", "File"),
        new BuiltInPaletteEntry("File.WikiPullCompare", "Wiki: Pull & Compare", "File"),
    };

    /// <summary>
    /// The built-in entries for an edition (Store: no "Check for App Updates…"), with shortcut text from <see cref="ShortcutCatalog"/>.
    /// </summary>
    public static IReadOnlyList<PaletteCommand> CreateBuiltIns(bool isPackaged, Func<string, Func<bool>?>? availability = null)
    {
        var list = new List<PaletteCommand>();
        foreach (var entry in BuiltInCatalog)
        {
            if (entry.StandaloneOnly && isPackaged) continue;
            list.Add(new PaletteCommand(entry.Id, entry.Title, entry.Category, ShortcutCatalog.FindWindowShortcut(ShortcutAliases.TryGetValue(entry.Id, out var alias) ? alias : entry.Id)?.Gesture, availability?.Invoke(entry.Id), entry.UnavailableReason));
        }
        return list;
    }

    #endregion
}
