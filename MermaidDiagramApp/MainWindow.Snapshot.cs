// MainWindow.Snapshot.cs
// Partial class for MainWindow containing File > Export Commentable HTML Snapshot… (v1.8, spec §3.5.5):
// SnapshotExportDialog picks one diagram, a title, theme, note, optional seed comments and an optional
// passphrase; the rendered SVG comes from the page (window.getDiagramSvgAt, decorations stripped) and is
// sanitized with SvgSanitizer (Snapshot profile) before CommentableHtmlSnapshotService builds the single
// offline HTML file (hashed viewer script, strict CSP, AES-GCM + PBKDF2 when protected). The passphrase is
// read once, never stored or logged, and both boxes are cleared after every build.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Commentable HTML snapshot

        private const long SnapshotMaxSeedFileBytes = CommentableHtmlSnapshotService.MaxCommentsJsonChars;

        private readonly CommentableHtmlSnapshotService _snapshotService = new();
        private IReadOnlyList<SnapshotComment> _snapshotSeedComments = Array.Empty<SnapshotComment>();
        private string? _snapshotSavedFolder;
        private string _snapshotAutoTitle = string.Empty;
        private bool _snapshotBusy;

        private void ExportCommentableSnapshotMenuItem_Click(object sender, RoutedEventArgs e) => _ = ShowSnapshotExportDialogAsync();

        private async Task ShowSnapshotExportDialogAsync()
        {
            if (IsContentDialogOpen() || _isClosed) return;
            try
            {
                SyncEditorToActiveTab();
                var choices = GetDiagramChoices();
                if (choices.Count == 0)
                {
                    await ShowMessageAsync("Export Commentable HTML Snapshot", "The active document has no Mermaid diagram to export.");
                    return;
                }

                var caretIndex = GetDiagramIndexAtCaret();
                SnapshotDiagramCombo.ItemsSource = choices;
                SnapshotDiagramCombo.SelectedItem = choices.FirstOrDefault(c => c.Index == caretIndex) ?? choices[0];
                var selected = (DiagramChoiceItem)SnapshotDiagramCombo.SelectedItem;
                _snapshotAutoTitle = selected.Title;
                SnapshotTitleBox.Text = selected.Title;

                SnapshotIncludeSourceCheckBox.IsChecked = CoEditSettings.LoadSnapshotIncludeSource();
                SelectSnapshotTheme(CoEditSettings.LoadSnapshotDefaultTheme());
                SnapshotNoteBox.Text = string.Empty;
                _snapshotSeedComments = Array.Empty<SnapshotComment>();
                SnapshotSeedText.Text = "No seed comments";
                SnapshotEncryptCheckBox.IsChecked = false;
                ClearSnapshotPassphrases();
                UpdateSnapshotEncryptUi();
                SnapshotResultInfoBar.IsOpen = false;
                _snapshotSavedFolder = null;
                SnapshotExportDialog.IsPrimaryButtonEnabled = true;

                await PrepareDialog(SnapshotExportDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Snapshot dialog failed: {ex.Message}", ex);
            }
            finally
            {
                // Never leave a passphrase in a closed dialog
                ClearSnapshotPassphrases();
            }
        }

        /// <summary>Switching diagrams follows the derived title unless the user typed their own.</summary>
        private void SnapshotDiagramCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (SnapshotDiagramCombo.SelectedItem is not DiagramChoiceItem choice) return;
            if (string.IsNullOrWhiteSpace(SnapshotTitleBox.Text) || string.Equals(SnapshotTitleBox.Text, _snapshotAutoTitle, StringComparison.Ordinal))
            {
                SnapshotTitleBox.Text = choice.Title;
            }
            _snapshotAutoTitle = choice.Title;
        }

        private void SelectSnapshotTheme(string theme)
        {
            var item = SnapshotThemeCombo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag as string, theme, StringComparison.OrdinalIgnoreCase));
            SnapshotThemeCombo.SelectedItem = item ?? SnapshotThemeCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();
        }

        private string SelectedSnapshotTheme =>
            (SnapshotThemeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? CoEditSettingsService.DefaultSnapshotTheme;

        private void SnapshotEncryptCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateSnapshotEncryptUi();
        }

        private void SnapshotPassphrase_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateSnapshotPassphraseHint();
        }

        private void UpdateSnapshotEncryptUi()
        {
            var encrypt = SnapshotEncryptCheckBox.IsChecked == true;
            SnapshotPassphrasePanel.Visibility = encrypt ? Visibility.Visible : Visibility.Collapsed;
            if (!encrypt) ClearSnapshotPassphrases();
            UpdateSnapshotPassphraseHint();
        }

        /// <summary>Strength hint from length and character classes only (the value itself is never inspected further).</summary>
        private void UpdateSnapshotPassphraseHint()
        {
            var value = SnapshotPassphraseBox.Password ?? string.Empty;
            var confirm = SnapshotPassphraseConfirmBox.Password ?? string.Empty;
            string hint;
            if (value.Length == 0)
            {
                hint = $"At least {CommentableHtmlSnapshotService.MinPassphraseLength} characters. Longer is stronger.";
            }
            else if (value.Length < CommentableHtmlSnapshotService.MinPassphraseLength)
            {
                hint = $"Too short: use at least {CommentableHtmlSnapshotService.MinPassphraseLength} characters.";
            }
            else
            {
                var classes = (value.Any(char.IsLower) ? 1 : 0) + (value.Any(char.IsUpper) ? 1 : 0)
                    + (value.Any(char.IsDigit) ? 1 : 0) + (value.Any(c => !char.IsLetterOrDigit(c)) ? 1 : 0);
                var strength = value.Length >= 16 || (value.Length >= 12 && classes >= 3) ? "Strong"
                    : value.Length >= 10 && classes >= 2 ? "Good"
                    : "Fair";
                hint = $"Strength: {strength} ({value.Length} characters).";
                if (confirm.Length > 0 && !string.Equals(value, confirm, StringComparison.Ordinal)) hint += " The passphrases don't match yet.";
            }
            SnapshotPassphraseHintText.Text = hint;
        }

        /// <summary>Seed comments: a comments JSON exported earlier from a snapshot viewer.</summary>
        private async void SnapshotSeedButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                picker.FileTypeFilter.Add(".json");
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                var info = new FileInfo(file.Path);
                if (info.Length > SnapshotMaxSeedFileBytes)
                {
                    SnapshotSeedText.Text = "That file is too large to be a comments export.";
                    return;
                }
                var json = await File.ReadAllTextAsync(file.Path);
                if (_snapshotService.TryParseCommentsJson(json, out var comments, out var error))
                {
                    _snapshotSeedComments = comments;
                    SnapshotSeedText.Text = comments.Count == 1
                        ? $"1 comment from {info.Name} will be pre-seeded"
                        : $"{comments.Count} comments from {info.Name} will be pre-seeded";
                }
                else
                {
                    _snapshotSeedComments = Array.Empty<SnapshotComment>();
                    SnapshotSeedText.Text = error ?? "That file isn't a comments export.";
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Seed comments not read: {ex.Message}");
                SnapshotSeedText.Text = "The comments file couldn't be read.";
            }
        }

        /// <summary>Export…: validate, capture and sanitize the SVG, pick the file, build, save; the dialog stays open with the result.</summary>
        private async void SnapshotExportDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            args.Cancel = true;
            if (_snapshotBusy) return;
            var deferral = args.GetDeferral();
            _snapshotBusy = true;
            SnapshotExportDialog.IsPrimaryButtonEnabled = false;
            try
            {
                SnapshotResultInfoBar.IsOpen = false;
                if (SnapshotDiagramCombo.SelectedItem is not DiagramChoiceItem choice)
                {
                    ShowSnapshotResult(InfoBarSeverity.Warning, "Choose a diagram.");
                    return;
                }
                var title = (SnapshotTitleBox.Text ?? string.Empty).Trim();
                if (title.Length == 0)
                {
                    ShowSnapshotResult(InfoBarSeverity.Warning, "Add a title.");
                    return;
                }

                string? passphrase = null;
                if (SnapshotEncryptCheckBox.IsChecked == true)
                {
                    var first = SnapshotPassphraseBox.Password ?? string.Empty;
                    if (first.Length < CommentableHtmlSnapshotService.MinPassphraseLength)
                    {
                        ShowSnapshotResult(InfoBarSeverity.Warning, $"The passphrase needs at least {CommentableHtmlSnapshotService.MinPassphraseLength} characters.");
                        return;
                    }
                    if (!string.Equals(first, SnapshotPassphraseConfirmBox.Password, StringComparison.Ordinal))
                    {
                        ShowSnapshotResult(InfoBarSeverity.Warning, "The passphrases don't match.");
                        return;
                    }
                    passphrase = first;
                }

                var svg = await GetDiagramSvgAtAsync(choice.Index);
                if (string.IsNullOrWhiteSpace(svg))
                {
                    ShowSnapshotResult(InfoBarSeverity.Warning, "The diagram isn't rendered yet. Show the preview, let it render, and try again.");
                    return;
                }
                var sanitized = SvgSanitizer.Sanitize(svg, SvgSanitizeProfile.Snapshot);
                if (!sanitized.Success || string.IsNullOrEmpty(sanitized.Svg))
                {
                    ShowSnapshotResult(InfoBarSeverity.Error, sanitized.Error ?? "The rendered diagram couldn't be prepared for the snapshot.");
                    return;
                }

                var (source, diagramType) = GetSnapshotDiagramSource(choice.Index);
                var includeSource = SnapshotIncludeSourceCheckBox.IsChecked == true;
                var theme = SelectedSnapshotTheme;
                var note = (SnapshotNoteBox.Text ?? string.Empty).Trim();
                CoEditSettings.SaveSnapshotIncludeSource(includeSource);
                CoEditSettings.SaveSnapshotDefaultTheme(theme);

                var picker = new FileSavePicker
                {
                    SettingsIdentifier = "ExportCommentableSnapshot",
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = Path.GetFileNameWithoutExtension(CommentableHtmlSnapshotService.SuggestFileName(_tabService.ActiveTab?.FilePath))
                };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                picker.FileTypeChoices.Add("HTML page", new List<string> { ".html" });
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;

                var content = new SnapshotContent(
                    title,
                    sanitized.Svg,
                    includeSource ? source : null,
                    diagramType,
                    theme,
                    note.Length == 0 ? null : note,
                    _snapshotSeedComments,
                    GetSnapshotAppVersion(),
                    DateTimeOffset.UtcNow,
                    CommentableHtmlSnapshotService.NewSnapshotId());

                // PBKDF2 (600,000 iterations) + AES-GCM off the UI thread
                var options = new SnapshotBuildOptions(passphrase);
                var result = await Task.Run(() => _snapshotService.Build(content, options));
                SnapshotPassphraseBox.Password = string.Empty;
                SnapshotPassphraseConfirmBox.Password = string.Empty;
                var sealedSnapshot = options.Passphrase != null;

                if (!result.Success || result.Html == null)
                {
                    ShowSnapshotResult(InfoBarSeverity.Error, result.Error ?? "The snapshot couldn't be built.");
                    return;
                }

                await File.WriteAllTextAsync(file.Path, result.Html, new UTF8Encoding(false));
                _snapshotSavedFolder = Path.GetDirectoryName(file.Path);
                var size = result.Bytes > 0 ? result.Bytes : Encoding.UTF8.GetByteCount(result.Html);
                ShowSnapshotResult(InfoBarSeverity.Success,
                    $"Saved {file.Name} ({PublishCallItem.FormatBytes(size)})" + (content.Comments.Count > 0 ? $" with {content.Comments.Count} seed comment(s)." : "."),
                    allowOpenFolder: _snapshotSavedFolder != null);
                _logger.LogInformation($"Commentable snapshot exported ({size} bytes, sealed: {sealedSnapshot})");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Snapshot export failed: {ex.GetType().Name}", ex);
                ShowSnapshotResult(InfoBarSeverity.Error, "The snapshot couldn't be saved.");
            }
            finally
            {
                ClearSnapshotPassphrases();
                UpdateSnapshotPassphraseHint();
                _snapshotBusy = false;
                SnapshotExportDialog.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        }

        /// <summary>Empties both passphrase boxes (after every build, on cancel and when protection is turned off).</summary>
        private void ClearSnapshotPassphrases()
        {
            SnapshotPassphraseBox.Password = string.Empty;
            SnapshotPassphraseConfirmBox.Password = string.Empty;
        }

        /// <summary>The diagram's source lines (without the Markdown fence) and its normalised type.</summary>
        private (string? Source, string? DiagramType) GetSnapshotDiagramSource(int index)
        {
            try
            {
                var text = GetEditorText();
                var block = MermaidElementLocator.EnumerateBlocks(text, IsActiveDocumentMarkdown()).FirstOrDefault(b => b.Index == index);
                if (block == null) return (null, null);
                var lines = MarkdownFenceScanner.SplitLines(text);
                var start = System.Math.Max(1, block.ContentStartLine);
                var end = System.Math.Min(lines.Length, block.ContentEndLine);
                var source = end >= start ? string.Join("\n", lines.Skip(start - 1).Take(end - start + 1)) : string.Empty;
                var type = string.IsNullOrWhiteSpace(block.Type) ? null : block.Type;
                return (source.Length == 0 ? null : source, type);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Snapshot source not extracted: {ex.Message}");
                return (null, null);
            }
        }

        private static string GetSnapshotAppVersion()
        {
            var version = typeof(MainWindow).Assembly.GetName().Version;
            return version == null
                ? AppUpdateService.FallbackCurrentVersion
                : $"{version.Major}.{version.Minor}.{System.Math.Max(0, version.Build)}";
        }

        private void ShowSnapshotResult(InfoBarSeverity severity, string message, bool allowOpenFolder = false)
        {
            SnapshotResultInfoBar.Severity = severity;
            SnapshotResultInfoBar.Title = severity == InfoBarSeverity.Success ? "Snapshot saved" : string.Empty;
            SnapshotResultInfoBar.Message = message;
            SnapshotOpenFolderButton.Visibility = allowOpenFolder ? Visibility.Visible : Visibility.Collapsed;
            SnapshotResultInfoBar.IsOpen = true;
        }

        private async void SnapshotOpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            var folder = _snapshotSavedFolder;
            if (folder == null) return;
            try
            {
                var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder);
                await Windows.System.Launcher.LaunchFolderAsync(storageFolder);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not open folder '{folder}': {ex.Message}");
            }
        }

        #endregion
    }
}
