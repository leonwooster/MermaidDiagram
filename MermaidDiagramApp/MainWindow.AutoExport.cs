// MainWindow.AutoExport.cs
// Partial class for MainWindow containing Tools > Watch & Auto-Export… (v1.6): while on, the active
// (or every open) document is re-exported — PNG, SVG, HTML, slide deck, PowerPoint or Markdown pack —
// after each save and after a clean reload from disk (a tab with unsaved edits in conflict is never
// exported until the user resolves the InfoBar). AutoExportScheduler debounces, runs one export per
// path at a time and skips content it already exported. Exports use the Batch Export pipeline with
// the preview-backed renderer (RenderBatchSvgWithPreviewAsync); outputs go to an output folder
// (default <document folder>\exports), never into the source. The profile is remembered
// (AutoExportSettingsService) but the enabled state is session-only, so the app never starts writing
// files on launch. A status bar badge shows the state and opens the dialog.

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Watch & Auto-Export

        private const string DefaultAutoExportFolderName = "exports";

        private readonly AutoExportSettingsService _autoExportSettingsService = ResolveAppService<AutoExportSettingsService>() ?? new AutoExportSettingsService();
        private AutoExportScheduler? _autoExport;
        private AutoExportSettings _autoExportSettings = AutoExportSettings.Default;
        private AutoExportRun? _lastAutoExportRun;
        private bool _isPopulatingAutoExport;

        private void InitializeAutoExport()
        {
            _autoExportSettings = _autoExportSettingsService.Load();
            _autoExport = new AutoExportScheduler(RunAutoExportAsync) { IsEnabled = false };
            _autoExport.RunCompleted += AutoExport_RunCompleted;
            UpdateAutoExportBadge();
        }

        private void CleanupAutoExport()
        {
            if (_autoExport == null) return;
            _autoExport.RunCompleted -= AutoExport_RunCompleted;
            _autoExport.IsEnabled = false;
            _autoExport.Dispose();
            _autoExport = null;
        }

        private void WatchAutoExport_Click(object sender, RoutedEventArgs e) => _ = ShowAutoExportDialogAsync();

        private void AutoExportBadge_Click(object sender, RoutedEventArgs e) => _ = ShowAutoExportDialogAsync();

        private async Task ShowAutoExportDialogAsync()
        {
            if (IsContentDialogOpen()) return;

            try
            {
                var profile = _autoExportSettings.Profile;
                var activeName = _tabService.ActiveTab?.FileName;
                _isPopulatingAutoExport = true;
                try
                {
                    AutoExportEnabledToggle.IsOn = _autoExport?.IsEnabled == true;
                    AutoExportScopeActiveRadio.Content = string.IsNullOrEmpty(activeName) ? "Active tab" : $"Active tab ({activeName})";
                    AutoExportScopeActiveRadio.IsChecked = _autoExportSettings.Scope == AutoExportScope.Active;
                    AutoExportScopeAllRadio.IsChecked = _autoExportSettings.Scope == AutoExportScope.All;
                    AutoExportFormatComboBox.SelectedItem = AutoExportFormatComboBox.Items.OfType<ComboBoxItem>()
                        .FirstOrDefault(i => string.Equals(i.Tag as string, profile.Format.ToString(), StringComparison.Ordinal))
                        ?? AutoExportFormatComboBox.Items.FirstOrDefault();
                    AutoExportFolderTextBox.Text = string.IsNullOrWhiteSpace(profile.OutputFolder) ? DefaultAutoExportFolder() ?? string.Empty : profile.OutputFolder;

                    var presets = ThemePresets.GetAll().ToList();
                    AutoExportThemeComboBox.ItemsSource = presets;
                    AutoExportThemeComboBox.SelectedItem = presets.FirstOrDefault(p => p.Id == profile.ThemePresetId)
                        ?? presets.FirstOrDefault(p => p.Id == _activeThemePreset.Id)
                        ?? presets.FirstOrDefault();

                    AutoExportOnSaveCheckBox.IsChecked = profile.OnSave;
                    AutoExportOnExternalCheckBox.IsChecked = profile.OnExternalChange;
                    AutoExportPackFolderCheckBox.IsChecked = profile.PackAsFolder;
                    AutoExportPackFolderCheckBox.IsEnabled = profile.Format == BatchExportFormat.Pack;
                    AutoExportErrorText.Visibility = Visibility.Collapsed;
                    AutoExportLastRunText.Text = DescribeLastAutoExportRun();
                }
                finally
                {
                    _isPopulatingAutoExport = false;
                }

                await PrepareDialog(AutoExportDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Watch & Auto-Export dialog failed: {ex.Message}", ex);
            }
        }

        /// <summary>The default output folder of the active document (null for an untitled tab).</summary>
        private string? DefaultAutoExportFolder()
        {
            var path = _tabService.ActiveTab?.FilePath;
            var folder = string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, DefaultAutoExportFolderName);
        }

        private BatchExportFormat SelectedAutoExportFormat =>
            (AutoExportFormatComboBox.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<BatchExportFormat>(tag, out var format)
                ? format
                : AutoExportSettingsService.DefaultFormat;

        private void AutoExportFormat_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingAutoExport) return;
            AutoExportPackFolderCheckBox.IsEnabled = SelectedAutoExportFormat == BatchExportFormat.Pack;
        }

        private async void AutoExportBrowse_Click(object sender, RoutedEventArgs e)
        {
            var folder = await PickBatchFolderAsync("AutoExportOutput");
            if (folder != null) AutoExportFolderTextBox.Text = folder;
        }

        /// <summary>Reads and validates the dialog; null (with an inline error) when it can't be used.</summary>
        private AutoExportSettings? ReadAutoExportDialog(bool requireSavedFile)
        {
            if (requireSavedFile && string.IsNullOrEmpty(_tabService.ActiveTab?.FilePath))
            {
                ShowAutoExportError("Save the file first");
                return null;
            }

            var folder = AutoExportFolderTextBox.Text?.Trim() ?? string.Empty;
            if (folder.Length > 0)
            {
                try
                {
                    folder = Path.GetFullPath(folder);
                    Directory.CreateDirectory(folder);
                }
                catch (Exception ex)
                {
                    ShowAutoExportError($"The output folder can't be used: {ex.Message}");
                    return null;
                }
            }

            var format = SelectedAutoExportFormat;
            var profile = new AutoExportProfile(format, string.Equals(folder, DefaultAutoExportFolder(), StringComparison.OrdinalIgnoreCase) ? string.Empty : folder)
            {
                ThemePresetId = (AutoExportThemeComboBox.SelectedItem as ThemePreset)?.Id,
                OnSave = AutoExportOnSaveCheckBox.IsChecked == true,
                OnExternalChange = AutoExportOnExternalCheckBox.IsChecked == true,
                PackAsFolder = format == BatchExportFormat.Pack && AutoExportPackFolderCheckBox.IsChecked == true
            };
            return new AutoExportSettings(profile, AutoExportScopeAllRadio.IsChecked == true ? AutoExportScope.All : AutoExportScope.Active);
        }

        private void ShowAutoExportError(string message)
        {
            AutoExportErrorText.Text = message;
            AutoExportErrorText.Visibility = Visibility.Visible;
        }

        /// <summary>Save: remember the profile and apply the on / off switch (session-only).</summary>
        private void AutoExportDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            var enable = AutoExportEnabledToggle.IsOn;
            var settings = ReadAutoExportDialog(requireSavedFile: enable && AutoExportScopeActiveRadio.IsChecked == true);
            if (settings == null)
            {
                args.Cancel = true;
                return;
            }

            _autoExportSettings = settings;
            _autoExportSettingsService.Save(settings);
            if (_autoExport != null) _autoExport.IsEnabled = enable;
            _logger.LogInformation($"Watch & Auto-Export {(enable ? "on" : "off")}: {settings.Profile.Format}, {settings.Scope}");
            UpdateAutoExportBadge();
        }

        /// <summary>Export Now: one run for the active document with the dialog's choices; the dialog stays open.</summary>
        private async void AutoExportDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true;
            var settings = ReadAutoExportDialog(requireSavedFile: true);
            var path = _tabService.ActiveTab?.FilePath;
            if (settings == null || string.IsNullOrEmpty(path)) return;

            var deferral = args.GetDeferral();
            try
            {
                _autoExportSettings = settings;
                AutoExportLastRunText.Text = "Exporting…";
                var started = DateTimeOffset.Now;
                BatchExportSummary? summary = null;
                string? error = null;
                try
                {
                    summary = await RunAutoExportAsync(path, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                AutoExport_RunCompleted(this, new AutoExportRun(path, AutoExportTrigger.Manual, started, summary, error));
            }
            finally
            {
                deferral.Complete();
            }
        }

        /// <summary>
        /// Called after our own save (FileOps) and after a clean reload / mark-clean (FileWatch). Ignored
        /// when auto-export is off, the trigger is unticked, or the path isn't in the watched scope.
        /// </summary>
        private void TriggerAutoExport(string path, AutoExportTrigger trigger, string contentHash)
        {
            try
            {
                var scheduler = _autoExport;
                if (scheduler == null || !scheduler.IsEnabled || string.IsNullOrEmpty(path)) return;
                if (!BatchExportService.IsExportablePath(path)) return;

                var profile = _autoExportSettings.Profile;
                if (trigger == AutoExportTrigger.Save && !profile.OnSave) return;
                if (trigger == AutoExportTrigger.ExternalChange && !profile.OnExternalChange) return;

                var inScope = _autoExportSettings.Scope == AutoExportScope.All
                    ? _tabService.Tabs.Any(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase))
                    : string.Equals(_tabService.ActiveTab?.FilePath, path, StringComparison.OrdinalIgnoreCase);
                if (!inScope) return;

                scheduler.Trigger(path, trigger, contentHash);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Auto-export trigger failed: {ex.Message}");
            }
        }

        /// <summary>The scheduler's export: the saved file through the Batch Export pipeline, on the UI thread.</summary>
        private Task<BatchExportSummary> RunAutoExportAsync(string path, CancellationToken ct)
        {
            return DispatcherQueueTasks.RunAsync(DispatcherQueue, async () =>
            {
                var settings = _autoExportSettings;
                var profile = settings.Profile;
                var outputFolder = string.IsNullOrWhiteSpace(profile.OutputFolder)
                    ? Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, DefaultAutoExportFolderName)
                    : profile.OutputFolder;
                Directory.CreateDirectory(outputFolder);

                var preset = ThemePresets.Find(profile.ThemePresetId) ?? _activeThemePreset;
                var theme = MermaidThemeConfigBuilder.ForExport(preset);
                var mermaidScriptPath = BatchExportHost.ResolveMermaidScriptPath(_mermaidLocation?.ScriptPath);
                var mermaidScript = profile.Format is BatchExportFormat.Html or BatchExportFormat.Deck
                    ? await Task.Run(() => BatchExportHost.LoadMermaidScript(mermaidScriptPath), ct)
                    : null;

                var previousTheme = _batchExportTheme;
                _batchExportTheme = theme;
                try
                {
                    var exporter = BatchExportHost.CreateExporter(sourceFolder => CreateBatchExportRenderers(mermaidScript, sourceFolder, theme));
                    var request = new BatchExportRequest(path, profile.Format, outputFolder, profile.DiagramsOnly, preset.Id)
                    {
                        PackAsFolder = profile.PackAsFolder
                    };
                    return await new BatchExportService(exporter).ExportAsync(request, null, ct);
                }
                finally
                {
                    _batchExportTheme = previousTheme;
                }
            });
        }

        private void AutoExport_RunCompleted(object? sender, AutoExportRun run)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _lastAutoExportRun = run;
                if (run.Succeeded)
                {
                    _logger.LogInformation($"Auto-export of {Path.GetFileName(run.SourcePath)} succeeded ({run.Trigger})");
                }
                else
                {
                    _logger.LogWarning($"Auto-export of {Path.GetFileName(run.SourcePath)} failed: {LogSanitizer.Sanitize(run.Error ?? "see the log", 200)}");
                }
                UpdateAutoExportBadge();
                if (AutoExportLastRunText != null) AutoExportLastRunText.Text = DescribeLastAutoExportRun();
            });
        }

        /// <summary>"Last export: 12:03:04 · shop.png ✓" / "… ✗ error".</summary>
        private string DescribeLastAutoExportRun()
        {
            var run = _lastAutoExportRun;
            if (run == null) return "No automatic export yet.";
            var time = run.StartedAt.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            if (run.Succeeded)
            {
                var output = run.Summary?.Items.FirstOrDefault(i => i.Success)?.OutputPath;
                return $"Last export: {time} · {Path.GetFileName(output ?? run.SourcePath)} ✓";
            }
            var error = run.Error ?? run.Summary?.Items.FirstOrDefault(i => !i.Success)?.ErrorMessage ?? "failed";
            return $"Last export: {time} · {Path.GetFileName(run.SourcePath)} ✗ {error}";
        }

        /// <summary>Badge: hidden when off; accent tokens when on; critical tokens after a failed run.</summary>
        private void UpdateAutoExportBadge()
        {
            if (AutoExportBadge == null) return;
            var enabled = _autoExport?.IsEnabled == true;
            AutoExportBadge.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (!enabled) return;

            var failed = _lastAutoExportRun is { Succeeded: false };
            AutoExportBadgeText.Text = V160Display.AutoExportBadgeText(_autoExportSettings.Profile.Format, failed);
            var background = failed ? "SystemFillColorCriticalBackgroundBrush" : "AccentFillColorDefaultBrush";
            var foreground = failed ? "SystemFillColorCriticalBrush" : "TextOnAccentFillColorPrimaryBrush";
            if (Application.Current.Resources.TryGetValue(background, out var bg) && bg is Microsoft.UI.Xaml.Media.Brush bgBrush)
            {
                AutoExportBadge.Background = bgBrush;
            }
            if (Application.Current.Resources.TryGetValue(foreground, out var fg) && fg is Microsoft.UI.Xaml.Media.Brush fgBrush)
            {
                AutoExportBadge.Foreground = fgBrush;
            }
            ToolTipService.SetToolTip(AutoExportBadge, DescribeLastAutoExportRun());
        }

        #endregion
    }
}
