// MainWindow.Walkthrough.cs
// Partial class for MainWindow containing the v2.0 Animated Walkthrough (spec §5): Alt+F5 / View > Start
// Walkthrough / the Command Palette walks through the Mermaid diagram at the caret. Steps come from the
// diagram's %% @step / %% @note directives (WalkthroughDirectiveParser) or, when it has none, from
// WalkthroughAutoStepper. The page shows them (window.enterWalkthrough with
// WalkthroughController.BuildEnterPayloadJson) on top of Focus Mode, like Presentation Mode: the AI Copilot,
// Tool Drawer, drill chrome and Inspector flyout hide. Step keys are handled in the page (walkthroughState /
// walkthroughExit / walkthroughNotesVisibility messages); the window mirrors them (TryHandleWalkthroughKey)
// when focus is outside the WebView. Esc exits the walkthrough first in all three Esc chains.
// Also: Tools > Generate Walkthrough Steps (one SourceEdit) and File > Export > Interactive Walkthrough (HTML,
// strict-CSP WalkthroughHtmlBuilder) / PNG sequence (WalkthroughPngPlanner + getWalkthroughFrameSvg +
// the Export PNG rasterizer), driven by WalkthroughExportDialog with progress and cancel.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using Windows.System;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Walkthrough (Alt+F5)

        private const string WalkthroughHint = "Walkthrough · ← → to step · N notes · Esc to exit";
        private const string WalkthroughNotesVisibleKey = "Walkthrough.NotesVisible";
        private const string WalkthroughExportFormatKey = "Walkthrough.ExportFormat";
        private const string WalkthroughExportScaleKey = "Walkthrough.ExportScale";
        private const string WalkthroughIncludeNotesKey = "Walkthrough.IncludeNotes";
        internal const string NoDiagramAtCaretMessage = "Place the caret inside a Mermaid diagram to start a walkthrough.";
        internal const string AutoWalkthroughToast = "No steps defined: showing an automatic walkthrough";

        private readonly WalkthroughController _walkthrough = ResolveAppService<WalkthroughController>() ?? new WalkthroughController();
        private long _walkthroughStartedTicks;
        private string? _walkthroughPayloadJson;

        private CancellationTokenSource? _walkthroughExportCts;
        private bool _isWalkthroughExporting;

        /// <summary>Presentation Mode or a walkthrough is running (features that yield to presenting check this).</summary>
        private bool IsPresentingOrWalkingThrough() => _presentation.IsActive || _walkthrough.IsActive;

        private void StartWalkthrough_Click(object sender, RoutedEventArgs e) => ToggleWalkthrough();

        /// <summary>Alt+F5: starts a walkthrough of the diagram at the caret, or stops the running one.</summary>
        private void ToggleWalkthrough()
        {
            if (_walkthrough.IsActive) StopWalkthrough();
            else StartWalkthrough();
        }

        /// <summary>
        /// The walkthrough source of diagram <paramref name="diagramIndex"/> (null: the diagram at the caret): the
        /// directive steps, or generated ones (<paramref name="generated"/> true). Null with a toast-ready
        /// <paramref name="problem"/> when there is no diagram.
        /// </summary>
        private WalkthroughDocument? BuildWalkthroughDocument(int? diagramIndex, out string source, out int firstLine, out bool generated, out string? problem)
        {
            source = string.Empty;
            firstLine = 1;
            generated = false;
            problem = null;

            SyncEditorToActiveTab();
            var text = string.Join("\n", CodeEditor.Lines);
            var isMarkdown = IsMarkdownContent(_currentContentType);
            var index = diagramIndex ?? FindDiagramIndexAtCaret(text, isMarkdown);
            if (index is not >= 0)
            {
                problem = NoDiagramAtCaretMessage;
                return null;
            }

            var diagramSource = WalkthroughDirectiveParser.ExtractDiagramSource(text, isMarkdown, index.Value, out firstLine);
            if (string.IsNullOrWhiteSpace(diagramSource))
            {
                problem = NoDiagramAtCaretMessage;
                return null;
            }
            source = diagramSource;

            var document = WalkthroughDirectiveParser.Parse(diagramSource, index.Value);
            if (document.Steps.Count == 0)
            {
                document = WalkthroughAutoStepper.Generate(diagramSource, index.Value);
                generated = true;
            }
            if (document.Steps.Count == 0)
            {
                problem = "This diagram has nothing to walk through.";
                return null;
            }
            return document;
        }

        /// <summary>
        /// The 0-based index of the Mermaid diagram containing the caret line (its fence lines included); a
        /// document with a single diagram uses it wherever the caret is. Null when there is none.
        /// </summary>
        private int? FindDiagramIndexAtCaret(string text, bool isMarkdown)
        {
            try
            {
                var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
                if (blocks.Count == 0) return null;
                var caretLine = System.Math.Max(0, CodeEditor.CurrentLineIndex) + 1;
                foreach (var block in blocks)
                {
                    var first = block.FenceLine > 0 ? block.FenceLine : block.ContentStartLine;
                    if (caretLine >= first && caretLine <= block.ContentEndLine + 1) return block.Index;
                }
                return blocks.Count == 1 ? blocks[0].Index : null;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diagram at caret not found: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Starts the walkthrough of diagram <paramref name="diagramIndex"/> (null: the one at the caret). Guards as
        /// <see cref="StartPresentation"/> plus "no Mermaid diagram at the caret".
        /// </summary>
        internal async void StartWalkthrough(int? diagramIndex = null)
        {
            try
            {
                if (_walkthrough.IsActive || IsContentDialogOpen()) return;
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
                {
                    ShowToast("The preview is still loading. Try again in a moment.");
                    return;
                }
                if (_isBuilderVisible)
                {
                    ShowToast("Walkthrough is unavailable in Diagram Builder");
                    return;
                }
                if (_presentation.IsActive) StopPresentation();

                var document = BuildWalkthroughDocument(diagramIndex, out var source, out var firstLine, out var generated, out var problem);
                if (document == null)
                {
                    ShowToast(problem ?? NoDiagramAtCaretMessage);
                    return;
                }

                var focusAlreadyActive = _focusMode.IsActive;
                if (!focusAlreadyActive)
                {
                    EnterFocusMode();
                    if (!_focusMode.IsActive) return;
                }
                if (!_walkthrough.Start(document, 0, focusAlreadyActive, firstLine)) return;
                _walkthrough.NotesVisible = LoadWalkthroughBool(WalkthroughNotesVisibleKey, false);
                ApplyAiCopilotLayout(); // the AI Copilot panel stays hidden while walking through
                ApplyToolDrawerLayout(); // the Tool Drawer hides too
                SetDrillChromeVisible(false); // no breadcrumb bar / drill badges
                _walkthroughStartedTicks = Environment.TickCount64;

                DiagramInspectorFlyout.Hide();
                var theme = PreviewTheme == ThemeMode.Light ? "light" : "dark";
                var preset = CurrentPreviewThemeConfig;
                var payload = WalkthroughController.BuildEnterPayloadJson(document, source, theme, preset.IsDefaultTheme ? null : preset, _walkthrough.NotesVisible);
                _walkthroughPayloadJson = payload;

                await PreviewBrowser.ExecuteScriptAsync($"window.enterWalkthrough && window.enterWalkthrough({payload})");
                PreviewBrowser.Focus(FocusState.Programmatic);
                ShowFocusModeHint(WalkthroughHint);
                if (generated) ShowToast(AutoWalkthroughToast);
                if (document.Warnings.Count > 0) _logger.LogInformation($"Walkthrough warnings: {LogSanitizer.Sanitize(string.Join("; ", document.Warnings), 300)}");
                _logger.LogInformation($"Walkthrough started: diagram {document.DiagramIndex + 1}, {document.Steps.Count} step(s){(generated ? " (automatic)" : string.Empty)}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to start the walkthrough: {ex.Message}", ex);
                StopWalkthrough();
            }
        }

        /// <summary>Leaves the walkthrough: the page tears down, Focus Mode is left when entered for it, and the editor jumps to the step's directive.</summary>
        private void StopWalkthrough()
        {
            if (!_walkthrough.IsActive) return;

            var (exitFocusMode, jumpLine) = _walkthrough.Stop();
            _walkthroughPayloadJson = null;
            _ = ExitPageWalkthroughAsync();
            HideFocusModeHint();

            if (exitFocusMode && _focusMode.IsActive)
            {
                ExitFocusMode();
            }
            if (jumpLine is > 0 && !_focusMode.IsActive)
            {
                JumpToEditorLine(jumpLine.Value);
            }
            ApplyAiCopilotLayout();
            ApplyToolDrawerLayout();
            SetDrillChromeVisible(true);
            _logger.LogInformation("Walkthrough stopped");
        }

        private async Task ExitPageWalkthroughAsync()
        {
            try
            {
                if (PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync("window.exitWalkthrough && window.exitWalkthrough()");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"exitWalkthrough failed: {ex.Message}");
            }
        }

        /// <summary>Focus Mode is leaving (F11, closing): the walkthrough goes too, without a second Focus Mode exit.</summary>
        private void StopWalkthroughForFocusModeExit()
        {
            if (!_walkthrough.IsActive) return;
            _walkthrough.Stop();
            _walkthroughPayloadJson = null;
            _ = ExitPageWalkthroughAsync();
            _logger.LogInformation("Walkthrough stopped with Focus Mode");
        }

        /// <summary>Esc (focus outside the page): exits the walkthrough unless a dialog, flyout or overlay takes Esc first.</summary>
        private bool TryExitWalkthroughOnEscape()
        {
            if (!_walkthrough.IsActive || IsModalUiOpen()) return false;
            StopWalkthrough();
            return true;
        }

        /// <summary>
        /// Alt+F5 (start / stop), and while walking through the step keys mirrored from the page:
        /// → ↓ PgDn Space Enter next, ← ↑ PgUp Shift+Space Backspace previous, Home / End, N notes.
        /// </summary>
        private bool TryHandleWalkthroughKey(KeyRoutedEventArgs e)
        {
            var ctrl = IsKeyDown(VirtualKey.Control);
            var alt = IsKeyDown(VirtualKey.Menu);
            var shift = IsKeyDown(VirtualKey.Shift);

            if (e.Key == VirtualKey.F5 && alt && !ctrl && !shift)
            {
                if (IsContentDialogOpen()) return false;
                ToggleWalkthrough();
                return true;
            }

            if (!_walkthrough.IsActive || ctrl || alt || IsContentDialogOpen()) return false;

            switch (e.Key)
            {
                case VirtualKey.Right:
                case VirtualKey.Down:
                case VirtualKey.PageDown:
                case VirtualKey.Enter:
                    WalkthroughGoTo(_walkthrough.Index + 1);
                    return true;
                case VirtualKey.Space:
                    WalkthroughGoTo(_walkthrough.Index + (shift ? -1 : 1));
                    return true;
                case VirtualKey.Left:
                case VirtualKey.Up:
                case VirtualKey.PageUp:
                case VirtualKey.Back:
                    WalkthroughGoTo(_walkthrough.Index - 1);
                    return true;
                case VirtualKey.Home:
                    WalkthroughGoTo(0);
                    return true;
                case VirtualKey.End:
                    WalkthroughGoTo(_walkthrough.Total - 1);
                    return true;
                case VirtualKey.N:
                    SetWalkthroughNotesVisible(!_walkthrough.NotesVisible, pushToPage: true);
                    return true;
                default:
                    return false;
            }
        }

        private async void WalkthroughGoTo(int index)
        {
            try
            {
                if (!_walkthrough.GoTo(index)) return;
                if (PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync($"window.walkthroughGoTo && window.walkthroughGoTo({_walkthrough.Index})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Walkthrough navigation failed: {ex.Message}");
            }
        }

        private async void SetWalkthroughNotesVisible(bool visible, bool pushToPage)
        {
            _walkthrough.NotesVisible = visible;
            SaveWalkthroughSetting(WalkthroughNotesVisibleKey, visible);
            if (!pushToPage) return;
            try
            {
                if (PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync($"window.setWalkthroughNotesVisible && window.setWalkthroughNotesVisible({(visible ? "true" : "false")})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Walkthrough notes toggle not pushed: {ex.Message}");
            }
        }

        /// <summary>walkthroughState from the page: every step change (active:false on teardown).</summary>
        private void HandleWalkthroughStateMessage(WebMessage message)
        {
            if (!_walkthrough.IsActive) return;
            var state = WalkthroughWebMessages.ReadState(message);
            if (state == null) return;
            if (!state.Active)
            {
                // A quick Alt+F5, Alt+F5: the previous teardown can arrive after the restart
                if (Environment.TickCount64 - _walkthroughStartedTicks < StaleStateWindow.TotalMilliseconds) return;
                StopWalkthrough();
                return;
            }
            _walkthrough.OnStateMessage(state);
            if (state.Missing > 0) _logger.LogDebug($"Walkthrough step {state.Index + 1}: {state.Missing} target(s) not found in the render");
        }

        /// <summary>walkthroughExit (Esc in the page).</summary>
        private void HandleWalkthroughExitMessage(WebMessage message)
        {
            if (!_walkthrough.IsActive) return;
            var exit = WalkthroughWebMessages.ReadExit(message);
            if (exit != null) _walkthrough.OnStateMessage(exit.Index, _walkthrough.Total, 0);
            StopWalkthrough();
        }

        /// <summary>walkthroughNotesVisibility {visible}: N in the page; persisted as Walkthrough.NotesVisible.</summary>
        private void HandleWalkthroughNotesVisibilityMessage(WebMessage message)
        {
            var visible = WalkthroughWebMessages.ReadWalkthroughNotesVisibility(message);
            if (visible is { } value) SetWalkthroughNotesVisible(value, pushToPage: false);
        }

        /// <summary>presentationNotesVisibility {visible}: N while presenting (the same persisted preference).</summary>
        private void HandlePresentationNotesVisibilityMessage(WebMessage message)
        {
            var visible = WalkthroughWebMessages.ReadPresentationNotesVisibility(message);
            if (visible is { } value) SaveWalkthroughSetting(WalkthroughNotesVisibleKey, value);
        }

        #endregion

        #region Generate walkthrough steps (§5.3)

        private void GenerateWalkthroughSteps_Click(object sender, RoutedEventArgs e) => _ = GenerateWalkthroughStepsAsync();

        /// <summary>
        /// Writes automatic %% @step lines into the diagram at the caret as ONE SourceEdit. Existing directives are
        /// replaced (in place when contiguous) after "Replace existing steps?".
        /// </summary>
        internal async Task GenerateWalkthroughStepsAsync()
        {
            try
            {
                if (IsContentDialogOpen() || IsPresentingOrWalkingThrough()) return;
                if (CodeEditor.IsReadonly)
                {
                    ShowToast(CanvasReadOnlyMessage);
                    return;
                }
                SyncEditorToActiveTab();
                var text = string.Join("\n", CodeEditor.Lines);
                var isMarkdown = IsMarkdownContent(_currentContentType);
                var index = FindDiagramIndexAtCaret(text, isMarkdown);
                var source = index is >= 0 ? WalkthroughDirectiveParser.ExtractDiagramSource(text, isMarkdown, index.Value, out _) : null;
                if (index is not >= 0 || string.IsNullOrWhiteSpace(source))
                {
                    ShowToast(NoDiagramAtCaretMessage);
                    return;
                }

                if (WalkthroughDirectiveParser.HasDirectives(source))
                {
                    var dialog = new ContentDialog
                    {
                        Title = "Replace existing steps?",
                        Content = "This diagram already has %% @step / %% @note lines. Replace them with automatically generated steps?",
                        PrimaryButtonText = "Replace",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                        XamlRoot = Content.XamlRoot,
                        RequestedTheme = DialogTheme
                    };
                    if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                }

                var document = WalkthroughAutoStepper.Generate(source, index.Value);
                var lines = WalkthroughDirectiveWriter.Write(document);
                var edit = WalkthroughDirectiveWriter.BuildSourceEdit(text, isMarkdown, index.Value, lines);
                if (edit == null)
                {
                    ShowToast("Walkthrough steps couldn't be generated for this diagram.");
                    return;
                }

                var linesBefore = CodeEditor.Lines.ToList();
                if (!TryApplySourceEdit(edit, out var error))
                {
                    ShowToast(error ?? CanvasStaleEditMessage);
                    return;
                }
                RecordSourceEditInJournal(edit, linesBefore);
                RevealSourceLine(System.Math.Max(1, edit.StartLine));
                ShowToast($"Added {document.Steps.Count} walkthrough step(s). Press Alt+F5 to start.");
                _logger.LogInformation($"Walkthrough steps generated: {document.Steps.Count}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Generating walkthrough steps failed: {ex.Message}", ex);
                ShowToast("Walkthrough steps couldn't be generated.");
            }
        }

        #endregion

        #region Walkthrough exports (§5.6)

        private void ExportWalkthroughHtml_Click(object sender, RoutedEventArgs e) => _ = ExportWalkthroughAsync(png: false);

        private void ExportWalkthroughPng_Click(object sender, RoutedEventArgs e) => _ = ExportWalkthroughAsync(png: true);

        /// <summary>Opens <c>WalkthroughExportDialog</c> with HTML (or PNG sequence) preselected; the dialog runs the export.</summary>
        internal Task ExportWalkthroughAsync(bool png) => ShowWalkthroughExportDialogAsync(png ? 1 : 0);

        /// <summary>Opens <c>WalkthroughExportDialog</c> with format 0 HTML, 1 PNG sequence or 2 PowerPoint (v2.1, MainWindow.V210Pptx.cs).</summary>
        private async Task ShowWalkthroughExportDialogAsync(int format)
        {
            try
            {
                if (IsContentDialogOpen() || _isWalkthroughExporting) return;
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
                {
                    ShowToast("The preview is still loading. Try again in a moment.");
                    return;
                }

                WalkthroughExportFormatRadio.SelectedIndex = System.Math.Clamp(format, 0, 2);
                if (WalkthroughExportThemeComboBox.SelectedIndex < 0) WalkthroughExportThemeComboBox.SelectedIndex = 0;
                WalkthroughExportIncludeNotesCheckBox.IsChecked = LoadWalkthroughBool(WalkthroughIncludeNotesKey, true);
                WalkthroughExportScaleNumberBox.Value = WalkthroughPngPlanner.ClampScale((int)System.Math.Round(LoadWalkthroughDouble(WalkthroughExportScaleKey, WalkthroughPngPlanner.DefaultScale)));
                WalkthroughExportProgressBar.Visibility = Visibility.Collapsed;
                WalkthroughExportProgressBar.Value = 0;
                WalkthroughExportStatusText.Text = string.Empty;
                UpdateWalkthroughExportUi();

                WalkthroughExportDialog.XamlRoot = Content.XamlRoot;
                WalkthroughExportDialog.RequestedTheme = DialogTheme;
                await WalkthroughExportDialog.ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Walkthrough export dialog failed: {ex.Message}", ex);
            }
        }

        private void WalkthroughExportFormatRadio_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateWalkthroughExportUi();
        }

        private void UpdateWalkthroughExportUi()
        {
            var png = WalkthroughExportFormatRadio.SelectedIndex == 1;
            var pptx = WalkthroughExportFormatRadio.SelectedIndex == 2;
            WalkthroughExportScaleNumberBox.Visibility = png || pptx ? Visibility.Visible : Visibility.Collapsed;
            WalkthroughExportDialog.IsPrimaryButtonEnabled = !_isWalkthroughExporting;
        }

        private void WalkthroughExportDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            // Cancel / Esc while running stops after the current frame
            if (_isWalkthroughExporting) _walkthroughExportCts?.Cancel();
        }

        private async void WalkthroughExportDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true; // the dialog stays open for progress / the result
            if (_isWalkthroughExporting) return;
            var deferral = args.GetDeferral();
            var png = WalkthroughExportFormatRadio.SelectedIndex == 1;
            var pptx = WalkthroughExportFormatRadio.SelectedIndex == 2;
            try
            {
                var document = BuildWalkthroughDocument(null, out var source, out _, out var generated, out var problem);
                if (document == null)
                {
                    WalkthroughExportStatusText.Text = problem ?? NoDiagramAtCaretMessage;
                    return;
                }

                var includeNotes = WalkthroughExportIncludeNotesCheckBox.IsChecked == true;
                var themeChoice = WalkthroughExportThemeComboBox.SelectedIndex; // 0 match preview, 1 light, 2 dark
                var dark = themeChoice == 2 || themeChoice <= 0 && PreviewTheme != ThemeMode.Light;
                var scale = WalkthroughPngPlanner.ClampScale(double.IsFinite(WalkthroughExportScaleNumberBox.Value) ? (int)System.Math.Round(WalkthroughExportScaleNumberBox.Value) : WalkthroughPngPlanner.DefaultScale);
                SaveWalkthroughSetting(WalkthroughExportFormatKey, pptx ? "pptx" : png ? "png" : "html");
                SaveWalkthroughSetting(WalkthroughIncludeNotesKey, includeNotes);
                SaveWalkthroughSetting(WalkthroughExportScaleKey, scale);

                var stem = Path.GetFileNameWithoutExtension(_tabService.ActiveTab?.FilePath);
                if (string.IsNullOrWhiteSpace(stem)) stem = "diagram";

                if (pptx)
                {
                    var path = await PickWalkthroughPptxPathAsync(document);
                    if (path == null) return;
                    await RunWalkthroughPptxExportAsync(document, source, path, scale, includeNotes, dark);
                }
                else if (png)
                {
                    var folderPicker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, SettingsIdentifier = "ExportWalkthroughPng" };
                    WinRT_InterOp.InitializeWithWindow(folderPicker, this);
                    folderPicker.FileTypeFilter.Add("*");
                    var folder = await folderPicker.PickSingleFolderAsync();
                    if (folder == null) return;
                    await RunWalkthroughPngExportAsync(document, source, stem!, folder.Path, scale, includeNotes, dark);
                }
                else
                {
                    var picker = new FileSavePicker
                    {
                        SettingsIdentifier = "ExportWalkthroughHtml",
                        SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                        SuggestedFileName = Path.GetFileNameWithoutExtension(WalkthroughHtmlBuilder.SuggestFileName(stem)) // "{stem}.walkthrough"
                    };
                    WinRT_InterOp.InitializeWithWindow(picker, this);
                    picker.FileTypeChoices.Add("HTML page", new List<string> { ".html" });
                    var file = await picker.PickSaveFileAsync();
                    if (file == null) return;
                    await RunWalkthroughHtmlExportAsync(document, file.Path, includeNotes, dark);
                }
                if (generated) _logger.LogInformation("Walkthrough export used automatic steps");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Walkthrough export failed: {ex.GetType().Name}", ex);
                WalkthroughExportStatusText.Text = "The walkthrough couldn't be exported.";
            }
            finally
            {
                deferral.Complete();
            }
        }

        private async Task RunWalkthroughHtmlExportAsync(WalkthroughDocument document, string path, bool includeNotes, bool dark)
        {
            BeginWalkthroughExport(indeterminate: true, "Rendering the diagram…");
            try
            {
                var svg = await GetDiagramSvgAtAsync(document.DiagramIndex);
                if (string.IsNullOrEmpty(svg))
                {
                    WalkthroughExportStatusText.Text = "The diagram isn't rendered in the preview yet.";
                    return;
                }
                var sanitized = SvgSanitizer.Sanitize(svg, SvgSanitizeProfile.Snapshot);
                if (!sanitized.Success || string.IsNullOrEmpty(sanitized.Svg))
                {
                    WalkthroughExportStatusText.Text = sanitized.Error ?? "The rendered diagram couldn't be prepared for export.";
                    return;
                }

                var title = string.IsNullOrWhiteSpace(document.Title) ? Path.GetFileNameWithoutExtension(path) : document.Title;
                var options = new WalkthroughExportOptions { Title = title, Theme = dark ? "dark" : "default", IncludeNotes = includeNotes, Dark = dark };
                var result = await Task.Run(() => WalkthroughHtmlBuilder.TryBuild(document, sanitized.Svg, options));
                if (!result.Success || result.Html == null)
                {
                    WalkthroughExportStatusText.Text = result.Error ?? "The walkthrough couldn't be built.";
                    return;
                }

                await WriteFileAtomicAsync(path, Encoding.UTF8.GetBytes(result.Html), _walkthroughExportCts?.Token ?? CancellationToken.None);
                WalkthroughExportStatusText.Text = $"Saved {Path.GetFileName(path)} ({document.Steps.Count} step(s)).";
                _logger.LogInformation($"Walkthrough HTML exported ({result.Bytes} bytes, {document.Steps.Count} steps)");
            }
            finally
            {
                EndWalkthroughExport();
            }
        }

        private async Task RunWalkthroughPngExportAsync(WalkthroughDocument document, string diagramSource, string stem, string folder, int scale, bool includeNotes, bool dark)
        {
            var frames = WalkthroughPngPlanner.Plan(document, stem, folder);
            BeginWalkthroughExport(indeterminate: false, $"Exporting {frames.Count} frame(s)…");
            var token = _walkthroughExportCts?.Token ?? CancellationToken.None;
            var written = 0;
            try
            {
                await EnsureAllDiagramsRenderedAsync();
                var theme = dark ? "dark" : "light";
                var preset = CurrentPreviewThemeConfig;
                var payload = WalkthroughController.BuildEnterPayloadJson(document, diagramSource, theme, preset.IsDefaultTheme ? null : preset, notesVisible: false);
                WalkthroughExportProgressBar.Maximum = System.Math.Max(1, frames.Count);

                foreach (var frame in frames)
                {
                    token.ThrowIfCancellationRequested();
                    WalkthroughExportStatusText.Text = $"Frame {frame.Index + 1} of {frames.Count}: {frame.Title}";

                    // The page computes the frame from the payload, so no walkthrough needs to be on screen
                    var frameJson = await GetWalkthroughFrameJsonAsync(frame.Index, payload, token);
                    var svg = ReadFrameSvg(frameJson);
                    if (string.IsNullOrEmpty(svg))
                    {
                        WalkthroughExportStatusText.Text = $"Frame {frame.Index + 1} couldn't be rendered.";
                        return;
                    }

                    var bytes = await _diagramExportService.RasterizeSvgToPngAsync(svg, scale, DiagramExportBackgroundHex);
                    await WriteFileAtomicAsync(frame.FullPath, bytes, token);
                    written++;
                    WalkthroughExportProgressBar.Value = written;
                }

                if (includeNotes)
                {
                    var notes = WalkthroughPngPlanner.BuildNotesMarkdown(document);
                    await WriteFileAtomicAsync(Path.Combine(folder, WalkthroughPngPlanner.NotesFileName(stem)), Encoding.UTF8.GetBytes(notes), token);
                }
                WalkthroughExportStatusText.Text = $"Saved {written} PNG frame(s) to {folder}.";
                _logger.LogInformation($"Walkthrough PNG sequence exported: {written} frame(s) at {scale}x");
            }
            catch (OperationCanceledException)
            {
                WalkthroughExportStatusText.Text = $"Export cancelled after {written} frame(s).";
            }
            finally
            {
                EndWalkthroughExport();
            }
        }

        /// <summary>The <c>svg</c> field of the page's <c>{svg, width, height}</c> JSON (or a bare SVG string).</summary>
        /// <summary>
        /// Calls window.getWalkthroughFrameSvg(index, payload). With no walkthrough on screen, the page's first call
        /// renders offscreen and returns a Promise, which ExecuteScriptAsync can't await (it serializes as "{}");
        /// later calls with the same payload return the JSON string, so non-string results are retried briefly.
        /// </summary>
        private async Task<string?> GetWalkthroughFrameJsonAsync(int index, string payload, CancellationToken token)
        {
            var script = $"window.getWalkthroughFrameSvg ? window.getWalkthroughFrameSvg({index}, {payload}) : null";
            for (var attempt = 0; attempt < 50; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var json = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(script);
                if (!string.IsNullOrEmpty(json) && json.TrimStart().StartsWith("\"", StringComparison.Ordinal))
                {
                    return JsonSerializer.Deserialize<string>(json);
                }
                if (json == "null") return null;
                await Task.Delay(100, token);
            }
            return null;
        }

        private static string? ReadFrameSvg(string? frameJson)
        {
            if (string.IsNullOrWhiteSpace(frameJson)) return null;
            var trimmed = frameJson.TrimStart();
            if (trimmed.StartsWith("<", StringComparison.Ordinal)) return frameJson;
            try
            {
                using var doc = JsonDocument.Parse(frameJson);
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("svg", out var svg) && svg.ValueKind == JsonValueKind.String
                    ? svg.GetString()
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private void BeginWalkthroughExport(bool indeterminate, string status)
        {
            _isWalkthroughExporting = true;
            _walkthroughExportCts?.Dispose();
            _walkthroughExportCts = new CancellationTokenSource();
            WalkthroughExportProgressBar.IsIndeterminate = indeterminate;
            WalkthroughExportProgressBar.Value = 0;
            WalkthroughExportProgressBar.Visibility = Visibility.Visible;
            WalkthroughExportStatusText.Text = status;
            UpdateWalkthroughExportUi();
        }

        private void EndWalkthroughExport()
        {
            _isWalkthroughExporting = false;
            WalkthroughExportProgressBar.Visibility = Visibility.Collapsed;
            UpdateWalkthroughExportUi();
        }

        /// <summary>Writes <paramref name="bytes"/> to a temp file beside <paramref name="path"/>, then moves it over (atomic replace).</summary>
        private static async Task WriteFileAtomicAsync(string path, byte[] bytes, CancellationToken ct)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, ct);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            }
        }

        #endregion

        #region Walkthrough settings

        private static object? ReadWalkthroughSetting(string key)
        {
            try
            {
                return PortableKeyValueStore.Instance.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void SaveWalkthroughSetting(string key, object value)
        {
            try
            {
                PortableKeyValueStore.Instance.Set(key, value);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Walkthrough setting {key} not saved: {ex.Message}");
            }
        }

        private static bool LoadWalkthroughBool(string key, bool fallback) => InspectorSettingsService.ReadBool(ReadWalkthroughSetting(key), fallback);

        private static double LoadWalkthroughDouble(string key, double fallback) => ReadWalkthroughSetting(key) switch
        {
            double d when double.IsFinite(d) => d,
            int i => i,
            long l => l,
            JsonElement { ValueKind: JsonValueKind.Number } e => e.GetDouble(),
            _ => fallback
        };

        #endregion
    }
}
