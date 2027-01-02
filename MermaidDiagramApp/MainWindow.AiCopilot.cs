// MainWindow.AiCopilot.cs
// Partial class for MainWindow: the v1.7 AI Diagram Copilot & Error Auto-Fixer (BYOK cloud providers or
// local Ollama). A right-docked panel (Ctrl+Shift+A, Tools > AI Diagram Copilot…, View > AI Copilot
// Panel, the toolbar toggle) with four modes: Generate, Explain, Refactor and Fix Error. "Fix with AI"
// (preview error banner, status bar) opens Fix Error mode for the reported diagram.
//
// Safety: API keys live only in IAiSecretStore (DPAPI). The PasswordBox is never bound: Save reads it
// into a local, clears it and hands the value to TrySetSecret. Nothing here logs prompts, sources,
// responses or keys (mode, provider, model, elapsed time and error kind only). AI output is untrusted:
// it is shown as a diff, scanned (AiOutputSafetyScanner, inside the copilot service), validated by the
// page (window.mddValidateMermaid) and applied only on Apply, as ONE undoable editor change through
// TryApplySourceEdit. A stale target ("The diagram changed since you asked. Run again.") is refused.
//
// Concurrency: one in-flight request (_aiRequestCts); a newer Run cancels the previous one; responses
// for an older RequestId are dropped. Closing the panel or the window cancels the request.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region AI Copilot: state

        private const string AiStaleMessage = "The diagram changed since you asked. Run again.";
        private const string AiNoDiagramMessage = "Put the cursor inside a Mermaid diagram first.";
        private const string AiNoErrorMessage = "There is no Mermaid error to fix.";

        /// <summary>What a request was asked about; Apply re-checks it against the current editor text.</summary>
        private sealed record AiRequestContext(string RequestId, Guid TabId, string FileName, AiCopilotMode Mode,
            int DiagramIndex, string OriginalSource, bool IsMarkdown, AiProviderKind Provider, string Model);

        /// <summary>The error a Fix Error request is about (from the page banner or the status bar).</summary>
        private sealed record AiFixContext(Guid TabId, int DiagramIndex, string Error, int? Line);

        private readonly AiCopilotSettingsService _aiSettings =
            ResolveAppService<AiCopilotSettingsService>() ?? new AiCopilotSettingsService();
        private readonly IAiSecretStore _aiSecretStore =
            ResolveAppService<IAiSecretStore>() ?? AiSecretStoreFactory.CreateDefault();

        private readonly HashSet<AiProviderKind> _aiSessionConsent = new();
        private bool _isAiCopilotOpen;
        private bool _isAiCopilotInitialized;
        private bool _isAiUiUpdating;
        private bool? _aiShowFixButtonCache;
        private double _aiPanelWidth = AiCopilotSettingsService.DefaultPanelWidth;
        private double _aiDragStartWidth;
        private AiCopilotMode _aiMode = AiCopilotMode.Generate;
        private string? _aiPreferredDiagramType;
        private AiFixContext? _aiFixContext;

        private CancellationTokenSource? _aiRequestCts;
        private CancellationTokenSource? _aiTestCts;
        private AiRequestContext? _aiCurrentRequest;
        private bool _aiPendingRunAfterConsent;

        private AiCopilotResult? _aiResult;
        private AiRequestContext? _aiResultContext;
        private bool _aiResultApplied;
        private bool _aiWarningsAcknowledged;
        private string? _aiValidationRequestId;

        #endregion

        #region AI Copilot: startup, open / close, layout

        /// <summary>
        /// Called from MainWindow_Loaded (before the WebView2 initialization). Restores the panel state
        /// and width, and moves a legacy plaintext ai-config.json key into the encrypted store on the
        /// thread pool. Never throws.
        /// </summary>
        private void InitializeAiCopilot()
        {
            try
            {
                _isAiUiUpdating = true;
                var kind = _aiSettings.LoadProvider();
                SelectAiProviderPickerItem(AiProviderComboBox, kind);
                LoadAiModelChoices(kind);
                InitializeAiStreamingUi();
                _aiMode = _aiSettings.LoadLastMode();
                AiModeSelectorBar.SelectedItem = GetAiModeItem(_aiMode);
                _isAiUiUpdating = false;

                UpdateAiModeUi();
                UpdateAiProviderUi();
                _aiPanelWidth = _aiSettings.LoadPanelWidth();
                AiSafetyTeachingTip.Target = AiApplyButton;

                _tabService.ActiveTabChanged += AiTabService_ActiveTabChanged;
                _aiSecretStore.Changed += AiSecretStore_Changed;
                _isAiCopilotInitialized = true;

                if (_aiSettings.LoadPanelOpen())
                {
                    SetAiCopilotOpen(true, focusPrompt: false, save: false);
                }

                // v2.0 import refresh checks (MainWindow.CodeImport.cs) start with the copilot (MainWindow_Loaded is unchanged)
                InitializeCodeImport();
            }
            catch (Exception ex)
            {
                _isAiUiUpdating = false;
                _logger.LogWarning($"AI Copilot could not be initialized: {ex.Message}");
            }

            // Legacy ai-config.json key → IAiSecretStore (idempotent, never throws, logs no key text)
            var store = _aiSecretStore;
            var settings = _aiSettings;
            _ = Task.Run(() =>
            {
                try
                {
                    var result = AiLegacyConfigMigrator.Migrate(AppEnvironment.LocalDataPath, store, settings);
                    if (result.Warning != null) _logger.LogWarning($"AI legacy settings: {result.Warning}");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"AI legacy settings not migrated: {ex.GetType().Name}");
                }
            });
        }

        /// <summary>Window close: cancels the request and the connection test, detaches handlers.</summary>
        private void CleanupAiCopilot()
        {
            try
            {
                _aiRequestCts?.Cancel();
                _aiTestCts?.Cancel();
                CleanupCodeImport();
                if (_isAiCopilotInitialized)
                {
                    _tabService.ActiveTabChanged -= AiTabService_ActiveTabChanged;
                    _aiSecretStore.Changed -= AiSecretStore_Changed;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"AI Copilot cleanup: {ex.Message}");
            }
        }

        /// <summary>Ctrl+Shift+A (window and forwarded from the preview).</summary>
        private void ToggleAiCopilot()
        {
            SetAiCopilotOpen(!_isAiCopilotOpen);
        }

        /// <summary>Tools > AI Diagram Copilot… (opens) and View > AI Copilot Panel (toggle item).</summary>
        private void AiCopilotMenuItem_Click(object sender, RoutedEventArgs e)
        {
            SetAiCopilotOpen(sender is ToggleMenuFlyoutItem toggle ? toggle.IsChecked : true);
        }

        private void AiCopilotToggleButton_Click(object sender, RoutedEventArgs e)
        {
            SetAiCopilotOpen(AiCopilotToggleButton.IsChecked == true);
        }

        private void AiCopilotClose_Click(object sender, RoutedEventArgs e)
        {
            SetAiCopilotOpen(false);
        }

        /// <summary>Help > AI Copilot Settings…: opens the panel, then its settings flyout.</summary>
        private void AiSettings_Click(object sender, RoutedEventArgs e)
        {
            SetAiCopilotOpen(true, focusPrompt: false);
            if (!IsAiCopilotVisible) return;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    AiSettingsFlyout.ShowAt(AiSettingsButton);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug($"AI settings flyout not shown: {ex.Message}");
                }
            });
        }

        private bool IsAiCopilotVisible => _isAiCopilotOpen && !_focusMode.IsActive && !_presentation.IsActive;

        private void SetAiCopilotOpen(bool open, bool focusPrompt = true, bool save = true)
        {
            if (!open && _isAiCopilotOpen)
            {
                // Closing the panel cancels the request
                _aiRequestCts?.Cancel();
            }

            _isAiCopilotOpen = open;
            AiCopilotToggleButton.IsChecked = open;
            AiPanelTool.IsChecked = open;
            if (save) _aiSettings.SavePanelOpen(open);

            ApplyAiCopilotLayout();
            if (!open) return;

            if (_focusMode.IsActive)
            {
                ShowToast("The AI Copilot opens when you leave Focus Mode");
                return;
            }

            UpdateAiContext();
            UpdateAiApplyState();
            if (focusPrompt)
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => AiPromptTextBox.Focus(FocusState.Programmatic));
            }
        }

        /// <summary>
        /// Shows the panel (column at the saved width) when open, and hides it (0 px, Collapsed) when
        /// closed or while Focus Mode / Presentation Mode hide it; their exit restores it.
        /// </summary>
        private void ApplyAiCopilotLayout()
        {
            try
            {
                var visible = IsAiCopilotVisible;
                var width = AiCopilotSettingsService.ClampPanelWidth(_aiPanelWidth);
                AiCopilotColumn.MinWidth = visible ? AiCopilotSettingsService.MinPanelWidth : 0;
                AiCopilotColumn.Width = new GridLength(visible ? width : 0);
                AiCopilotPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                AiCopilotSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"AI Copilot layout not applied: {ex.Message}");
            }
        }

        private void AiCopilotSplitter_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _aiDragStartWidth = AiCopilotColumn.ActualWidth > 0 ? AiCopilotColumn.ActualWidth : _aiPanelWidth;
            e.Handled = true;
        }

        /// <summary>Resizes the panel live (320–640 px); the handle is on its left edge.</summary>
        private void AiCopilotSplitter_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            _aiPanelWidth = AiCopilotSettingsService.ClampPanelWidth(_aiDragStartWidth - e.Cumulative.Translation.X);
            AiCopilotColumn.Width = new GridLength(_aiPanelWidth);
            e.Handled = true;
        }

        private void AiCopilotSplitter_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            _aiSettings.SavePanelWidth(_aiPanelWidth);
            e.Handled = true;
        }

        private void AiTabService_ActiveTabChanged(object? sender, TabChangedEventArgs e)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_isAiCopilotOpen) return;
                UpdateAiContext();
                UpdateAiApplyState();
            });
        }

        private void AiSecretStore_Changed(object? sender, EventArgs e)
        {
            DispatcherQueue.TryEnqueue(UpdateAiKeyStatus);
        }

        /// <summary>Esc inside the panel cancels a running request (the panel stays open).</summary>
        private void AiCopilotPanel_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape && _aiCurrentRequest != null && _aiRequestCts != null)
            {
                _aiRequestCts.Cancel();
                e.Handled = true;
            }
        }

        #endregion

        #region AI Copilot: provider, model, mode, chips, context

        // v2.0 (C5): picker items carry Tag="<EnumName>" and are mapped by tag (AiProviderUi.FromTag), never by index
        private AiProviderKind CurrentAiProvider =>
            AiProviderUi.FromTag(PickerItemTag(AiProviderComboBox.SelectedItem)) ?? _aiSettings.LoadProvider();

        private void AiProviderComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating || AiProviderUi.FromTag(PickerItemTag(AiProviderComboBox.SelectedItem)) is not { } kind) return;
            SelectAiProvider(kind);
        }

        private void SelectAiProvider(AiProviderKind kind)
        {
            _aiSettings.SaveProvider(kind);
            _isAiUiUpdating = true;
            try
            {
                SelectAiProviderPickerItem(AiProviderComboBox, kind);
                LoadAiModelChoices(kind);
                SelectAiProviderPickerItem(AiSettingsProviderRadio, kind);
            }
            finally
            {
                _isAiUiUpdating = false;
            }

            AiConsentInfoBar.IsOpen = false;
            _aiPendingRunAfterConsent = false;
            UpdateAiProviderUi();
            if (AiSettingsFlyout.IsOpen) PopulateAiSettingsFlyout();
        }

        private void LoadAiModelChoices(AiProviderKind kind)
        {
            AiModelComboBox.ItemsSource = AiProviderDefaults.GetSuggestedModels(kind).ToList();
            AiModelComboBox.Text = _aiSettings.LoadModel(kind);
        }

        private void UpdateAiProviderUi()
        {
            var kind = CurrentAiProvider;
            AiRefreshModelsButton.Visibility = kind is AiProviderKind.Ollama or AiProviderKind.LmStudio ? Visibility.Visible : Visibility.Collapsed;
            AiLocalNoteText.Visibility = kind != AiProviderKind.Offline && AiProviderUi.IsConsentExempt(kind, _aiSettings.LoadEndpoint(kind))
                ? Visibility.Visible
                : Visibility.Collapsed;
            UpdateAiProviderNotes(kind);
        }

        private void AiModelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating) return;
            if (AiModelComboBox.SelectedItem is string model && AiEndpointValidator.ValidateModel(model) == null)
            {
                _aiSettings.SaveModel(CurrentAiProvider, model);
            }
        }

        private void AiModelComboBox_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
        {
            var error = AiEndpointValidator.ValidateModel(args.Text);
            if (error != null)
            {
                AiStatusText.Text = error;
                args.Handled = true;
                return;
            }
            _aiSettings.SaveModel(CurrentAiProvider, args.Text.Trim());
        }

        /// <summary>The model typed or picked in the header (saved when valid), else the saved one.</summary>
        private string ResolveAiModel(AiProviderKind kind)
        {
            var typed = AiModelComboBox.Text?.Trim();
            if (!string.IsNullOrEmpty(typed) && AiEndpointValidator.ValidateModel(typed) == null)
            {
                if (!string.Equals(typed, _aiSettings.LoadModel(kind), StringComparison.Ordinal)) _aiSettings.SaveModel(kind, typed);
                return typed;
            }
            return _aiSettings.LoadModel(kind);
        }

        private AiProviderConfig BuildAiConfig(AiProviderKind kind) => _aiSettings.LoadConfig(kind) with { Model = ResolveAiModel(kind) };

        private SelectorBarItem GetAiModeItem(AiCopilotMode mode) => mode switch
        {
            AiCopilotMode.Explain => AiModeExplainItem,
            AiCopilotMode.Refactor => AiModeRefactorItem,
            AiCopilotMode.FixError => AiModeFixItem,
            _ => AiModeGenerateItem
        };

        private void AiModeSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating) return;
            var mode = sender.SelectedItem == AiModeExplainItem ? AiCopilotMode.Explain
                : sender.SelectedItem == AiModeRefactorItem ? AiCopilotMode.Refactor
                : sender.SelectedItem == AiModeFixItem ? AiCopilotMode.FixError
                : AiCopilotMode.Generate;
            SetAiMode(mode);
        }

        private void SetAiMode(AiCopilotMode mode)
        {
            if (_aiMode != mode) _aiPreferredDiagramType = null;
            _aiMode = mode;
            _aiSettings.SaveLastMode(mode);
            if (AiModeSelectorBar.SelectedItem != GetAiModeItem(mode))
            {
                _isAiUiUpdating = true;
                AiModeSelectorBar.SelectedItem = GetAiModeItem(mode);
                _isAiUiUpdating = false;
            }
            UpdateAiModeUi();
            UpdateAiContext();
        }

        private void UpdateAiModeUi()
        {
            AiRunButton.Content = _aiMode switch
            {
                AiCopilotMode.Explain => "Explain",
                AiCopilotMode.Refactor => "Refactor",
                AiCopilotMode.FixError => "Fix",
                _ => "Generate"
            };
            AiPromptTextBox.PlaceholderText = _aiMode switch
            {
                AiCopilotMode.Explain => "Focus on… (optional)",
                AiCopilotMode.Refactor => "What should change? e.g. 'group services by layer'",
                AiCopilotMode.FixError => "Extra hint (optional)",
                _ => "Describe the diagram, e.g. 'OAuth login flow with refresh tokens'"
            };

            var fixError = _aiMode == AiCopilotMode.FixError ? GetAiFixError() : null;
            AiFixErrorText.Text = fixError ?? string.Empty;
            AiFixErrorBorder.Visibility = _aiMode == AiCopilotMode.FixError ? Visibility.Visible : Visibility.Collapsed;
            AiRefactorPresetComboBox.Visibility = _aiMode == AiCopilotMode.Refactor ? Visibility.Visible : Visibility.Collapsed;
            if (_aiMode == AiCopilotMode.FixError && fixError == null) AiFixErrorText.Text = AiNoErrorMessage;

            BuildAiChips();
        }

        private static readonly (string Label, string Value)[] AiGenerateChips =
        {
            ("Flowchart", "flowchart"), ("Sequence", "sequence"), ("Class", "class"), ("ER", "er"),
            ("State", "state"), ("Architecture", "architecture"), ("Timeline", "timeline")
        };

        private static readonly (string Label, string Value)[] AiRefactorChips =
        {
            ("Simplify", "Simplify the diagram"), ("Add styling", "Add styling"), ("Left-to-right", "Lay it out left-to-right"),
            ("Group into subgraphs", "Group related nodes into subgraphs"), ("Rename ids to readable", "Rename ids to readable names"),
            ("Add labels to edges", "Add labels to edges")
        };

        private static readonly (string Label, string Value)[] AiExplainChips =
        {
            ("For a newcomer", "Explain it for a newcomer"), ("Key risks", "Point out the key risks"), ("Step by step", "Walk through it step by step")
        };

        private static readonly (string Label, string Value)[] AiFixChips =
        {
            ("Minimal fix only", "Make the minimal fix only"), ("Also tidy formatting", "Also tidy the formatting")
        };

        private void BuildAiChips()
        {
            AiQuickChipsPanel.Children.Clear();
            var chips = _aiMode switch
            {
                AiCopilotMode.Explain => AiExplainChips,
                AiCopilotMode.Refactor => AiRefactorChips,
                AiCopilotMode.FixError => AiFixChips,
                _ => AiGenerateChips
            };
            foreach (var (label, value) in chips)
            {
                var item = new AiChipItem(label, value);
                var button = new Button
                {
                    Content = item.Label,
                    Tag = item,
                    Padding = new Thickness(8, 2, 8, 2),
                    FontSize = 12
                };
                AutomationProperties.SetName(button, item.Label);
                button.Click += AiChip_Click;
                AiQuickChipsPanel.Children.Add(button);
            }
        }

        /// <summary>Generate chips pick the diagram type; the others add their text to the prompt.</summary>
        private void AiChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: AiChipItem chip }) return;
            if (_aiMode == AiCopilotMode.Generate)
            {
                _aiPreferredDiagramType = string.Equals(_aiPreferredDiagramType, chip.Value, StringComparison.Ordinal) ? null : chip.Value;
                AiStatusText.Text = _aiPreferredDiagramType == null ? "Any diagram type" : $"Diagram type: {chip.Label}";
                return;
            }

            var prompt = AiPromptTextBox.Text?.TrimEnd() ?? string.Empty;
            AiPromptTextBox.Text = prompt.Length == 0 ? chip.Value : $"{prompt}. {chip.Value}";
            AiPromptTextBox.Focus(FocusState.Programmatic);
            AiPromptTextBox.SelectionStart = AiPromptTextBox.Text.Length;
        }

        private string ActiveAiFileName => _tabService.ActiveTab?.FileName ?? "Untitled";

        /// <summary>The context line: "Diagram 2 of 3 · flowchart · line 14 · architecture.md".</summary>
        private void UpdateAiContext()
        {
            try
            {
                if (_aiMode == AiCopilotMode.Generate)
                {
                    AiContextText.Text = $"Inserts at the cursor in {ActiveAiFileName}";
                    return;
                }

                var text = string.Join("\n", CodeEditor.Lines);
                var isMarkdown = IsMarkdownContent(_currentContentType);
                var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
                var preferred = _aiMode == AiCopilotMode.FixError && _aiFixContext != null && _aiFixContext.TabId == _tabService.ActiveTab?.Id
                    ? _aiFixContext.DiagramIndex
                    : (int?)null;
                var block = FindAiTargetBlock(blocks, preferred);
                if (block == null)
                {
                    AiContextText.Text = $"No Mermaid diagram in {ActiveAiFileName}";
                    return;
                }

                var parts = new List<string> { $"Diagram {block.Index + 1} of {blocks.Count}", block.Type };
                var line = _aiMode == AiCopilotMode.FixError ? _aiFixContext?.Line : null;
                if (line is > 0) parts.Add($"line {line}");
                parts.Add(ActiveAiFileName);
                AiContextText.Text = string.Join(" · ", parts);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"AI context not updated: {ex.Message}");
            }
        }

        /// <summary>
        /// The diagram a request is about: <paramref name="preferredIndex"/> (Fix with AI), else the one
        /// holding the caret, else the nearest one above it, else the first.
        /// </summary>
        private DiagramBlock? FindAiTargetBlock(IReadOnlyList<DiagramBlock> blocks, int? preferredIndex)
        {
            if (blocks.Count == 0) return null;
            if (preferredIndex is int index) return index >= 0 && index < blocks.Count ? blocks[index] : null;

            var caretLine = System.Math.Max(0, CodeEditor.CurrentLineIndex) + 1;
            DiagramBlock? above = null;
            foreach (var block in blocks)
            {
                var first = block.IsMarkdownFence ? block.FenceLine : block.ContentStartLine;
                var last = block.CloseFenceLine ?? block.ContentEndLine;
                if (caretLine >= first && caretLine <= last) return block;
                if (first <= caretLine) above = block;
            }
            return above ?? blocks[0];
        }

        private static string GetBlockSource(IReadOnlyList<string> lines, DiagramBlock block)
        {
            if (block.ContentEndLine < block.ContentStartLine) return string.Empty;
            var count = System.Math.Min(block.ContentEndLine, lines.Count) - block.ContentStartLine + 1;
            return count <= 0 ? string.Empty : string.Join("\n", lines.Skip(block.ContentStartLine - 1).Take(count));
        }

        private string? GetAiFixError()
        {
            if (_aiFixContext != null && _aiFixContext.TabId == _tabService.ActiveTab?.Id) return _aiFixContext.Error;
            return _activeDiagnostic?.Summary;
        }

        #endregion

        #region AI Copilot: consent

        // v2.0: Offline, and loopback Ollama / LM Studio, never ask (AiProviderUi.IsConsentExempt)
        private bool NeedsAiConsent(AiProviderConfig config) =>
            !AiProviderUi.IsConsentExempt(config.Kind, config.Endpoint)
            && !_aiSessionConsent.Contains(config.Kind)
            && !_aiSettings.IsProviderConsented(config.Kind);

        private void ShowAiConsent(AiProviderConfig config)
        {
            var name = AiProviderDefaults.GetDisplayName(config.Kind);
            var host = Uri.TryCreate(config.Endpoint, UriKind.Absolute, out var uri) ? uri.Host : config.Endpoint;
            AiConsentInfoBar.Message = AiProviderDefaults.RequiresApiKey(config.Kind)
                ? $"Your diagram text and prompt will be sent to {name} ({host}). Keys are stored encrypted on this PC."
                : $"Your diagram text and prompt will be sent to {name} ({host}).";
            AiConsentAlwaysButton.Content = $"Don't ask again for {name}";
            AiConsentInfoBar.IsOpen = true;
            AiStatusText.Text = "Confirm to send the request";
        }

        private void AiConsentContinue_Click(object sender, RoutedEventArgs e)
        {
            _aiSessionConsent.Add(CurrentAiProvider);
            ContinueAfterAiConsent();
        }

        private void AiConsentAlways_Click(object sender, RoutedEventArgs e)
        {
            var kind = CurrentAiProvider;
            _aiSessionConsent.Add(kind);
            _aiSettings.AddConsentedProvider(kind);
            ContinueAfterAiConsent();
        }

        private void ContinueAfterAiConsent()
        {
            AiConsentInfoBar.IsOpen = false;
            AiStatusText.Text = string.Empty;
            if (_aiPendingRunAfterConsent)
            {
                _aiPendingRunAfterConsent = false;
                RunAiRequest();
            }
        }

        #endregion

        #region AI Copilot: run / cancel

        private void AiRun_Click(object sender, RoutedEventArgs e) => RunAiRequest();

        private void AiCancel_Click(object sender, RoutedEventArgs e) => _aiRequestCts?.Cancel();

        /// <summary>Ctrl+Enter in the prompt box runs the current mode.</summary>
        private void AiPromptTextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter && IsKeyDown(VirtualKey.Control) && !IsKeyDown(VirtualKey.Menu))
            {
                e.Handled = true;
                RunAiRequest();
            }
        }

        private void AiStatusAction_Click(object sender, RoutedEventArgs e)
        {
            AiStatusInfoBar.IsOpen = false;
            if (AiStatusActionButton.Tag is "settings")
            {
                AiSettings_Click(sender, e);
            }
            else
            {
                RunAiRequest();
            }
        }

        /// <summary>True when Run would send without asking anything (used by Fix with AI's auto-run).</summary>
        private bool IsAiReadyToAutoRun()
        {
            var kind = CurrentAiProvider;
            var config = BuildAiConfig(kind);
            if (!config.Validate().IsValid) return false;
            if (AiProviderDefaults.RequiresApiKey(kind) && !_aiSecretStore.HasSecret(kind)) return false;
            return !NeedsAiConsent(config);
        }

        private async void RunAiRequest()
        {
            try
            {
                await RunAiRequestAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"AI request failed: {ex.GetType().Name}");
                SetAiRunning(false);
                ShowAiError(AiErrorKind.None, AiDiagramCopilotService.UnexpectedMessage);
            }
        }

        private async Task RunAiRequestAsync()
        {
            if (_isClosed) return;
            AiStatusInfoBar.IsOpen = false;

            var kind = CurrentAiProvider;
            var config = BuildAiConfig(kind);
            var validation = config.Validate();
            if (!validation.IsValid)
            {
                ShowAiError(AiErrorKind.InvalidConfig, validation.Error ?? "Check the AI Copilot settings.");
                return;
            }

            if (NeedsAiConsent(config))
            {
                _aiPendingRunAfterConsent = true;
                ShowAiConsent(config);
                return;
            }

            var active = _tabService.ActiveTab;
            var text = string.Join("\n", CodeEditor.Lines);
            var isMarkdown = IsMarkdownContent(_currentContentType);
            var prompt = AiPromptTextBox.Text ?? string.Empty;
            var diagramIndex = -1;
            var original = string.Empty;
            string? fixError = null;
            int? fixLine = null;

            if (_aiMode != AiCopilotMode.Generate)
            {
                int? preferred = null;
                if (_aiMode == AiCopilotMode.FixError)
                {
                    if (_aiFixContext != null && _aiFixContext.TabId == active?.Id)
                    {
                        preferred = _aiFixContext.DiagramIndex;
                        fixError = _aiFixContext.Error;
                        fixLine = _aiFixContext.Line;
                    }
                    else if (_activeDiagnostic is { } diagnostic)
                    {
                        preferred = diagnostic.DiagramIndex;
                        fixError = diagnostic.Summary;
                        fixLine = diagnostic.MermaidLine;
                    }
                    else
                    {
                        AiStatusText.Text = AiNoErrorMessage;
                        return;
                    }
                }

                var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
                var block = FindAiTargetBlock(blocks, preferred);
                if (block == null)
                {
                    AiStatusText.Text = AiNoDiagramMessage;
                    return;
                }
                diagramIndex = block.Index;
                original = GetBlockSource(CodeEditor.Lines.ToList(), block);
            }

            // One request at a time: a new Run cancels the previous one
            _aiRequestCts?.Cancel();
            _aiRequestCts?.Dispose();
            var cts = new CancellationTokenSource();
            _aiRequestCts = cts;

            var requestId = Guid.NewGuid().ToString("N");
            var context = new AiRequestContext(requestId, active?.Id ?? Guid.Empty, ActiveAiFileName, _aiMode, diagramIndex,
                original, isMarkdown, kind, config.Model);
            _aiCurrentRequest = context;

            ClearAiResult();
            SetAiRunning(true);
            AiStatusText.Text = kind == AiProviderKind.Offline ? "Applying built-in rules…" : $"Waiting for {config.Model}…";

            var key = AiProviderDefaults.RequiresApiKey(kind) ? _aiSecretStore.GetSecret(kind) : null;
            var client = AiProviderClientFactory.Create(config, key);
            AiCopilotResult result;
            try
            {
                var service = new AiDiagramCopilotService(client, config, TimeProvider.System,
                    hasApiKey: key != null, knownSecrets: new[] { key ?? string.Empty })
                {
                    // v2.0: live streaming (AiCopilot.StreamResponses); partial text is only ever previewed, never applied
                    StreamResponses = _aiSettings.LoadStreamResponses()
                };
                var request = BuildAiCopilotRequest(context.Mode, original, prompt, fixError, fixLine);
                result = await service.RunAsync(request, CreateAiStreamProgress(context), cts.Token);
            }
            finally
            {
                (client as IDisposable)?.Dispose();
            }

            // A newer request (or a closed window) supersedes this one
            if (_isClosed || !ReferenceEquals(_aiCurrentRequest, context)) return;
            _aiCurrentRequest = null;
            SetAiRunning(false);
            EndAiStreamPreview(result);

            _logger.LogInformation(string.Create(CultureInfo.InvariantCulture,
                $"AI Copilot {context.Mode} via {context.Provider} ({LogSanitizer.Sanitize(context.Model, 64)}): {result.ErrorKind}, {result.Elapsed.TotalSeconds:0.0} s"));
            ShowAiResult(result, context);
        }

        private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        private void SetAiRunning(bool running)
        {
            AiCancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            AiProgressRing.IsActive = running;
            AiProgressRing.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

        #region AI Copilot: results

        private void ClearAiResult()
        {
            _aiResult = null;
            _aiResultContext = null;
            _aiResultApplied = false;
            _aiWarningsAcknowledged = false;
            _aiValidationRequestId = null;

            AiStatusInfoBar.IsOpen = false;
            AiResultHeaderPanel.Visibility = Visibility.Collapsed;
            AiAppliedText.Visibility = Visibility.Collapsed;
            AiSafetyWarningsBorder.Visibility = Visibility.Collapsed;
            AiSafetyWarningsText.Text = string.Empty;
            AiExplanationText.Blocks.Clear();
            AiExplanationText.Visibility = Visibility.Collapsed;
            AiDiffList.ItemsSource = null;
            AiDiffBorder.Visibility = Visibility.Collapsed;
            AiDiffSummaryText.Text = string.Empty;
            AiValidationBadge.Text = string.Empty;
            ClearAiStreamingResult();

            AiApplyButton.Content = "Apply to Editor";
            AiApplyButton.IsEnabled = false;
            AiInsertNewTabButton.IsEnabled = false;
            AiSideBySideButton.IsEnabled = false;
            AiCopyButton.IsEnabled = false;
            AiInsertExplanationButton.Visibility = Visibility.Collapsed;
            AiDiscardButton.Content = "Discard";
            AiDiscardButton.IsEnabled = false;
        }

        private void ShowAiError(AiErrorKind kind, string message)
        {
            var settingsAction = kind is AiErrorKind.Unauthorized or AiErrorKind.InvalidConfig or AiErrorKind.MissingKey or AiErrorKind.Forbidden;
            AiStatusInfoBar.Severity = kind is AiErrorKind.Unchanged or AiErrorKind.EmptyResult or AiErrorKind.ContentFiltered
                ? InfoBarSeverity.Warning
                : InfoBarSeverity.Error;
            AiStatusInfoBar.Title = kind switch
            {
                AiErrorKind.MissingKey => "API key needed",
                AiErrorKind.Unauthorized => "Key rejected",
                AiErrorKind.InvalidConfig => "Check the settings",
                AiErrorKind.RateLimited => "Rate limited",
                AiErrorKind.Timeout => "Timed out",
                AiErrorKind.Network => "Network error",
                AiErrorKind.Unchanged => "No changes",
                _ => "AI request failed"
            };
            // Provider messages are redacted by the clients and the copilot service; sanitize again for display
            AiStatusInfoBar.Message = AiSecretRedactor.Redact(LogSanitizer.Sanitize(message, 300));
            AiStatusActionButton.Content = settingsAction ? "Open settings" : "Try again";
            AiStatusActionButton.Tag = settingsAction ? "settings" : "retry";
            AiStatusInfoBar.IsOpen = true;
            AiStatusText.Text = string.Empty;
        }

        private void ShowAiResult(AiCopilotResult result, AiRequestContext context)
        {
            if (!result.Success)
            {
                if (result.ErrorKind == AiErrorKind.Cancelled)
                {
                    AiStatusText.Text = "Cancelled";
                    return;
                }
                ShowAiError(result.ErrorKind, result.ErrorMessage ?? AiDiagramCopilotService.UnexpectedMessage);
                return;
            }

            _aiResult = result;
            _aiResultContext = context;
            AiStatusText.Text = string.Create(CultureInfo.InvariantCulture, $"Done in {result.Elapsed.TotalSeconds:0.0} s");
            AiDiscardButton.IsEnabled = true;
            AiCopyButton.IsEnabled = true;

            if (context.Mode == AiCopilotMode.Explain)
            {
                BuildAiExplanation(result);
                AiInsertExplanationButton.Visibility = context.IsMarkdown && context.DiagramIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            // Generate / Refactor / Fix: diff, warnings, prose, validation
            var lines = result.DiffLines.Count > 0
                ? result.DiffLines
                : MarkdownDiffService.ComputeDiff(result.OriginalSource, result.ProposedSource, "Current", "Proposed").Lines;
            AiDiffList.ItemsSource = lines.Select(line => new AiDiffLineItem(line)).ToList();
            AiDiffBorder.Visibility = Visibility.Visible;
            ShowAiDiffReview(result, context);

            var added = result.DiffSummary?.AddedLines ?? lines.Count(l => l.Kind == DiffLineKind.Added);
            var removed = result.DiffSummary?.RemovedLines ?? lines.Count(l => l.Kind == DiffLineKind.Removed);
            AiDiffSummaryText.Text = string.Create(CultureInfo.InvariantCulture, $"+{added} −{removed} lines");
            AiResultHeaderPanel.Visibility = Visibility.Visible;

            var warnings = result.SafetyWarnings.Concat(result.Warnings).Distinct(StringComparer.Ordinal).ToList();
            if (warnings.Count > 0)
            {
                AiSafetyWarningsText.Text = string.Join("\n", warnings.Select(w => "⚠ " + w));
                AiSafetyWarningsBorder.Visibility = Visibility.Visible;
            }

            if (!string.IsNullOrWhiteSpace(result.Explanation))
            {
                AiExplanationText.Blocks.Add(MakeAiParagraph(result.Explanation.Trim(), bold: false));
                AiExplanationText.Visibility = Visibility.Visible;
            }

            var safetyCount = result.SafetyWarnings.Count;
            var verb = context.Mode == AiCopilotMode.Generate ? "Insert at Cursor" : "Apply to Editor";
            AiApplyButton.Content = safetyCount > 0
                ? string.Create(CultureInfo.InvariantCulture, $"Apply ({safetyCount} warning{(safetyCount == 1 ? string.Empty : "s")})")
                : verb;
            AiInsertNewTabButton.IsEnabled = true;
            AiSideBySideButton.IsEnabled = true;
            UpdateAiApplyState();

            _ = ValidateAiProposalAsync(context.RequestId, result.ProposedSource);
        }

        /// <summary>Apply is available only on the tab the request was about ("Switch back to {file} to apply").</summary>
        private void UpdateAiApplyState()
        {
            var result = _aiResult;
            var context = _aiResultContext;
            if (result == null || context == null || context.Mode == AiCopilotMode.Explain || _aiResultApplied)
            {
                AiApplyButton.IsEnabled = false;
                AiApplySelectedHunksButton.IsEnabled = false;
                return;
            }

            var sameTab = _tabService.ActiveTab?.Id == context.TabId;
            AiApplyButton.IsEnabled = sameTab;
            AiApplySelectedHunksButton.IsEnabled = sameTab && AiApplySelectedHunksButton.Visibility == Visibility.Visible;
            ToolTipService.SetToolTip(AiApplyButton, sameTab ? null : $"Switch back to {context.FileName} to apply");
            if (!sameTab) AiStatusText.Text = $"Switch back to {context.FileName} to apply";
        }

        private void BuildAiExplanation(AiCopilotResult result)
        {
            AiExplanationText.Blocks.Clear();
            var explanation = result.StructuredExplanation;
            if (explanation == null)
            {
                AiExplanationText.Blocks.Add(MakeAiParagraph(result.Explanation, bold: false));
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(explanation.Overview)) AiExplanationText.Blocks.Add(MakeAiParagraph(explanation.Overview, bold: false));
                AddAiBulletSection("Key components", explanation.Components);
                AddAiBulletSection("Flow & relationships", explanation.Relationships);
                if (!string.IsNullOrWhiteSpace(explanation.Notes))
                {
                    AiExplanationText.Blocks.Add(MakeAiParagraph("Notes", bold: true));
                    AiExplanationText.Blocks.Add(MakeAiParagraph(explanation.Notes!, bold: false));
                }
            }
            AiExplanationText.Visibility = Visibility.Visible;
        }

        private void AddAiBulletSection(string title, IReadOnlyList<string> items)
        {
            if (items.Count == 0) return;
            AiExplanationText.Blocks.Add(MakeAiParagraph(title, bold: true));
            foreach (var item in items)
            {
                AiExplanationText.Blocks.Add(MakeAiParagraph("• " + item, bold: false));
            }
        }

        private static Paragraph MakeAiParagraph(string text, bool bold)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, bold ? 8 : 0, 0, 4) };
            var run = new Run { Text = text ?? string.Empty };
            if (bold)
            {
                var strong = new Bold();
                strong.Inlines.Add(run);
                paragraph.Inlines.Add(strong);
            }
            else
            {
                paragraph.Inlines.Add(run);
            }
            return paragraph;
        }

        private void AiDiscard_Click(object sender, RoutedEventArgs e)
        {
            ClearAiResult();
            AiStatusText.Text = string.Empty;
            AiPromptTextBox.Focus(FocusState.Programmatic);
        }

        private async void AiCopy_Click(object sender, RoutedEventArgs e)
        {
            var result = _aiResult;
            if (result == null) return;
            try
            {
                var text = result.Mode == AiCopilotMode.Explain
                    ? result.StructuredExplanation?.RawMarkdown ?? result.Explanation
                    : result.ProposedSource;
                var ok = await _clipboardService.CopyTextToClipboardAsync(text);
                AiStatusText.Text = ok ? "Copied" : "Couldn't copy to the clipboard";
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"AI result not copied: {ex.GetType().Name}");
            }
        }

        private void AiInsertNewTab_Click(object sender, RoutedEventArgs e)
        {
            var result = _aiResult;
            if (result == null || string.IsNullOrEmpty(result.ProposedSource)) return;
            _ = OpenSourceInNewTabAsync(result.ProposedSource, ContentType.Mermaid, "AI diagram opened in a new tab (not saved yet)");
        }

        #endregion

        #region AI Copilot: validation round-trip

        /// <summary>Asks the page to parse the proposal with Mermaid 13 (nothing is rendered); see HandleMermaidValidation.</summary>
        private async Task ValidateAiProposalAsync(string requestId, string code)
        {
            _aiValidationRequestId = requestId;
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
                {
                    AiValidationBadge.Text = "Not checked (the preview is loading)";
                    return;
                }
                AiValidationBadge.Text = "Checking with Mermaid 13…";
                await PreviewBrowser.ExecuteScriptAsync(
                    $"window.mddValidateMermaid && window.mddValidateMermaid({JsonSerializer.Serialize(requestId)}, {JsonSerializer.Serialize(code)})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"AI proposal not validated: {ex.Message}");
                AiValidationBadge.Text = "Not checked";
            }
        }

        /// <summary>The page's mermaidValidation reply; replies for an older result are ignored.</summary>
        private void HandleMermaidValidation(WebMessage message)
        {
            var reply = WorkspaceWebMessages.ReadMermaidValidation(message);
            if (reply == null || _aiResult == null || !string.Equals(reply.RequestId, _aiValidationRequestId, StringComparison.Ordinal)) return;

            if (reply.Ok)
            {
                AiValidationBadge.Text = "✓ Parses with Mermaid 13";
                return;
            }

            var error = LogSanitizer.Sanitize(reply.Error ?? "syntax error", 300);
            AiValidationBadge.Text = _aiResultContext?.Mode == AiCopilotMode.FixError
                ? $"✗ Still invalid: {error} · Try again"
                : $"✗ Mermaid reports: {error}";
        }

        #endregion

        #region AI Copilot: apply

        private void AiApply_Click(object sender, RoutedEventArgs e)
        {
            var result = _aiResult;
            if (result == null || _aiResultApplied) return;

            // Warnings never block Apply; they are listed once before the first one
            if (result.SafetyWarnings.Count > 0 && !_aiWarningsAcknowledged)
            {
                _aiWarningsAcknowledged = true;
                AiSafetyTeachingTip.Subtitle = string.Join("\n", result.SafetyWarnings.Select(w => "⚠ " + w));
                AiSafetyTeachingTip.IsOpen = true;
                return;
            }
            ApplyAiResult();
        }

        private void AiSafetyTeachingTip_ActionButtonClick(TeachingTip sender, object args)
        {
            sender.IsOpen = false;
            ApplyAiResult();
        }

        /// <summary>
        /// Applies the proposal as ONE editor change (TryApplySourceEdit = one TextControlBox undo step):
        /// Fix / Refactor replace only the target diagram's content lines (refused when they changed since
        /// the request); Generate inserts at the cursor (MermaidInsertionPlanner.PlanInsert).
        /// </summary>
        private void ApplyAiResult(string? proposedOverride = null)
        {
            var result = _aiResult;
            var context = _aiResultContext;
            if (result == null || context == null || _aiResultApplied || context.Mode == AiCopilotMode.Explain) return;

            if (_tabService.ActiveTab?.Id != context.TabId)
            {
                AiStatusText.Text = $"Switch back to {context.FileName} to apply";
                return;
            }

            try
            {
                var lines = CodeEditor.Lines.ToList();
                SourceEdit? edit;
                int revealLine;
                if (context.Mode == AiCopilotMode.Generate)
                {
                    var text = string.Join("\n", lines);
                    var (caretLine, caretColumn) = GetAiCaret();
                    var plan = MermaidInsertionPlanner.PlanInsert(text, IsMarkdownContent(_currentContentType), caretLine, caretColumn,
                        proposedOverride ?? result.ProposedSource, isFullDiagram: true, requiredKind: null, selectionLines: GetAiSelectionLines(text));
                    if (!plan.Success || plan.Edit == null)
                    {
                        AiStatusText.Text = plan.Error ?? "The diagram couldn't be inserted here.";
                        ShowToast(AiStatusText.Text);
                        return;
                    }
                    edit = plan.Edit;
                    revealLine = plan.CaretLineAfter;
                }
                else
                {
                    edit = BuildAiReplaceEdit(lines, context, proposedOverride ?? result.ProposedSource);
                    revealLine = edit?.StartLine ?? 0;
                }

                if (edit == null || !TryApplySourceEdit(edit, out _))
                {
                    AiStatusText.Text = AiStaleMessage;
                    ShowToast(AiStaleMessage);
                    return;
                }

                RecordSourceEditInJournal(edit, lines);
                if (revealLine > 0) RevealSourceLine(revealLine);
                _aiResultApplied = true;
                AiApplyButton.IsEnabled = false;
                AiApplySelectedHunksButton.IsEnabled = false;
                AiAppliedText.Visibility = Visibility.Visible;
                AiDiscardButton.Content = "New request";
                AiStatusText.Text = "Applied";
                ShowToast("AI change applied. Press Ctrl+Z to undo.");
                _logger.LogInformation($"AI Copilot {context.Mode} applied");
            }
            catch (Exception ex)
            {
                _logger.LogError($"AI change not applied: {ex.Message}", ex);
                AiStatusText.Text = "The change couldn't be applied.";
            }
        }

        /// <summary>
        /// The replacement of the target diagram's content lines, located again in the CURRENT text
        /// (other edits may have moved it); null when the diagram no longer reads as it did.
        /// </summary>
        private static SourceEdit? BuildAiReplaceEdit(IReadOnlyList<string> lines, AiRequestContext context, string proposed)
        {
            var blocks = MermaidElementLocator.EnumerateBlocks(string.Join("\n", lines), context.IsMarkdown);
            if (context.DiagramIndex < 0 || context.DiagramIndex >= blocks.Count) return null;
            var block = blocks[context.DiagramIndex];
            if (!string.Equals(GetBlockSource(lines, block), context.OriginalSource, StringComparison.Ordinal)) return null;

            var start = block.ContentStartLine;
            var count = block.ContentEndLine >= block.ContentStartLine ? block.ContentEndLine - block.ContentStartLine + 1 : 0;
            if (start < 1 || start - 1 + count > lines.Count) return null;
            var oldLines = lines.Skip(start - 1).Take(count).ToList();
            var newLines = proposed.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            return new SourceEdit(start, count, newLines, oldLines);
        }

        /// <summary>1-based caret line and column for MermaidInsertionPlanner.</summary>
        private (int Line, int Column) GetAiCaret()
        {
            if (CodeEditor.CursorPosition is { } cursor) return (cursor.LineNumber + 1, cursor.CharacterPosition + 1);
            return (System.Math.Max(0, CodeEditor.CurrentLineIndex) + 1, 1);
        }

        /// <summary>The selected lines (1-based, inclusive), or null without a selection.</summary>
        private (int StartLine, int EndLine)? GetAiSelectionLines(string text)
        {
            if (!CodeEditor.HasSelection || CodeEditor.CalculateSelectionPosition() is not { Length: > 0 } selection) return null;
            var start = System.Math.Clamp(selection.Index, 0, text.Length);
            var end = System.Math.Clamp(selection.Index + selection.Length, start, text.Length);
            var startLine = 1 + CountNewlines(text, 0, start);
            var endLine = 1 + CountNewlines(text, 0, end > start && text[end - 1] == '\n' ? end - 1 : end);
            return (startLine, System.Math.Max(startLine, endLine));
        }

        private static int CountNewlines(string text, int start, int end)
        {
            var count = 0;
            for (var i = start; i < end; i++)
            {
                if (text[i] == '\n') count++;
            }
            return count;
        }

        /// <summary>Explain in a Markdown file: the explanation below the diagram's closing fence (one undo step).</summary>
        private void AiInsertExplanation_Click(object sender, RoutedEventArgs e)
        {
            var result = _aiResult;
            var context = _aiResultContext;
            if (result == null || context == null || context.Mode != AiCopilotMode.Explain) return;
            if (_tabService.ActiveTab?.Id != context.TabId)
            {
                AiStatusText.Text = $"Switch back to {context.FileName} to insert";
                return;
            }

            var lines = CodeEditor.Lines.ToList();
            var blocks = MermaidElementLocator.EnumerateBlocks(string.Join("\n", lines), context.IsMarkdown);
            var block = context.DiagramIndex >= 0 && context.DiagramIndex < blocks.Count ? blocks[context.DiagramIndex] : null;
            if (block?.CloseFenceLine is not int close || close > lines.Count)
            {
                AiStatusText.Text = AiStaleMessage;
                return;
            }

            // Replace the closing fence with itself + a blank line + the explanation
            var markdown = (result.StructuredExplanation?.RawMarkdown ?? result.Explanation).Replace("\r\n", "\n").Trim();
            var newLines = new List<string> { lines[close - 1], string.Empty };
            newLines.AddRange(markdown.Split('\n'));
            var edit = new SourceEdit(close, 1, newLines, new[] { lines[close - 1] });
            if (!TryApplySourceEdit(edit, out _))
            {
                AiStatusText.Text = AiStaleMessage;
                return;
            }
            RevealSourceLine(close + 2);
            AiInsertExplanationButton.Visibility = Visibility.Collapsed;
            ShowToast("Explanation inserted. Press Ctrl+Z to undo.");
        }

        /// <summary>The proposal side by side (current | proposed); primary applies it.</summary>
        private async void AiSideBySide_Click(object sender, RoutedEventArgs e)
        {
            var result = _aiResult;
            if (result == null || IsContentDialogOpen()) return;
            try
            {
                var diff = MarkdownDiffService.ComputeDiff(result.OriginalSource, result.ProposedSource, "Current", "Proposed");
                AiSideBySideList.ItemsSource = MarkdownDiffService.BuildSideBySideRows(diff).Select(row => new AiSideBySideRowItem(row)).ToList();
                AiDiffReviewDialog.IsPrimaryButtonEnabled = AiApplyButton.IsEnabled;
                AiDiffReviewDialog.PrimaryButtonText = result.Mode == AiCopilotMode.Generate ? "Insert at Cursor" : "Apply to Editor";
                var choice = await PrepareDialog(AiDiffReviewDialog).ShowAsync();
                AiSideBySideList.ItemsSource = null;
                if (choice == ContentDialogResult.Primary)
                {
                    ApplyAiResult();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"AI side-by-side review failed: {ex.Message}", ex);
            }
        }

        #endregion

        #region AI Copilot: Fix with AI

        private bool IsAiFixButtonEnabled() => _aiShowFixButtonCache ??= _aiSettings.LoadShowFixButton();

        /// <summary>window.setAiFixAvailable(bool): shows or hides the page's "Fix with AI" banner buttons.</summary>
        private async Task PushAiFixAvailableAsync()
        {
            try
            {
                if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return;
                await PreviewBrowser.ExecuteScriptAsync(
                    $"window.setAiFixAvailable && window.setAiFixAvailable({(IsAiFixButtonEnabled() ? "true" : "false")})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"setAiFixAvailable not pushed: {ex.Message}");
            }
        }

        /// <summary>
        /// The page's "Fix with AI" banner button. The docId must be the active tab; the diagnostic is
        /// recomputed from the current editor text (as BuildDiagnostic does).
        /// </summary>
        private void HandleAiFixRequest(WebMessage message)
        {
            var request = WorkspaceWebMessages.ReadAiFixRequest(message);
            var docId = request?.DocId;
            if (request == null || _isClosed || _presentation.IsActive) return;
            var active = _tabService.ActiveTab;
            if (active == null || !string.Equals(docId, active.Id.ToString("N"), StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogDebug("Fix with AI for another document ignored");
                return;
            }

            var isStandalone = _currentContentType == ContentType.Mermaid || request.FenceLine <= 0;
            var diagnostic = MermaidErrorDiagnosticParser.Diagnose(CodeEditor.Text, isStandalone, request.DiagramIndex, request.Error, request.FenceLine);
            OpenAiFix(request.DiagramIndex, request.Error, diagnostic?.MermaidLine ?? request.Line);
        }

        /// <summary>Status bar "Fix with AI" (next to the diagnostic indicator).</summary>
        private void StatusFixWithAi_Click(object sender, RoutedEventArgs e)
        {
            var diagnostic = _activeDiagnostic;
            if (diagnostic == null) return;
            OpenAiFix(diagnostic.DiagramIndex, diagnostic.Summary, diagnostic.MermaidLine);
        }

        /// <summary>
        /// Opens the panel in Fix Error mode for the diagram; runs at once when the provider is
        /// configured and consented (or local Ollama), otherwise waits for Run.
        /// </summary>
        private void OpenAiFix(int diagramIndex, string error, int? line)
        {
            var active = _tabService.ActiveTab;
            if (active == null) return;
            var trimmed = error.Length > AiDiagramCopilotService.MaxErrorChars ? error[..AiDiagramCopilotService.MaxErrorChars] : error;
            _aiFixContext = new AiFixContext(active.Id, diagramIndex, trimmed, line);

            SetAiCopilotOpen(true, focusPrompt: false);
            AiPromptTextBox.Text = string.Empty;
            SetAiMode(AiCopilotMode.FixError);
            if (!IsAiCopilotVisible) return;

            if (IsAiReadyToAutoRun())
            {
                RunAiRequest();
            }
            else
            {
                AiStatusText.Text = "Press Fix to send the diagram";
                AiRunButton.Focus(FocusState.Programmatic);
            }
        }

        #endregion

        #region AI Copilot: settings flyout

        private void AiSettingsFlyout_Opening(object sender, object e) => PopulateAiSettingsFlyout();

        private void PopulateAiSettingsFlyout()
        {
            var kind = CurrentAiProvider;
            _isAiUiUpdating = true;
            try
            {
                SelectAiProviderPickerItem(AiSettingsProviderRadio, kind);
                AiEndpointTextBox.Text = _aiSettings.LoadEndpoint(kind);
                AiEndpointTextBox.Visibility = AiProviderUi.ShowsEndpoint(kind) ? Visibility.Visible : Visibility.Collapsed;
                AiStreamToggle.IsOn = _aiSettings.LoadStreamResponses();
                AiApiKeyPasswordBox.Password = string.Empty;
                AiApiKeyPanel.Visibility = AiProviderDefaults.RequiresApiKey(kind) ? Visibility.Visible : Visibility.Collapsed;
                AiTimeoutNumberBox.Value = _aiSettings.LoadTimeoutSeconds(kind);
                AiTemperatureSlider.Value = _aiSettings.LoadTemperature();
                AiShowFixButtonToggle.IsOn = IsAiFixButtonEnabled();
                AiTestConnectionInfoBar.IsOpen = false;
            }
            finally
            {
                _isAiUiUpdating = false;
            }
            ShowAiEndpointValidation(kind, AiEndpointTextBox.Text);
            UpdateAiKeyStatus();
        }

        private void AiSettingsProviderRadio_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating || AiProviderUi.FromTag(PickerItemTag(AiSettingsProviderRadio.SelectedItem)) is not { } kind) return;
            SelectAiProvider(kind);
        }

        private void AiEndpointTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating) return;
            ShowAiEndpointValidation(CurrentAiProvider, AiEndpointTextBox.Text);
        }

        private void AiEndpointTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            var kind = CurrentAiProvider;
            var endpoint = AiEndpointTextBox.Text?.Trim() ?? string.Empty;
            if (endpoint.Length == 0)
            {
                // Blank = back to the vendor default
                _aiSettings.SaveEndpoint(kind, null);
                _isAiUiUpdating = true;
                AiEndpointTextBox.Text = _aiSettings.LoadEndpoint(kind);
                _isAiUiUpdating = false;
                ShowAiEndpointValidation(kind, AiEndpointTextBox.Text);
            }
            else if (ShowAiEndpointValidation(kind, endpoint))
            {
                _aiSettings.SaveEndpoint(kind, endpoint);
            }
            UpdateAiProviderUi();
        }

        /// <summary>Inline error / warnings from AiEndpointValidator; true when the endpoint is valid.</summary>
        private bool ShowAiEndpointValidation(AiProviderKind kind, string? endpoint)
        {
            var warnings = new List<string>();
            var error = AiEndpointValidator.ValidateEndpoint(kind, endpoint?.Trim(), warnings);
            AiEndpointErrorText.Text = error ?? string.Empty;
            AiEndpointErrorText.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            AiEndpointWarningText.Text = string.Join("\n", warnings);
            AiEndpointWarningText.Visibility = error == null && warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            return error == null;
        }

        /// <summary>Never shows any character of the key.</summary>
        private void UpdateAiKeyStatus()
        {
            try
            {
                var kind = CurrentAiProvider;
                var hasKey = _aiSecretStore.HasSecret(kind);
                string status;
                if (!_aiSecretStore.IsPersistent)
                {
                    status = hasKey
                        ? "Keys can't be stored on this system; the key is kept for this session only"
                        : "No key saved. Keys can't be stored on this system; a key is kept for this session only";
                }
                else
                {
                    status = hasKey ? "Key saved (encrypted with Windows DPAPI)" : "No key saved";
                }
                if (_aiSecretStore is ProtectedFileAiSecretStore fileStore && fileStore.LastLoadWarning is { } warning)
                {
                    status += "\n" + warning;
                }
                AiKeyStatusText.Text = status;
                AiRemoveKeyButton.IsEnabled = hasKey;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"AI key status not updated: {ex.GetType().Name}");
            }
        }

        /// <summary>
        /// Reads the PasswordBox into a local only, clears it at once and hands the value to the
        /// encrypted store. The value is never kept in a field, bound or logged.
        /// </summary>
        private void AiSaveKey_Click(object sender, RoutedEventArgs e)
        {
            var kind = CurrentAiProvider;
            var secret = AiApiKeyPasswordBox.Password;
            AiApiKeyPasswordBox.Password = string.Empty;
            if (string.IsNullOrWhiteSpace(secret))
            {
                AiKeyStatusText.Text = "Paste a key first";
                return;
            }

            if (_aiSecretStore.TrySetSecret(kind, secret, out var error))
            {
                UpdateAiKeyStatus();
                _logger.LogInformation($"AI key saved for {kind}");
            }
            else
            {
                // The store's errors never echo the key
                AiKeyStatusText.Text = error ?? "The key couldn't be saved.";
            }
        }

        private void AiRemoveKey_Click(object sender, RoutedEventArgs e)
        {
            var kind = CurrentAiProvider;
            _aiSecretStore.RemoveSecret(kind);
            UpdateAiKeyStatus();
            _logger.LogInformation($"AI key removed for {kind}");
        }

        private void AiTimeoutNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating || double.IsNaN(args.NewValue)) return;
            _aiSettings.SaveTimeoutSeconds((int)System.Math.Round(args.NewValue));
        }

        private void AiTemperatureSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating) return;
            _aiSettings.SaveTemperature(e.NewValue);
        }

        private void AiShowFixButtonToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating) return;
            _aiSettings.SaveShowFixButton(AiShowFixButtonToggle.IsOn);
            _aiShowFixButtonCache = AiShowFixButtonToggle.IsOn;
            UpdateDiagnosticIndicator();
            _ = PushAiFixAvailableAsync();
        }

        private async void AiTestConnection_Click(object sender, RoutedEventArgs e)
        {
            var kind = CurrentAiProvider;
            var result = await TestAiConnectionAsync(kind);
            if (result == null) return;
            AiTestConnectionInfoBar.Severity = result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            AiTestConnectionInfoBar.Message = result.Success
                ? $"Connected · {result.Models.Count} model{(result.Models.Count == 1 ? string.Empty : "s")} available"
                : AiSecretRedactor.Redact(LogSanitizer.Sanitize(result.Message, 300));
            AiTestConnectionInfoBar.IsOpen = true;
        }

        /// <summary>Ollama: lists the installed models (GET /api/tags) as model suggestions.</summary>
        private async void AiRefreshModels_Click(object sender, RoutedEventArgs e)
        {
            var kind = CurrentAiProvider;
            var result = await TestAiConnectionAsync(kind);
            if (result == null) return;
            if (!result.Success)
            {
                AiStatusText.Text = AiSecretRedactor.Redact(LogSanitizer.Sanitize(result.Message, 200));
                return;
            }

            var typed = AiModelComboBox.Text;
            _isAiUiUpdating = true;
            AiModelComboBox.ItemsSource = result.Models.Count > 0 ? result.Models.ToList() : AiProviderDefaults.GetSuggestedModels(kind).ToList();
            AiModelComboBox.Text = typed;
            _isAiUiUpdating = false;
            AiStatusText.Text = $"{result.Models.Count} local model{(result.Models.Count == 1 ? string.Empty : "s")}";
        }

        private async Task<AiConnectionTestResult?> TestAiConnectionAsync(AiProviderKind kind)
        {
            var config = BuildAiConfig(kind);
            var validation = config.Validate();
            if (!validation.IsValid)
            {
                return new AiConnectionTestResult(false, validation.Error ?? "Check the endpoint and model.", Array.Empty<string>());
            }

            _aiTestCts?.Cancel();
            _aiTestCts?.Dispose();
            var cts = new CancellationTokenSource();
            _aiTestCts = cts;
            AiTestConnectionButton.IsEnabled = false;
            AiRefreshModelsButton.IsEnabled = false;
            var key = AiProviderDefaults.RequiresApiKey(kind) ? _aiSecretStore.GetSecret(kind) : null;
            var client = AiProviderClientFactory.Create(config, key);
            try
            {
                var result = await client.TestConnectionAsync(cts.Token);
                _logger.LogInformation($"AI connection test for {kind}: {(result.Success ? "ok" : "failed")}");
                return ReferenceEquals(_aiTestCts, cts) && !_isClosed ? result : null;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"AI connection test failed: {ex.GetType().Name}");
                return new AiConnectionTestResult(false, AiDiagramCopilotService.NetworkMessage, Array.Empty<string>());
            }
            finally
            {
                (client as IDisposable)?.Dispose();
                AiTestConnectionButton.IsEnabled = true;
                AiRefreshModelsButton.IsEnabled = true;
            }
        }

        #endregion
    }
}
