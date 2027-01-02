// MainWindow.V210Wiki.cs
// v2.1 wiki round-trip (spec §5.6 / §5.7): offline Export to wiki file (.confluence.xhtml / .notion.json /
// .jira-adf.json), Import from wiki file, Copy as…, and the optional REST Pull & compare for the selected publish
// target. Every block carries one "%% mdd-wiki v=1 …" header line (WikiRoundTripHeader) inside the Mermaid code, so
// WikiDriftClassifier can tell InSync / WikiEdited / LocalEdited / Converged / Conflict / NoMetadata / Damaged /
// Missing. REST is gated by WikiRestSyncGate.Check (secret in IPublishSecretStore — DPAPI publish-secrets.dat —,
// DistributionPolicy.AllowsWikiRestSync, PublishTargetValidator https/SSRF rules); pull never writes remotely and
// push goes through the existing PublishSyncService. A pull captures a BeforeWikiPull local version and applies the
// wiki source as one undoable edit. Tokens and page bodies never reach logs; this partial starts no processes.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region v2.1 Wiki round-trip: state

        /// <summary>Offline wiki files up to 16 MB (REST documents are capped at 4 MB by the client base class).</summary>
        private const long WikiImportMaxBytes = 16L * 1024 * 1024;

        private const string DiagramHistoryWikiTag = "wikiversion";

        private enum WikiSyncOrigin { File, Rest }

        private sealed record LocalWikiDiagram(int Index, string Id, string Title, string Source);

        private readonly ObservableCollection<WikiBlockItem> _wikiBlockItems = new();
        private WikiSyncOrigin _wikiSyncOrigin;
        private string _wikiSyncProviderLabel = string.Empty;
        private IReadOnlyList<LocalWikiDiagram> _wikiLocalDiagrams = Array.Empty<LocalWikiDiagram>();
        private Func<Task>? _wikiRetryAction;
        private string? _diagramHistoryWikiText;
        private string _diagramHistoryWikiLabel = "Wiki";
        private bool _isPopulatingWikiSync;

        #endregion

        #region v2.1 Wiki round-trip: local diagrams and payloads

        private string? ActiveDocumentRelativePath()
        {
            var path = _tabService.ActiveTab?.FilePath;
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                var root = _workspaceRoot;
                if (!string.IsNullOrEmpty(root) && CrossFileLinkResolverService.IsInsideRoot(Path.GetFullPath(path), Path.GetFullPath(root),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    return Path.GetRelativePath(root, path).Replace('\\', '/');
                }
            }
            catch (Exception)
            {
                // fall back to the file name
            }
            return Path.GetFileName(path);
        }

        /// <summary>Every Mermaid diagram of the editor with its round-trip id (<c>%% @id</c> or the path#idx hash).</summary>
        private IReadOnlyList<LocalWikiDiagram> ReadLocalWikiDiagrams()
        {
            var text = GetEditorText();
            var isMarkdown = IsActiveDocumentMarkdown();
            var relative = ActiveDocumentRelativePath() ?? "diagram";
            var list = new List<LocalWikiDiagram>();
            foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown))
            {
                var source = GetDiagramSource(text, isMarkdown, block.Index) ?? string.Empty;
                var number = block.Index + 1;
                var id = WikiRoundTripHeader.ComputeDiagramId(source, relative, number);
                list.Add(new LocalWikiDiagram(block.Index, id, $"Diagram {number} ({block.Type})", source));
            }
            return list;
        }

        private WikiDiagramPayload BuildWikiPayload(LocalWikiDiagram diagram, byte[]? png, string? svg) =>
            new(diagram.Id, diagram.Index + 1, diagram.Title, diagram.Source, AppVersionInfo.GetInstalledVersion(), DateTimeOffset.UtcNow,
                ActiveDocumentRelativePath(), png, svg);

        private LocalWikiDiagram? CaretWikiDiagram()
        {
            var diagrams = ReadLocalWikiDiagrams();
            var caret = CaretDiagramIndex();
            return diagrams.FirstOrDefault(d => d.Index == caret) ?? diagrams.FirstOrDefault();
        }

        private static WikiFormat? WikiFormatFromTag(object? tag) =>
            tag is string s && Enum.TryParse<WikiFormat>(s, out var format) ? format : null;

        /// <summary>The selected publish target's format (Confluence storage by default).</summary>
        private WikiFormat DefaultWikiFormat() =>
            (PublishTargetCombo.SelectedItem as PublishProfileItem)?.Profile is { } profile && WikiAdapterRegistry.FormatFor(profile.Provider) is { } f
                ? f
                : WikiFormat.ConfluenceStorage;

        private static string WikiFormatLabel(WikiFormat format) => format switch
        {
            WikiFormat.NotionBlocks => "Notion",
            WikiFormat.JiraAdf => "Jira",
            _ => "Confluence",
        };

        #endregion

        #region v2.1 Wiki round-trip: export / copy

        private void WikiExportToFile_Click(object sender, RoutedEventArgs e) =>
            _ = ExportDiagramToWikiFileAsync(WikiFormatFromTag((sender as FrameworkElement)?.Tag) ?? DefaultWikiFormat());

        /// <summary>Palette <c>File.ExportWiki</c>: the caret diagram in the selected target's format.</summary>
        internal Task ExportDiagramToWikiFileAsync() => ExportDiagramToWikiFileAsync(DefaultWikiFormat());

        private async Task ExportDiagramToWikiFileAsync(WikiFormat format)
        {
            try
            {
                var diagram = CaretWikiDiagram();
                if (diagram == null)
                {
                    ShowWikiSyncResult(InfoBarSeverity.Warning, "Nothing to export", NoDiagramAtCaretMessage, null);
                    return;
                }

                var extension = WikiAdapterRegistry.FileExtension(format);           // ".confluence.xhtml" …
                var lastDot = extension.LastIndexOf('.');
                var stem = Path.GetFileNameWithoutExtension(_tabService.ActiveTab?.FilePath);
                if (string.IsNullOrWhiteSpace(stem)) stem = "diagram";
                var picker = new FileSavePicker
                {
                    SettingsIdentifier = "ExportWikiFile",
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = stem + (diagram.Index > 0 ? "-d" + (diagram.Index + 1).ToString(CultureInfo.InvariantCulture) : string.Empty)
                        + extension.Substring(0, lastDot)
                };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                picker.FileTypeChoices.Add(WikiFormatLabel(format) + " round-trip file", new List<string> { extension.Substring(lastDot) });
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;

                var text = SerializeWikiDiagram(format, diagram);
                await WriteFileAtomicAsync(file.Path, new UTF8Encoding(false).GetBytes(text), CancellationToken.None);
                ShowWikiSyncResult(InfoBarSeverity.Success, "Exported", $"{Path.GetFileName(file.Path)} holds diagram {diagram.Index + 1} with round-trip metadata.", null);
                _logger.LogInformation($"Wiki file exported ({format}, {text.Length} chars)");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Wiki export failed: {ex.GetType().Name}");
                ShowWikiSyncResult(InfoBarSeverity.Error, "Export failed", "The wiki file couldn't be written.", () => ExportDiagramToWikiFileAsync(format));
            }
        }

        private string SerializeWikiDiagram(WikiFormat format, LocalWikiDiagram diagram)
        {
            var adapter = WikiAdapterRegistry.For(format);
            var payload = BuildWikiPayload(diagram, null, null);
            return adapter.Serialize(payload, new WikiSerializeOptions(IncludeImageReference: false));
        }

        private async void WikiCopyAs_Click(object sender, RoutedEventArgs e)
        {
            var format = WikiFormatFromTag((sender as FrameworkElement)?.Tag) ?? DefaultWikiFormat();
            try
            {
                var diagram = CaretWikiDiagram();
                if (diagram == null)
                {
                    ShowToast(NoDiagramAtCaretMessage);
                    return;
                }
                var ok = await _clipboardService.CopyTextToClipboardAsync(SerializeWikiDiagram(format, diagram));
                ShowToast(ok ? $"Copied as {WikiFormatLabel(format)} with round-trip metadata" : "The diagram could not be copied");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Wiki copy failed: {ex.GetType().Name}");
                ShowToast("The diagram could not be copied");
            }
        }

        #endregion

        #region v2.1 Wiki round-trip: import / pull

        private void WikiImportFromFile_Click(object sender, RoutedEventArgs e) => _ = ImportDiagramFromWikiFileAsync();

        private void WikiPullCompare_Click(object sender, RoutedEventArgs e) => _ = WikiPullAndCompareAsync();

        /// <summary>Palette <c>File.ImportFromWiki</c>: Extract + classify every block of a wiki file against the editor.</summary>
        internal async Task ImportDiagramFromWikiFileAsync()
        {
            try
            {
                if (IsContentDialogOpen()) return;
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SettingsIdentifier = "ImportWikiFile" };
                WinRT_InterOp.InitializeWithWindow(picker, this);
                foreach (var ext in new[] { ".xhtml", ".json", ".html", ".xml" }) picker.FileTypeFilter.Add(ext);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                var info = new FileInfo(file.Path);
                if (info.Length > WikiImportMaxBytes)
                {
                    ShowWikiSyncResult(InfoBarSeverity.Warning, "File too large", "Wiki files larger than 16 MB aren't imported.", null);
                    return;
                }
                var content = await File.ReadAllTextAsync(file.Path);
                var format = WikiAdapterRegistry.DetectFormat(file.Name, content);
                if (format == null)
                {
                    ShowWikiSyncResult(InfoBarSeverity.Warning, "Unknown format", "This isn't a Confluence storage, Notion blocks or Jira ADF file.", null);
                    return;
                }
                var blocks = WikiAdapterRegistry.For(format.Value).Extract(content);
                await ShowWikiSyncDialogAsync(blocks, WikiSyncOrigin.File, WikiFormatLabel(format.Value) + " file", preferredId: null);
            }
            catch (WikiRoundTripException ex)
            {
                ShowWikiSyncResult(InfoBarSeverity.Error, "Import failed", ex.Message, ImportDiagramFromWikiFileAsync);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Wiki import failed: {ex.GetType().Name}");
                ShowWikiSyncResult(InfoBarSeverity.Error, "Import failed", "The wiki file couldn't be read.", ImportDiagramFromWikiFileAsync);
            }
        }

        /// <summary>
        /// Palette <c>File.WikiPullCompare</c>: GETs the selected target's page (never writes remotely), extracts the
        /// mdd-wiki blocks and classifies the selected diagram against them.
        /// </summary>
        internal async Task WikiPullAndCompareAsync()
        {
            try
            {
                if (IsContentDialogOpen()) return;
                var profile = (PublishTargetCombo.SelectedItem as PublishProfileItem)?.Profile;
                var secret = profile == null ? null : PublishSecrets.GetSecret(profile.Id);
                var gate = WikiRestSyncGate.Check(DistributionPolicy.Current, profile, secret);
                if (gate != null || profile == null || secret == null)
                {
                    ShowWikiSyncResult(InfoBarSeverity.Warning, "Pull & compare", gate ?? PublishSyncService.NoProfileMessage, null);
                    return;
                }
                var path = _tabService.ActiveTab?.FilePath;
                var fileKey = PublishMetadataService.GetFileKey(path);
                if (fileKey == null)
                {
                    ShowWikiSyncResult(InfoBarSeverity.Warning, "Pull & compare", PublishSyncService.UnsavedFileMessage, null);
                    return;
                }

                var diagramIndex = (PublishDiagramCombo.SelectedItem as DiagramChoiceItem)?.Index ?? CaretDiagramIndex();
                var state = PublishMetadata.GetState(profile.Id, fileKey, diagramIndex);
                var client = PublishProviderClientFactory.CreatePullClient(profile.Provider, PublishHandler, TimeSpan.FromSeconds(PublishSettings.LoadTimeoutSeconds()));
                if (client == null)
                {
                    ShowWikiSyncResult(InfoBarSeverity.Warning, "Pull & compare", "This target doesn't support wiki round-trip.", null);
                    return;
                }

                ShowWikiSyncResult(InfoBarSeverity.Informational, "Pulling…", $"Reading {profile.Name}.", null);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(System.Math.Max(5, PublishSettings.LoadTimeoutSeconds()) + 5));
                var result = await client.PullAsync(profile, secret, state, cts.Token);
                if (!result.Success || string.IsNullOrEmpty(result.RawDocument))
                {
                    ShowWikiSyncResult(InfoBarSeverity.Error, "Pull failed", result.Message, WikiPullAndCompareAsync);
                    _logger.LogInformation($"Wiki pull failed: kind={result.ErrorKind}, provider={profile.Provider}");
                    return;
                }

                var blocks = WikiAdapterRegistry.For(result.Format).Extract(result.RawDocument);
                var source = GetDiagramSource(GetEditorText(), IsActiveDocumentMarkdown(), diagramIndex);
                var preferredId = WikiRoundTripHeader.FindExplicitId(source) ?? (state != null ? "d-" + state.MarkerId : null);
                WikiSyncInfoBar.IsOpen = false;
                var who = result.LastModifiedBy != null ? $" by {result.LastModifiedBy}" : string.Empty;
                var when = result.LastModifiedUtc is { } t ? $" · edited {t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture)}{who}" : string.Empty;
                var version = result.RemoteVersion is int v ? $" · v{v.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
                await ShowWikiSyncDialogAsync(blocks, WikiSyncOrigin.Rest, V180Display.ProviderLabel(profile.Provider), preferredId, diagramIndex, version + when);
                _logger.LogInformation($"Wiki pull: {blocks.Count} block(s), provider={profile.Provider}");
            }
            catch (OperationCanceledException)
            {
                ShowWikiSyncResult(InfoBarSeverity.Error, "Pull timed out", "The wiki didn't answer in time.", WikiPullAndCompareAsync);
            }
            catch (WikiRoundTripException ex)
            {
                ShowWikiSyncResult(InfoBarSeverity.Error, "Pull failed", ex.Message, WikiPullAndCompareAsync);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Wiki pull failed: {ex.GetType().Name}");
                ShowWikiSyncResult(InfoBarSeverity.Error, "Pull failed", "The wiki page couldn't be read.", WikiPullAndCompareAsync);
            }
        }

        #endregion

        #region v2.1 Wiki round-trip: WikiSyncDialog

        /// <summary>Classifies each block against the editor's diagram with the same id (or header index) and shows the dialog.</summary>
        private async Task ShowWikiSyncDialogAsync(IReadOnlyList<WikiExtractedDiagram> blocks, WikiSyncOrigin origin, string providerLabel,
            string? preferredId, int? restDiagramIndex = null, string? remoteDetails = null)
        {
            _wikiSyncOrigin = origin;
            _wikiSyncProviderLabel = providerLabel;
            _wikiLocalDiagrams = ReadLocalWikiDiagrams();

            var items = new List<WikiBlockItem>();
            if (origin == WikiSyncOrigin.Rest && preferredId != null)
            {
                // The selected diagram against its block (Missing when the page has none)
                var local = _wikiLocalDiagrams.FirstOrDefault(d => d.Index == restDiagramIndex);
                items.Add(new WikiBlockItem(WikiDriftClassifier.ClassifyDocument(blocks, preferredId, local?.Source), providerLabel));
            }
            else
            {
                foreach (var block in blocks)
                {
                    var local = FindLocalDiagramFor(block);
                    items.Add(new WikiBlockItem(WikiDriftClassifier.Classify(block, local?.Source, null), providerLabel));
                }
            }

            _isPopulatingWikiSync = true;
            try
            {
                _wikiBlockItems.Clear();
                foreach (var item in items) _wikiBlockItems.Add(item);
                WikiSyncBlocksList.ItemsSource = _wikiBlockItems;
                WikiSyncBlocksList.Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                WikiSyncBlocksList.SelectedIndex = items.Count > 0 ? 0 : -1;
            }
            finally
            {
                _isPopulatingWikiSync = false;
            }

            if (items.Count == 0)
            {
                ShowWikiSyncResult(InfoBarSeverity.Informational, "No diagrams found", $"The {providerLabel} has no Mermaid diagram blocks.", null);
                return;
            }
            _wikiRemoteDetails = remoteDetails;
            UpdateWikiSyncDialogForSelection();
            WikiSyncDialog.XamlRoot = Content.XamlRoot;
            WikiSyncDialog.RequestedTheme = DialogTheme;
            await WikiSyncDialog.ShowAsync();
        }

        private string? _wikiRemoteDetails;

        private LocalWikiDiagram? FindLocalDiagramFor(WikiExtractedDiagram block)
        {
            if (block.Header == null) return null;
            return _wikiLocalDiagrams.FirstOrDefault(d => string.Equals(d.Id, block.Header.DiagramId, StringComparison.Ordinal))
                ?? _wikiLocalDiagrams.FirstOrDefault(d => d.Index + 1 == block.Header.DiagramIndex);
        }

        private WikiBlockItem? SelectedWikiBlock => WikiSyncBlocksList.SelectedItem as WikiBlockItem ?? _wikiBlockItems.FirstOrDefault();

        private void WikiSyncBlocksList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingWikiSync) return;
            UpdateWikiSyncDialogForSelection();
        }

        /// <summary>State words + buttons per drift state (Primary: Pull / Push / Keep local; Secondary: Take wiki / Open diff).</summary>
        private void UpdateWikiSyncDialogForSelection()
        {
            var item = SelectedWikiBlock;
            if (item == null) return;
            var r = item.Result;
            WikiSyncStateGlyph.Glyph = item.StateGlyph;
            WikiSyncStateText.Text = item.StateText;
            var header = r.Block?.Header;
            var details = new StringBuilder();
            details.Append(item.DetailsText);
            if (header != null)
            {
                details.Append('\n').Append("id ").Append(header.DiagramId).Append(" · diagram ").Append(header.DiagramIndex.ToString(CultureInfo.InvariantCulture))
                    .Append(" · last export ").Append(WikiRoundTripHeader.FormatTimestamp(header.Timestamp)).Append(" (app ").Append(header.AppVersion).Append(')');
            }
            if (!string.IsNullOrEmpty(_wikiRemoteDetails)) details.Append('\n').Append(_wikiRemoteDetails!.TrimStart(' ', '·'));
            WikiSyncDetailsText.Text = details.ToString();

            var rest = _wikiSyncOrigin == WikiSyncOrigin.Rest;
            var (primary, secondary) = r.State switch
            {
                WikiDriftState.WikiEdited => ("Pull", "Open diff"),
                WikiDriftState.LocalEdited => (rest ? "Push" : "Export to file…", "Open diff"),
                WikiDriftState.Converged => (rest ? "Push" : string.Empty, string.Empty),
                WikiDriftState.Conflict => (rest ? "Keep local" : "Open diff", "Take wiki"),
                WikiDriftState.NoMetadata => ("Import as new diagram", string.Empty),
                WikiDriftState.Damaged => ("Re-link to the diagram at the caret", "Import as new diagram"),
                WikiDriftState.Missing => (rest ? "Publish to create" : string.Empty, string.Empty),
                _ => (string.Empty, string.Empty),
            };
            WikiSyncDialog.PrimaryButtonText = primary;
            WikiSyncDialog.SecondaryButtonText = secondary;
        }

        private async void WikiSyncDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            var item = SelectedWikiBlock;
            if (item == null) return;
            var deferral = args.GetDeferral();
            try
            {
                var rest = _wikiSyncOrigin == WikiSyncOrigin.Rest;
                switch (item.State)
                {
                    case WikiDriftState.WikiEdited:
                        PullWikiBlockIntoEditor(item, null);
                        break;
                    case WikiDriftState.LocalEdited:
                    case WikiDriftState.Converged:
                    case WikiDriftState.Missing:
                        if (rest) await PushSelectedDiagramAfterDialogAsync();
                        else if (item.State == WikiDriftState.LocalEdited) _ = ExportDiagramToWikiFileAsync(DefaultWikiFormat());
                        break;
                    case WikiDriftState.Conflict:
                        if (rest) await PushSelectedDiagramAfterDialogAsync();
                        else OpenWikiDiff(item);
                        break;
                    case WikiDriftState.NoMetadata:
                        await ImportWikiBlockAsNewAsync(item);
                        break;
                    case WikiDriftState.Damaged:
                        PullWikiBlockIntoEditor(item, CaretDiagramIndex());
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Wiki action failed: {ex.GetType().Name}");
                ShowWikiSyncResult(InfoBarSeverity.Error, "Wiki round-trip", "The action couldn't be completed.", null);
            }
            finally
            {
                deferral.Complete();
            }
        }

        private async void WikiSyncDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            var item = SelectedWikiBlock;
            if (item == null) return;
            var deferral = args.GetDeferral();
            try
            {
                switch (item.State)
                {
                    case WikiDriftState.Conflict:
                        PullWikiBlockIntoEditor(item, null);
                        break;
                    case WikiDriftState.Damaged:
                        await ImportWikiBlockAsNewAsync(item);
                        break;
                    default:
                        OpenWikiDiff(item);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Wiki action failed: {ex.GetType().Name}");
            }
            finally
            {
                deferral.Complete();
            }
        }

        /// <summary>The editor diagram a wiki block belongs to (explicit target, id / index match, else the publish selection).</summary>
        private int? TargetDiagramIndexFor(WikiBlockItem item, int? explicitIndex)
        {
            if (explicitIndex != null) return explicitIndex;
            if (item.Result.Block is { } block && FindLocalDiagramFor(block) is { } local) return local.Index;
            if (_wikiSyncOrigin == WikiSyncOrigin.Rest && PublishDiagramCombo.SelectedItem is DiagramChoiceItem d) return d.Index;
            return null;
        }

        /// <summary>Pull: a BeforeWikiPull local version first, then the wiki source replaces the diagram as one undo step.</summary>
        private void PullWikiBlockIntoEditor(WikiBlockItem item, int? explicitIndex)
        {
            var block = item.Result.Block;
            var index = TargetDiagramIndexFor(item, explicitIndex);
            if (block == null || index == null)
            {
                ShowWikiSyncResult(InfoBarSeverity.Warning, "Pull", "No matching diagram in the editor. Use Import as new diagram.", null);
                return;
            }
            var path = _tabService.ActiveTab?.FilePath;
            if (!string.IsNullOrEmpty(path)) CaptureLocalVersion(path, CodeEditor.Text ?? string.Empty, LocalVersionReason.BeforeWikiPull);
            var source = WikiRoundTripHeader.Strip(block.Source, out _);
            if (RestoreDiagramInEditor(index.Value, source))
            {
                ShowWikiSyncResult(InfoBarSeverity.Success, "Pulled", $"Diagram {index.Value + 1} now matches the {_wikiSyncProviderLabel}. Press Ctrl+Z to undo.", null);
                ScheduleLint();
            }
        }

        private async Task ImportWikiBlockAsNewAsync(WikiBlockItem item)
        {
            var block = item.Result.Block;
            if (block == null) return;
            WikiSyncDialog.Hide();
            await OpenSourceInNewTabAsync(WikiRoundTripHeader.Strip(block.Source, out _), ContentType.Mermaid, $"Imported from the {_wikiSyncProviderLabel}");
        }

        private async Task PushSelectedDiagramAfterDialogAsync()
        {
            WikiSyncDialog.Hide();
            ShowToolDrawer(ToolDrawerTab.Publish);
            await PublishSelectedDiagramAsync();
        }

        /// <summary>
        /// Open diff: History with Before = the editor text where this diagram is replaced by the wiki source (so the
        /// pairs line up) and After = the editor.
        /// </summary>
        private void OpenWikiDiff(WikiBlockItem item)
        {
            var block = item.Result.Block;
            var index = TargetDiagramIndexFor(item, null);
            if (block == null || index == null)
            {
                ShowWikiSyncResult(InfoBarSeverity.Warning, "Open diff", "No matching diagram in the editor to compare with.", null);
                return;
            }
            var text = GetEditorText();
            var diagramBlock = MermaidElementLocator.EnumerateBlocks(text, IsActiveDocumentMarkdown()).FirstOrDefault(b => b.Index == index.Value);
            if (diagramBlock == null) return;
            var lines = MarkdownFenceScanner.SplitLines(text).ToList();
            var start = System.Math.Max(1, diagramBlock.ContentStartLine);
            var count = System.Math.Max(0, diagramBlock.ContentEndLine - start + 1);
            var replacement = WikiRoundTripHeader.Strip(block.Source, out _).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            lines.RemoveRange(start - 1, System.Math.Min(count, lines.Count - (start - 1)));
            lines.InsertRange(start - 1, replacement);

            WikiSyncDialog.Hide();
            _diagramHistoryWikiText = string.Join("\n", lines);
            _diagramHistoryWikiLabel = "Wiki (" + _wikiSyncProviderLabel + ")";
            _ = OpenDiagramHistoryWithWikiAsync();
        }

        private async Task OpenDiagramHistoryWithWikiAsync()
        {
            var wikiText = _diagramHistoryWikiText;
            if (_isDiagramHistoryOpen) CloseDiagramHistory();
            await OpenDiagramHistoryAsync(DiagramHistoryWorking);
            if (!_isDiagramHistoryOpen || wikiText == null) return;
            _diagramHistoryWikiText = wikiText;
            _diagramHistoryTextCache[DiagramHistoryWikiTag] = wikiText;
            if (!DiagramHistoryBeforeComboBox.Items.OfType<ComboBoxItem>().Any(i => Equals(i.Tag, DiagramHistoryWikiTag)))
            {
                DiagramHistoryBeforeComboBox.Items.Insert(0, new ComboBoxItem { Content = _diagramHistoryWikiLabel, Tag = DiagramHistoryWikiTag });
            }
            SelectComboTag(DiagramHistoryBeforeComboBox, DiagramHistoryWikiTag);
        }

        #endregion

        #region v2.1 Wiki round-trip: InfoBar

        private void ShowWikiSyncResult(InfoBarSeverity severity, string title, string message, Func<Task>? retry)
        {
            _wikiRetryAction = retry;
            WikiSyncRetryButton.Visibility = retry != null ? Visibility.Visible : Visibility.Collapsed;
            WikiSyncInfoBar.Severity = severity;
            WikiSyncInfoBar.Title = title;
            WikiSyncInfoBar.Message = message;
            WikiSyncInfoBar.IsOpen = true;
            if (severity != InfoBarSeverity.Informational && !(IsToolDrawerVisible && _toolDrawerTab == ToolDrawerTab.Publish)) ShowToast(title + ": " + message);
        }

        private void WikiSyncRetry_Click(object sender, RoutedEventArgs e)
        {
            var retry = _wikiRetryAction;
            WikiSyncInfoBar.IsOpen = false;
            if (retry != null) _ = retry();
        }

        #endregion

        #region v2.1 Publish profile: Jira Cloud + round-trip flag

        private void PublishJiraTargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingPublish) return;
            ShowPublishValidation(null);
        }

        private void PublishRoundTripCheckBox_Click(object sender, RoutedEventArgs e)
        {
            PublishRoundTripHintText.Visibility = PublishRoundTripCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private JiraPublishTarget SelectedJiraTarget() =>
            (PublishJiraTargetCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<JiraPublishTarget>(tag, out var t)
                ? t
                : JiraPublishTarget.Comment;

        /// <summary>Loads the v2.1 fields; the round-trip flag defaults to on for new profiles, off for existing ones.</summary>
        private void LoadPublishV210Fields(PublishTargetProfile? profile)
        {
            PublishIssueKeyBox.Text = profile?.IssueKey ?? string.Empty;
            PublishJiraTargetCombo.SelectedIndex = profile?.JiraTarget == JiraPublishTarget.DescriptionSection ? 1 : 0;
            PublishRoundTripCheckBox.IsChecked = profile == null || profile.RoundTripMetadata;
            PublishRoundTripHintText.Visibility = PublishRoundTripCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdatePublishV210Fields(PublishProviderKind kind)
        {
            var jira = kind == PublishProviderKind.JiraCloud;
            PublishJiraFieldsPanel.Visibility = jira ? Visibility.Visible : Visibility.Collapsed;
            var roundTrip = WikiAdapterRegistry.FormatFor(kind) != null;
            PublishRoundTripCheckBox.Visibility = roundTrip ? Visibility.Visible : Visibility.Collapsed;
            PublishRoundTripHintText.Visibility = roundTrip && PublishRoundTripCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion
    }
}
