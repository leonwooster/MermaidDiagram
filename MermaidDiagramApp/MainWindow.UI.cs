// MainWindow.UI.cs
// Partial class for MainWindow containing new diagram templates, fullscreen/presentation
// mode toggling, keyboard shortcut wiring, and menu/toolbar click handlers.

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Windowing;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    /// <summary>
    /// Partial class for MainWindow containing new diagram templates, fullscreen/presentation
    /// mode toggling, keyboard wiring, and menu/toolbar click handlers.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        #region New Diagram Handlers

        private void NewDiagram(string diagramType)
        {
            switch (diagramType)
            {
                case "classDiagram":
                    NewClassDiagram_Click(this, new RoutedEventArgs());
                    break;
                case "sequenceDiagram":
                    NewSequenceDiagram_Click(this, new RoutedEventArgs());
                    break;
                case "stateDiagram":
                    NewStateDiagram_Click(this, new RoutedEventArgs());
                    break;
                case "activityDiagram":
                    NewActivityDiagram_Click(this, new RoutedEventArgs());
                    break;
                case "flowchart":
                    NewFlowchart_Click(this, new RoutedEventArgs());
                    break;
                case "ganttChart":
                    NewGanttChart_Click(this, new RoutedEventArgs());
                    break;
                case "pieChart":
                    NewPieChart_Click(this, new RoutedEventArgs());
                    break;
                case "gitGraph":
                    NewGitGraph_Click(this, new RoutedEventArgs());
                    break;
                default:
                    _logger.LogWarning($"Unknown diagram type requested: {diagramType}");
                    break;
            }
        }

        private void NewClassDiagram_Click(object sender, RoutedEventArgs e)
        {
            CodeEditor.Text = "classDiagram\n    class Animal {\n        +String name\n        +int age\n        +void eat()\n    }";
            _ = UpdatePreview();
        }

        private void NewSequenceDiagram_Click(object sender, RoutedEventArgs e)
        {
            CodeEditor.Text = "sequenceDiagram\n    participant Alice\n    participant Bob\n    Alice->>Bob: Hello Bob, how are you?\n    Bob-->>Alice: I am good, thanks!";
            _ = UpdatePreview();
        }

        private void NewStateDiagram_Click(object sender, RoutedEventArgs e)
        {
            CodeEditor.Text = "stateDiagram-v2\n    [*] --> Still\n    Still --> [*]\n    Still --> Moving\n    Moving --> Still\n    Moving --> Crash\n    Crash --> [*]";
            _ = UpdatePreview();
        }

        private void NewActivityDiagram_Click(object sender, RoutedEventArgs e)
        {
            CodeEditor.Text = """
                activityDiagram
                    start
                    :Initial Action;
                    if (condition) then (yes)
                        :Success;
                    else (no)
                        :Failure;
                    endif
                    :Another Action;
                    stop
                """;
            _ = UpdatePreview();
        }

        private void NewFlowchart_Click(object sender, RoutedEventArgs e)
        {
            CodeEditor.Text = """
                graph TD
                    A[Start] --> B{Is it?};
                    B -->|Yes| C[OK];
                    C --> D[End];
                    B -->|No| E[Not OK];
                    E --> D[End];
                """;
            _ = UpdatePreview();
        }

        private void NewGanttChart_Click(object sender, RoutedEventArgs e)
        {
            CodeEditor.Text = """
                gantt
                    title A Gantt Diagram
                    dateFormat  YYYY-MM-DD
                    section Section
                    A task           :a1, 2024-01-01, 30d
                    Another task     :after a1  , 20d
                    section Another
                    Task in sec      :2024-01-12  , 12d
                    another task      : 24d
                """;
            _ = UpdatePreview();
        }

        private void NewPieChart_Click(object sender, RoutedEventArgs e)
        {
            CodeEditor.Text = """
                pie
                    title Key elements in Product X
                    "Calcium" : 42.96
                    "Potassium" : 50.05
                    "Magnesium" : 10.01
                    "Iron" :  5
                """;
            _ = UpdatePreview();
        }

        private void NewGitGraph_Click(object sender, RoutedEventArgs e)
        {
            CodeEditor.Text = """
                gitGraph
                   commit
                   commit
                   branch develop
                   checkout develop
                   commit
                   commit
                   checkout main
                   merge develop
                   commit
                   commit
                """;
            _ = UpdatePreview();
        }

        #endregion

        #region Fullscreen and Presentation Mode

        /// <summary>
        /// View > Full Screen Preview (Ctrl+F11): the preview fills the window (menu bar hidden),
        /// without changing the window presenter. Focus / Presentation Mode (F11, F5) is the
        /// full-screen variant; see MainWindow.FocusMode.cs.
        /// </summary>
        private void ToggleFullScreen_Click(object sender, RoutedEventArgs e)
        {
            // Focus Mode already shows only the preview and owns the layout until it exits
            if (_focusMode.IsActive) return;

            _isFullScreen = !_isFullScreen;
            if (_isFullScreen)
            {
                CapturePanelSplitWidths();
                MainMenuBar.Visibility = Visibility.Collapsed;
                PanelLayoutButton.Visibility = Visibility.Collapsed;
                ShowOnlyPreviewColumn();

                // The preview may have been hidden (Editor Only) with deferred edits
                CatchUpDeferredPreview();
            }
            else
            {
                MainMenuBar.Visibility = Visibility.Visible;
                PanelLayoutButton.Visibility = Visibility.Visible;
                UpdateBuilderVisibility();
                ApplyPanelLayout();
            }
            UpdateOutlineVisibility();
        }

        /// <summary>
        /// View > Presentation Mode (F5): presents the active document as slides from slide 1
        /// (MainWindow.Presentation.cs). F11 / View > Focus Mode stays Focus Mode.
        /// </summary>
        private void PresentationMode_Click(object sender, RoutedEventArgs e) => TogglePresentationMode(false);

        /// <summary>
        /// Gives the whole editor area to the preview: editor, builder, toolbox and properties
        /// columns collapsed. The panel layout state is untouched, so ApplyPanelLayout restores it.
        /// </summary>
        private void ShowOnlyPreviewColumn()
        {
            EditorColumn.Width = new GridLength(0);
            PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
            EditorPreviewSplitter.Visibility = Visibility.Collapsed;

            ToolboxColumn.Width = new GridLength(0);
            ToolboxPanel.Visibility = Visibility.Collapsed;
            ToolboxSplitter.Visibility = Visibility.Collapsed;
            BuilderColumn.Width = new GridLength(0);
            CanvasPanel.Visibility = Visibility.Collapsed;
            CanvasSplitter.Visibility = Visibility.Collapsed;
            BuilderPanel.Visibility = Visibility.Collapsed;
            PropertiesColumn.Width = new GridLength(0);
            PropertiesPanel.Visibility = Visibility.Collapsed;
            PropertiesSplitter.Visibility = Visibility.Collapsed;

            // Split Compare is hidden too; ApplyPanelLayout / UpdateSplitCompareLayout put it back
            HideSplitCompareColumns();
        }

        private void MainWindow_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                if (_isFullScreen)
                {
                    ToggleFullScreen_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }
                else if (TryExitWalkthroughOnEscape())
                {
                    // v2.0: Walkthrough goes first, then Presentation, Diagram History, Focus Mode
                    e.Handled = true;
                }
                else if (TryExitPresentationOnEscape())
                {
                    e.Handled = true;
                }
                else if (TryExitDiagramHistoryOnEscape())
                {
                    e.Handled = true;
                }
                else if (TryCloseInsightsDockOnEscape())
                {
                    // v2.1: the Insights Dock closes after walkthrough / presentation / diff
                    e.Handled = true;
                }
                else if (TryExitFocusModeOnEscape())
                {
                    e.Handled = true;
                }
            }
        }

        #endregion

        #region Menu and Toolbar Handlers

        private async void MarkdownStyleSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_currentContentType != ContentType.Markdown && _currentContentType != ContentType.MarkdownWithMermaid)
                {
                    var infoDialog = new ContentDialog
                    {
                        RequestedTheme = DialogTheme,
                        Title = "Markdown Style Settings",
                        Content = "Note: These settings only apply to Markdown (.md) files. You are currently viewing a Mermaid diagram. Open a Markdown file to see the style changes.",
                        CloseButtonText = "OK",
                        XamlRoot = this.Content.XamlRoot
                    };
                    await infoDialog.ShowAsync();
                }

                var dialog = new Views.MarkdownStyleSettingsDialog
                {
                    RequestedTheme = DialogTheme,
                    XamlRoot = this.Content.XamlRoot
                };

                var result = await dialog.ShowAsync();

                if (result == ContentDialogResult.Primary)
                {
                    _styleSettingsService.ClearCache();
                    var settings = _styleSettingsService.LoadSettings();
                    _logger.LogDebug($"Loaded settings - FontSize: {settings.FontSize}, FontFamily: {settings.FontFamily}");
                    _logger.LogDebug($"Current content type: {_currentContentType}");
                    
                    var settingsJson = JsonSerializer.Serialize(new
                    {
                        fontSize = settings.FontSize,
                        fontFamily = settings.FontFamily,
                        lineHeight = settings.LineHeight,
                        maxContentWidth = settings.MaxContentWidth,
                        codeFontFamily = settings.CodeFontFamily,
                        codeFontSize = settings.CodeFontSize
                    });

                    _logger.LogDebug($"Settings JSON: {settingsJson}");

                    var updateScript = $"if (window.updateStyleSettings) {{ window.updateStyleSettings({settingsJson}); }}";
                    var scriptResult = await PreviewBrowser.ExecuteScriptAsync(updateScript);
                    _logger.LogDebug($"Script execution result: {scriptResult}");

                    _lastPreviewedCode = null;
                    await UpdatePreview();
                    _logger.LogDebug("Markdown style settings updated and applied");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error opening Markdown style settings: {ex.Message}", ex);
            }
        }

        private async void CheckSyntax_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var code = CodeEditor.Text;
                
                if (string.IsNullOrWhiteSpace(code))
                {
                    var emptyDialog = new ContentDialog
                    {
                        RequestedTheme = DialogTheme,
                        Title = "No Code to Check",
                        Content = "The editor is empty. Please add some Mermaid diagram code first.",
                        CloseButtonText = "OK",
                        XamlRoot = this.Content.XamlRoot
                    };
                    await emptyDialog.ShowAsync();
                    return;
                }

                var analyzer = new MermaidSyntaxAnalyzer();
                var fixer = new MermaidSyntaxFixer();
                var currentCode = code;
                var totalFixesApplied = 0;

                // v1.9: enabled plugin linters (MainWindow.Plugins.cs). Their findings are listed with the
                // first check only (their lines refer to that text) and are never auto-fixed.
                var pluginIssues = await CollectPluginLintIssuesAsync(code);

                while (true)
                {
                    var issues = analyzer.Analyze(currentCode);
                    if (totalFixesApplied == 0 && pluginIssues.Count > 0)
                    {
                        issues.AddRange(pluginIssues);
                    }

                    var dialog = new SyntaxIssuesDialog
                    {
                        RequestedTheme = DialogTheme,
                        XamlRoot = this.Content.XamlRoot
                    };
                    dialog.LoadIssues(issues, currentCode);

                    var result = await dialog.ShowAsync();

                    if (result == ContentDialogResult.Primary)
                    {
                        var selectedIssues = dialog.ViewModel.Issues.Where(i => i.IsSelected).ToList();
                        
                        if (selectedIssues.Any())
                        {
                            var fixedCode = fixer.ApplyFixes(currentCode, selectedIssues);
                            totalFixesApplied += selectedIssues.Count;
                            CodeEditor.Text = fixedCode;
                            currentCode = fixedCode;
                            await UpdatePreview();

                            var remainingIssues = analyzer.Analyze(fixedCode);

                            if (remainingIssues.Count > 0)
                            {
                                var continueDialog = new ContentDialog
                                {
                                    RequestedTheme = DialogTheme,
                                    Title = "More Issues Found",
                                    Content = $"Applied {selectedIssues.Count} fix(es). Found {remainingIssues.Count} remaining issue(s).\n\nDo you want to review and fix the remaining issues?",
                                    PrimaryButtonText = "Yes, Continue",
                                    CloseButtonText = "No, Done",
                                    DefaultButton = ContentDialogButton.Primary,
                                    XamlRoot = this.Content.XamlRoot
                                };

                                var continueResult = await continueDialog.ShowAsync();
                                if (continueResult != ContentDialogResult.Primary) break;
                            }
                            else
                            {
                                var successDialog = new ContentDialog
                                {
                                    RequestedTheme = DialogTheme,
                                    Title = "All Issues Fixed!",
                                    Content = $"Successfully applied {totalFixesApplied} fix(es) in total.\n\nNo remaining syntax issues detected. Your diagram is clean!",
                                    CloseButtonText = "OK",
                                    XamlRoot = this.Content.XamlRoot
                                };
                                await successDialog.ShowAsync();
                                break;
                            }
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error checking syntax: {ex.Message}", ex);
                
                var errorDialog = new ContentDialog
                {
                    RequestedTheme = DialogTheme,
                    Title = "Error",
                    Content = $"An error occurred while checking syntax: {ex.Message}",
                    CloseButtonText = "OK",
                    XamlRoot = this.Content.XamlRoot
                };
                await errorDialog.ShowAsync();
            }
        }

        /// <summary>F7 merge: plugin linter findings as unselected, non-fixable <see cref="SyntaxIssue"/>s tagged with the plugin name.</summary>
        private async Task<System.Collections.Generic.List<SyntaxIssue>> CollectPluginLintIssuesAsync(string code)
        {
            var result = new System.Collections.Generic.List<SyntaxIssue>();
            if (PluginRegistryOrNull == null) return result;

            var findings = await RunPluginLintersAsync(code, IsMarkdownContent(_currentContentType));
            foreach (var finding in findings)
            {
                result.Add(new SyntaxIssue
                {
                    LineNumber = finding.Line,
                    Column = finding.Column ?? 1,
                    Length = 0,
                    Description = string.IsNullOrEmpty(finding.Code)
                        ? $"[{finding.PluginName}] {finding.Message}"
                        : $"[{finding.PluginName}] {finding.Code}: {finding.Message}",
                    Severity = finding.Severity switch
                    {
                        PluginLintSeverity.Error => IssueSeverity.Error,
                        PluginLintSeverity.Warning => IssueSeverity.Warning,
                        _ => IssueSeverity.Info,
                    },
                    Type = IssueType.Other,
                    IsSelected = false,
                });
            }

            return result;
        }

        private async void RefreshPreview_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _lastPreviewedCode = null;
                await UpdatePreview();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Manual refresh failed: {ex.Message}", ex);
            }
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            // Esc closes Quick Open / the Command Palette wherever focus is inside the overlay
            if (e.Key == Windows.System.VirtualKey.Escape && IsCommandOverlayOpen)
            {
                CloseCommandOverlay();
                e.Handled = true;
                return;
            }

            // v2.0: Alt+F5 and walkthrough step keys while walking through (MainWindow.Walkthrough.cs)
            if (TryHandleWalkthroughKey(e))
            {
                e.Handled = true;
                return;
            }

            // F5 / Shift+F5 and slide navigation keys while presenting (MainWindow.Presentation.cs)
            if (TryHandlePresentationKey(e))
            {
                e.Handled = true;
                return;
            }

            // F11: Focus Mode (handled here so it works while the menu bar is hidden)
            if (TryHandleFocusModeKey(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+P: Quick Open; Ctrl+Shift+F: Search in Workspace
            if (TryHandleWorkspaceKey(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+K: Insert Mermaid Template / Snippet (MainWindow.Snippets.cs)
            if (TryHandleSnippetKey(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+Shift+T: Reopen Closed Tab (MainWindow.TabCommands.cs)
            if (TryHandleTabCommandKey(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+Shift+G: Git Diagram Diff & Timeline; Ctrl+Shift+M: Canvas Edit toolbar (v1.6)
            if (TryHandleV160Key(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+Shift+A: AI Copilot; Ctrl+Shift+B: Workspace Explorer; Ctrl+Shift+N: Modern Diagram Studio (v1.7)
            if (TryHandleV170Key(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+Shift+L/K/U: Tool Drawer (Style / Icons / Publish); Ctrl+Shift+H: LAN Co-Edit;
            // Alt+Left/Right/Up: sub-diagram Back / Forward / Up while a drill trail is active (v1.8)
            if (TryHandleV180Key(e))
            {
                e.Handled = true;
                return;
            }

            // Shift+F7: Lint & Health; Alt+F7: Check Workspace Links; Ctrl+Shift+Q: Insights Dock (v2.1, MainWindow.V210Insights.cs)
            if (TryHandleV210Key(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+Shift+P: Command Palette; Ctrl+Shift+X: Plugin Manager (v1.9, MainWindow.CommandPalette.cs)
            if (TryHandleV190Key(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+Tab / Ctrl+Shift+Tab cycle tabs (tunneling, so the editor never sees them)
            if (TryHandleTabCycleKey(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+\: Split Compare (MainWindow.SplitCompare.cs)
            if (TryHandleSplitCompareKey(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+= / Ctrl+- / Ctrl+0: editor font size or preview zoom (whichever pane has focus)
            if (TryHandleZoomKey(e))
            {
                e.Handled = true;
                return;
            }

            // Ctrl+Shift+E: export PDF (File > Export > PDF…, toolbar Export)
            if (TryHandleExportKey(e))
            {
                e.Handled = true;
                return;
            }

            // Close zoom panel on Escape when it's open
            if (e.Key == Windows.System.VirtualKey.Escape && _zoomPanelService.IsOpen)
            {
                _zoomPanelService.Close();
                e.Handled = true;
                return;
            }
        }

        /// <summary>
        /// Ctrl+Shift+G / Ctrl+Shift+M. Handled here rather than as KeyboardAccelerators so they also
        /// work while Focus Mode hides the menu bar.
        /// </summary>
        private bool TryHandleV160Key(KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.G && e.Key != Windows.System.VirtualKey.M) return false;
            if (!IsKeyDown(Windows.System.VirtualKey.Control) || !IsKeyDown(Windows.System.VirtualKey.Shift)
                || IsKeyDown(Windows.System.VirtualKey.Menu)) return false;
            if (IsContentDialogOpen()) return false;

            if (e.Key == Windows.System.VirtualKey.G)
            {
                ToggleDiagramHistory();
            }
            else
            {
                ToggleCanvasEdit();
            }
            return true;
        }

        /// <summary>
        /// Ctrl+Shift+A / Ctrl+Shift+B / Ctrl+Shift+N (v1.7). Handled here rather than as
        /// KeyboardAccelerators so they also work while Focus Mode hides the menu bar. Not while Alt
        /// is down, a ContentDialog is open, or presenting.
        /// </summary>
        private bool TryHandleV170Key(KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.A && e.Key != Windows.System.VirtualKey.B && e.Key != Windows.System.VirtualKey.N) return false;
            if (!IsKeyDown(Windows.System.VirtualKey.Control) || !IsKeyDown(Windows.System.VirtualKey.Shift)
                || IsKeyDown(Windows.System.VirtualKey.Menu)) return false;
            if (IsContentDialogOpen() || _presentation.IsActive || _walkthrough.IsActive) return false;

            switch (e.Key)
            {
                case Windows.System.VirtualKey.A:
                    ToggleAiCopilot();
                    break;
                case Windows.System.VirtualKey.B:
                    ToggleWorkspaceExplorer();
                    break;
                default:
                    _ = ShowModernDiagramStudioAsync();
                    break;
            }
            return true;
        }

        /// <summary>
        /// v1.8 keys: Ctrl+Shift+L (Visual Style Inspector), Ctrl+Shift+K (Icon &amp; Shape Packs),
        /// Ctrl+Shift+U (Publish &amp; Sync), Ctrl+Shift+H (LAN Co-Edit) and, only while the active tab
        /// has a drill trail, Alt+Left / Alt+Right / Alt+Up (sub-diagram Back / Forward / Up). Not while
        /// a ContentDialog is open, while presenting, or while a text box of the drawer/popover has focus.
        /// </summary>
        private bool TryHandleV180Key(KeyRoutedEventArgs e)
        {
            var key = e.Key;
            var isLetter = key == Windows.System.VirtualKey.L || key == Windows.System.VirtualKey.K
                || key == Windows.System.VirtualKey.U || key == Windows.System.VirtualKey.H;
            var isArrow = key == Windows.System.VirtualKey.Left || key == Windows.System.VirtualKey.Right
                || key == Windows.System.VirtualKey.Up;
            if (!isLetter && !isArrow) return false;
            if (IsContentDialogOpen() || _presentation.IsActive || _walkthrough.IsActive) return false;

            var ctrl = IsKeyDown(Windows.System.VirtualKey.Control);
            var shift = IsKeyDown(Windows.System.VirtualKey.Shift);
            var alt = IsKeyDown(Windows.System.VirtualKey.Menu);

            if (isLetter)
            {
                if (!ctrl || !shift || alt) return false;
                switch (key)
                {
                    case Windows.System.VirtualKey.L:
                        ToggleToolDrawer(ToolDrawerTab.Style);
                        break;
                    case Windows.System.VirtualKey.K:
                        ToggleToolDrawer(ToolDrawerTab.Icons);
                        break;
                    case Windows.System.VirtualKey.U:
                        ShowToolDrawer(ToolDrawerTab.Publish);
                        break;
                    default:
                        ShowCoEditPopover();
                        break;
                }
                return true;
            }

            if (!alt || ctrl || shift) return false;
            if (_activeTrail?.IsActive != true) return false;
            if (IsV180TextInputFocused()) return false;
            var action = key == Windows.System.VirtualKey.Left ? DrillAction.Back
                : key == Windows.System.VirtualKey.Right ? DrillAction.Forward
                : DrillAction.Up;
            _ = DrillNavigateAsync(action);
            return true;
        }

        /// <summary>True when keyboard focus is in a TextBox / PasswordBox (Alt+arrows stay with it).</summary>
        private bool IsV180TextInputFocused()
        {
            var root = Content?.XamlRoot;
            if (root == null) return false;
            var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root);
            return focused is TextBox || focused is PasswordBox || focused is AutoSuggestBox;
        }

        private void DismissKeyboardTip_Click(object sender, RoutedEventArgs e)
        {
            // Handle dismiss keyboard tip
        }

        #endregion
    }
}
