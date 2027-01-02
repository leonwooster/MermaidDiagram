// MainWindow.AiStreaming.cs
// Partial class for MainWindow: the v2.0 AI Diagram Copilot additions (spec §3.4–3.6) on top of
// MainWindow.AiCopilot.cs.
// - Providers: LM Studio (keyless local OpenAI-compatible) and Offline (built-in rules, no network).
//   Picker items carry Tag="<EnumName>" and are mapped through AiProviderUi, never by index.
// - Live streaming (AiCopilot.StreamResponses): AiDiagramCopilotService.RunAsync reports throttled
//   progress; the preview shows the last 4,000 characters (LiveSetting Off) and AiStatusText gets a
//   polite summary at most every 2 s. Cancel (button / Esc) stops within one chunk and the partial text
//   is discarded, never applied.
// - Review: unified or side-by-side (AiCopilot.DiffView) inside the panel, plus per-hunk checkboxes;
//   "Apply selected" builds AiDiffHunkService.Apply(...) and runs the existing ApplyAiResult path (stale
//   check + one undo step).
// - Refactor presets (AiCopilot.RefactorPreset), the Tools ▸ AI Actions submenu and the Ai.* Command
//   Palette actions (RunAiPaletteCommand).
// Nothing here logs prompts, sources, responses or keys.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region AI Copilot v2: state

        /// <summary>The live preview keeps only the tail of the streamed text.</summary>
        private const int AiStreamPreviewChars = 4000;

        /// <summary>The polite AiStatusText summary is refreshed at most this often while streaming.</summary>
        private static readonly TimeSpan AiStreamAnnounceInterval = TimeSpan.FromSeconds(2);

        private IReadOnlyList<AiDiffHunkItem> _aiHunkItems = Array.Empty<AiDiffHunkItem>();
        private readonly Stopwatch _aiStreamAnnounceClock = new();
        private bool _aiStreamReceived;

        #endregion

        #region AI Copilot v2: startup, provider pickers

        /// <summary>Restores the refactor preset and the diff view (called from InitializeAiCopilot).</summary>
        private void InitializeAiStreamingUi()
        {
            var preset = _aiSettings.LoadRefactorPreset();
            AiRefactorPresetComboBox.SelectedItem = AiRefactorPresetComboBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => AiProviderUi.PresetFromTag(i.Tag as string) == preset)
                ?? AiRefactorPresetComboBox.Items.FirstOrDefault();
            AiDiffViewSelector.SelectedItem = IsAiSideBySideView ? AiDiffSideBySideItem : AiDiffUnifiedItem;
        }

        /// <summary>The Tag of a provider picker item (ComboBoxItem / RadioButton), or a plain string item.</summary>
        private static string? PickerItemTag(object? item) => item switch
        {
            FrameworkElement element => element.Tag as string,
            string text => text,
            _ => null
        };

        /// <summary>Selects the item whose Tag is the provider's enum name (AiProviderUi.ToTag).</summary>
        private static void SelectAiProviderPickerItem(ComboBox combo, AiProviderKind kind)
        {
            var tag = AiProviderUi.ToTag(kind);
            var item = combo.Items.OfType<FrameworkElement>().FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.Ordinal));
            if (item != null && !ReferenceEquals(combo.SelectedItem, item)) combo.SelectedItem = item;
        }

        private static void SelectAiProviderPickerItem(RadioButtons radios, AiProviderKind kind)
        {
            var tag = AiProviderUi.ToTag(kind);
            var item = radios.Items.OfType<FrameworkElement>().FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.Ordinal));
            if (item != null && !ReferenceEquals(radios.SelectedItem, item)) radios.SelectedItem = item;
        }

        /// <summary>LM Studio's local-server hint and the Offline note under the provider row.</summary>
        private void UpdateAiProviderNotes(AiProviderKind kind)
        {
            AiLocalServerHintText.Visibility = kind == AiProviderKind.LmStudio ? Visibility.Visible : Visibility.Collapsed;
            AiOfflineNoteText.Visibility = kind == AiProviderKind.Offline ? Visibility.Visible : Visibility.Collapsed;
            AiModelComboBox.IsEnabled = kind != AiProviderKind.Offline;
        }

        private void AiStreamToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating) return;
            _aiSettings.SaveStreamResponses(AiStreamToggle.IsOn);
        }

        #endregion

        #region AI Copilot v2: refactor presets

        private AiRefactorPreset SelectedAiRefactorPreset =>
            AiProviderUi.PresetFromTag((AiRefactorPresetComboBox.SelectedItem as ComboBoxItem)?.Tag as string) ?? AiRefactorPreset.Free;

        private void AiRefactorPresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating) return;
            _aiSettings.SaveRefactorPreset(SelectedAiRefactorPreset);
        }

        private void SetAiRefactorPreset(AiRefactorPreset preset)
        {
            var item = AiRefactorPresetComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => AiProviderUi.PresetFromTag(i.Tag as string) == preset);
            if (item != null) AiRefactorPresetComboBox.SelectedItem = item;
            _aiSettings.SaveRefactorPreset(preset);
        }

        /// <summary>The v2.0 request for <see cref="AiDiagramCopilotService.RunAsync"/> (same inputs as the per-mode calls).</summary>
        private AiCopilotRequest BuildAiCopilotRequest(AiCopilotMode mode, string original, string prompt, string? fixError, int? fixLine) => mode switch
        {
            AiCopilotMode.Explain => new AiCopilotRequest(mode, original, NullIfBlank(prompt)),
            AiCopilotMode.Refactor => new AiCopilotRequest(mode, original, prompt) { Preset = SelectedAiRefactorPreset },
            AiCopilotMode.FixError => new AiCopilotRequest(mode, original, NullIfBlank(prompt)) { Error = fixError ?? string.Empty, ErrorLine = fixLine },
            _ => new AiCopilotRequest(AiCopilotMode.Generate, null, prompt) { PreferredDiagramType = _aiPreferredDiagramType }
        };

        #endregion

        #region AI Copilot v2: live streaming

        /// <summary>
        /// Progress for one request: updates the preview and the usage text on the UI thread (Progress&lt;T&gt;
        /// captures it); ignored once a newer request or a closed window supersedes this one.
        /// </summary>
        private IProgress<AiStreamProgress> CreateAiStreamProgress(object context)
        {
            _aiStreamReceived = false;
            _aiStreamAnnounceClock.Restart();
            return new Progress<AiStreamProgress>(progress =>
            {
                if (_isClosed || !ReferenceEquals(_aiCurrentRequest, context) || progress == null) return;
                ShowAiStreamProgress(progress);
            });
        }

        private void ShowAiStreamProgress(AiStreamProgress progress)
        {
            if (!_aiStreamReceived)
            {
                _aiStreamReceived = true;
                AiStreamPreviewBorder.Visibility = Visibility.Visible;
                AiUsageStatsText.Visibility = Visibility.Visible;
                AiStatusText.Text = "Receiving…";
                _aiStreamAnnounceClock.Restart();
            }

            AiStreamPreviewText.Text = AiProviderUi.PreviewTail(progress.AccumulatedText, AiStreamPreviewChars);
            AiUsageStatsText.Text = AiProviderUi.FormatUsage(progress.CharCount, progress.Elapsed);
            AiStreamPreviewScrollViewer.ChangeView(null, AiStreamPreviewScrollViewer.ScrollableHeight, null, disableAnimation: true);

            // The preview is LiveSetting=Off; screen readers get a short polite summary every 2 s
            if (_aiStreamAnnounceClock.Elapsed >= AiStreamAnnounceInterval)
            {
                _aiStreamAnnounceClock.Restart();
                AiStatusText.Text = "Receiving… " + progress.CharCount.ToString("N0", CultureInfo.InvariantCulture) + " characters";
            }
        }

        /// <summary>The request finished (or was cancelled): the preview goes away; the usage text stays on success.</summary>
        private void EndAiStreamPreview(AiCopilotResult result)
        {
            _aiStreamAnnounceClock.Reset();
            AiStreamPreviewBorder.Visibility = Visibility.Collapsed;
            AiStreamPreviewText.Text = string.Empty;
            if (result.Success)
            {
                var chars = (result.ProposedSource?.Length ?? 0) + (result.Explanation?.Length ?? 0);
                AiUsageStatsText.Text = AiProviderUi.FormatUsage(chars, result.Elapsed);
                AiUsageStatsText.Visibility = Visibility.Visible;
            }
            else
            {
                AiUsageStatsText.Visibility = Visibility.Collapsed;
            }
        }

        private void ClearAiStreamingResult()
        {
            _aiHunkItems = Array.Empty<AiDiffHunkItem>();
            AiStreamPreviewBorder.Visibility = Visibility.Collapsed;
            AiStreamPreviewText.Text = string.Empty;
            AiUsageStatsText.Text = string.Empty;
            AiUsageStatsText.Visibility = Visibility.Collapsed;
            AiDiffViewSelector.Visibility = Visibility.Collapsed;
            AiInlineSideBySideList.ItemsSource = null;
            AiInlineSideBySideBorder.Visibility = Visibility.Collapsed;
            AiHunkList.ItemsSource = null;
            AiHunkBorder.Visibility = Visibility.Collapsed;
            AiApplySelectedHunksButton.Visibility = Visibility.Collapsed;
            AiApplySelectedHunksButton.IsEnabled = false;
        }

        #endregion

        #region AI Copilot v2: diff review (unified / side by side / per hunk)

        private bool IsAiSideBySideView =>
            string.Equals(_aiSettings.LoadDiffView(), AiCopilotSettingsService.DiffViewSideBySide, StringComparison.Ordinal);

        /// <summary>After a Generate / Refactor / Fix result: the view selector, the chosen view and the hunks (Refactor / Fix).</summary>
        private void ShowAiDiffReview(AiCopilotResult result, object context)
        {
            AiDiffViewSelector.Visibility = Visibility.Visible;
            ApplyAiDiffView();

            var mode = result.Mode;
            if (mode is AiCopilotMode.Refactor or AiCopilotMode.FixError)
            {
                var hunks = AiDiffHunkService.Split(result.OriginalSource, result.ProposedSource);
                _aiHunkItems = hunks.Select(h => new AiDiffHunkItem(h)).ToList();
                if (_aiHunkItems.Count > 1)
                {
                    AiHunkList.ItemsSource = _aiHunkItems;
                    AiHunkBorder.Visibility = Visibility.Visible;
                    AiApplySelectedHunksButton.Visibility = Visibility.Visible;
                }
            }
        }

        private void ApplyAiDiffView()
        {
            var result = _aiResult;
            var sideBySide = IsAiSideBySideView;
            if (result == null || result.Mode == AiCopilotMode.Explain)
            {
                AiInlineSideBySideBorder.Visibility = Visibility.Collapsed;
                return;
            }

            if (sideBySide && AiInlineSideBySideList.ItemsSource == null)
            {
                var diff = MarkdownDiffService.ComputeDiff(result.OriginalSource, result.ProposedSource, "Current", "Proposed");
                AiInlineSideBySideList.ItemsSource = MarkdownDiffService.BuildSideBySideRows(diff).Select(row => new AiSideBySideRowItem(row)).ToList();
            }
            AiInlineSideBySideBorder.Visibility = sideBySide ? Visibility.Visible : Visibility.Collapsed;
            AiDiffBorder.Visibility = sideBySide ? Visibility.Collapsed : Visibility.Visible;
        }

        private void AiDiffViewSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_isAiUiUpdating) return;
            var view = sender.SelectedItem == AiDiffSideBySideItem ? AiCopilotSettingsService.DiffViewSideBySide : AiCopilotSettingsService.DiffViewUnified;
            _aiSettings.SaveDiffView(view);
            ApplyAiDiffView();
        }

        /// <summary>Applies only the checked hunks through the existing ApplyAiResult path (stale check, one undo step).</summary>
        private void AiApplySelectedHunks_Click(object sender, RoutedEventArgs e)
        {
            var result = _aiResult;
            if (result == null || _aiResultApplied || _aiHunkItems.Count == 0) return;
            var accepted = AiDiffHunkItem.AcceptedIds(_aiHunkItems);
            if (accepted.Count == 0)
            {
                AiStatusText.Text = "Select at least one change to apply";
                return;
            }

            var hunks = _aiHunkItems.Select(i => i.Hunk).ToList();
            var proposed = accepted.Count == hunks.Count
                ? result.ProposedSource
                : AiDiffHunkService.Apply(result.OriginalSource, hunks, accepted);
            ApplyAiResult(proposed);
        }

        #endregion

        #region AI Copilot v2: Tools ▸ AI Actions and the Command Palette

        /// <summary>True when the current diagram has a reported Mermaid syntax error (Ai.FixError availability).</summary>
        internal bool HasActiveSyntaxError => _activeDiagnostic != null;

        /// <summary>Tools ▸ AI Actions items; the Tag is the Command Palette id.</summary>
        private void AiAction_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string id) RunAiPaletteCommand(id);
        }

        /// <summary>
        /// Ai.Generate / Ai.FixError / Ai.Explain / Ai.Refactor / Ai.CleanLayout (menu and Command Palette).
        /// Explain and Clean up layout run at once when the provider is configured and consented.
        /// </summary>
        internal void RunAiPaletteCommand(string commandId)
        {
            try
            {
                switch (commandId)
                {
                    case "Ai.Generate":
                        SetAiCopilotOpen(true, focusPrompt: true);
                        SetAiMode(AiCopilotMode.Generate);
                        break;

                    case "Ai.FixError":
                        if (_activeDiagnostic is not { } diagnostic)
                        {
                            ShowToast("No syntax error in the current diagram");
                            return;
                        }
                        OpenAiFix(diagnostic.DiagramIndex, diagnostic.Summary, diagnostic.MermaidLine);
                        break;

                    case "Ai.Explain":
                        SetAiCopilotOpen(true, focusPrompt: false);
                        SetAiMode(AiCopilotMode.Explain);
                        if (IsAiCopilotVisible && IsAiReadyToAutoRun()) RunAiRequest();
                        break;

                    case "Ai.Refactor":
                        SetAiCopilotOpen(true, focusPrompt: true);
                        SetAiMode(AiCopilotMode.Refactor);
                        break;

                    case "Ai.CleanLayout":
                        SetAiCopilotOpen(true, focusPrompt: false);
                        SetAiMode(AiCopilotMode.Refactor);
                        SetAiRefactorPreset(AiRefactorPreset.CleanLayout);
                        if (IsAiCopilotVisible && IsAiReadyToAutoRun()) RunAiRequest();
                        else AiStatusText.Text = "Press Refactor to clean up the layout";
                        break;

                    default:
                        _logger.LogDebug($"Unknown AI action: {LogSanitizer.Sanitize(commandId, 64)}");
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"AI action failed: {ex.GetType().Name}");
            }
        }

        #endregion
    }
}
