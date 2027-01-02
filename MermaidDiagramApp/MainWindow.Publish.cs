// MainWindow.Publish.cs
// Partial class for MainWindow containing Direct Publish Sync (v1.8, Ctrl+Shift+U / File > Publish & Sync…):
// the Tool Drawer's Publish tab (diagram + target pickers, sync badge, Dry-Run Preview, Publish Now /
// Re-Sync with cancel), the status-bar sync badge (re-evaluated 500 ms after edits), and the
// PublishProfileDialog (Confluence / GitHub PR / Notion targets, token save/remove, Test Connection).
// Everything goes through PublishSyncService; tokens live only in IPublishSecretStore (DPAPI) and the
// token box is cleared after every use. One SocketsHttpHandler per window with redirects off, so a
// token is never re-sent to a redirected host.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Publish & Sync

        private static readonly TimeSpan PublishStatusDelay = TimeSpan.FromMilliseconds(500);

        private PublishMetadataService? _publishMetadata;
        private IPublishSecretStore? _publishSecrets;
        private PublishSettingsService? _publishSettings;
        private PublishSyncService? _publishSync;
        private HttpMessageHandler? _publishHandler;
        private readonly ObservableCollection<PublishProfileItem> _publishTargetItems = new();
        private readonly ObservableCollection<PublishProfileItem> _publishDialogItems = new();
        private readonly ObservableCollection<DiagramChoiceItem> _publishDiagramItems = new();
        private readonly ObservableCollection<PublishCallItem> _publishCallItems = new();
        private DispatcherTimer? _publishStatusTimer;
        private CancellationTokenSource? _publishCts;
        private bool _isPublishing;
        private bool _isTestingPublishConnection;
        private bool _isPopulatingPublish;
        private string? _editingPublishProfileId;

        private PublishMetadataService PublishMetadata =>
            _publishMetadata ??= ResolveAppService<PublishMetadataService>() ?? PublishMetadataService.CreateDefault();

        private IPublishSecretStore PublishSecrets =>
            _publishSecrets ??= ResolveAppService<IPublishSecretStore>() ?? PublishSecretStoreFactory.CreateDefault();

        private PublishSettingsService PublishSettings =>
            _publishSettings ??= ResolveAppService<PublishSettingsService>() ?? new PublishSettingsService();

        /// <summary>The window's production handler: redirects off (a 3xx becomes an error, never a re-sent token).</summary>
        private HttpMessageHandler PublishHandler =>
            _publishHandler ??= new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

        /// <summary>Clients are created per call through PublishProviderClientFactory (timeout from Publish.TimeoutSeconds).</summary>
        private PublishSyncService PublishSync =>
            _publishSync ??= new PublishSyncService(PublishMetadata, PublishSecrets,
                kind => PublishProviderClientFactory.Create(kind, PublishHandler, TimeSpan.FromSeconds(PublishSettings.LoadTimeoutSeconds())),
                () => DateTimeOffset.UtcNow);

        /// <summary>Called from InitializeIconPacksAndPublish: lists, the status debounce and editor/tab subscriptions.</summary>
        private void InitializePublish()
        {
            try
            {
                PublishTargetCombo.ItemsSource = _publishTargetItems;
                PublishDiagramCombo.ItemsSource = _publishDiagramItems;
                PublishDryRunList.ItemsSource = _publishCallItems;
                PublishProfileList.ItemsSource = _publishDialogItems;
                PublishStatusBadge.Content = new PublishStatusItem(PublishSyncState.NeverPublished);

                _publishStatusTimer = new DispatcherTimer { Interval = PublishStatusDelay };
                _publishStatusTimer.Tick += PublishStatusTimer_Tick;

                // Programmatic loads (file open, tab switch) raise TextChanged too
                CodeEditor.TextChanged += Publish_EditorTextChanged;
                _tabService.ActiveTabChanged += Publish_ActiveTabChanged;
                PublishSecrets.Changed += PublishSecrets_Changed;

                SchedulePublishStatusRefresh();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish not initialized: {ex.Message}");
            }
        }

        private void Publish_EditorTextChanged(TextControlBoxNS.TextControlBox sender) => SchedulePublishStatusRefresh();

        private void Publish_ActiveTabChanged(object? sender, TabChangedEventArgs e)
        {
            if (PublishPanel.Visibility == Visibility.Visible && ToolDrawerPanel.Visibility == Visibility.Visible)
            {
                RefreshPublishDiagramChoices(preferCaret: true);
            }
            SchedulePublishStatusRefresh();
        }

        private void PublishSecrets_Changed(object? sender, EventArgs e) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isClosed) return;
                RefreshPublishTargets();
                if (PublishProfileDialog.IsLoaded) UpdatePublishTokenStatus();
            });

        private void SchedulePublishStatusRefresh()
        {
            if (_publishStatusTimer == null || _isClosed) return;
            _publishStatusTimer.Stop();
            _publishStatusTimer.Start();
        }

        private void PublishStatusTimer_Tick(object? sender, object e)
        {
            _publishStatusTimer?.Stop();
            if (_isClosed) return;
            if (PublishPanel.Visibility == Visibility.Visible && ToolDrawerPanel.Visibility == Visibility.Visible)
            {
                RefreshPublishDiagramChoices(preferCaret: false);
            }
            RefreshPublishStatus();
        }

        /// <summary>The drawer switched to Publish (refresh diagram/target lists and the status badge).</summary>
        private void OnPublishTabShown()
        {
            try
            {
                RefreshPublishDiagramChoices(preferCaret: true);
                RefreshPublishTargets();
                RefreshPublishStatus();
                var warning = PublishMetadata.LastLoadWarning;
                if (!string.IsNullOrEmpty(warning) && string.IsNullOrEmpty(PublishStatusText.Text)) PublishStatusText.Text = warning;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish tab not refreshed: {ex.Message}");
            }
        }

        private void PublishSyncMenuItem_Click(object sender, RoutedEventArgs e) => ShowToolDrawer(ToolDrawerTab.Publish);

        private void PublishSyncStatusButton_Click(object sender, RoutedEventArgs e) => ShowToolDrawer(ToolDrawerTab.Publish);

        #endregion

        #region Publish: pickers and status

        /// <summary>Rebuilds the diagram list; keeps the chosen index, or picks the diagram at the caret.</summary>
        private void RefreshPublishDiagramChoices(bool preferCaret)
        {
            var previous = (PublishDiagramCombo.SelectedItem as DiagramChoiceItem)?.Index;
            var choices = GetDiagramChoices();
            var unchanged = choices.Count == _publishDiagramItems.Count
                && choices.Zip(_publishDiagramItems).All(p => p.First.Index == p.Second.Index && p.First.DisplayText == p.Second.DisplayText);

            _isPopulatingPublish = true;
            try
            {
                if (!unchanged)
                {
                    _publishDiagramItems.Clear();
                    foreach (var choice in choices) _publishDiagramItems.Add(choice);
                }
                var wanted = preferCaret || previous == null ? GetDiagramIndexAtCaret() : previous.Value;
                var selected = _publishDiagramItems.FirstOrDefault(c => c.Index == wanted) ?? _publishDiagramItems.FirstOrDefault();
                if (!ReferenceEquals(PublishDiagramCombo.SelectedItem, selected)) PublishDiagramCombo.SelectedItem = selected;
            }
            finally
            {
                _isPopulatingPublish = false;
            }
        }

        /// <summary>Rebuilds the target list (token flags included); keeps the selection, else the last used target.</summary>
        private void RefreshPublishTargets()
        {
            var previous = (PublishTargetCombo.SelectedItem as PublishProfileItem)?.Id ?? PublishSettings.LoadLastProfileId();
            _isPopulatingPublish = true;
            try
            {
                _publishTargetItems.Clear();
                foreach (var profile in PublishMetadata.Profiles)
                {
                    _publishTargetItems.Add(new PublishProfileItem(profile, PublishSecrets.HasSecret(profile.Id)));
                }
                PublishTargetCombo.SelectedItem = _publishTargetItems.FirstOrDefault(p => p.Id == previous) ?? _publishTargetItems.FirstOrDefault();
            }
            finally
            {
                _isPopulatingPublish = false;
            }
        }

        private void PublishDiagramCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingPublish) return;
            ClearPublishDryRun();
            RefreshPublishStatus();
        }

        private void PublishTargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingPublish) return;
            if (PublishTargetCombo.SelectedItem is PublishProfileItem item) PublishSettings.SaveLastProfileId(item.Id);
            ClearPublishDryRun();
            RefreshPublishStatus();
        }

        private void ClearPublishDryRun()
        {
            _publishCallItems.Clear();
            PublishBodyPreviewText.Text = string.Empty;
        }

        /// <summary>The source lines of diagram <paramref name="index"/> (fences excluded); null when it doesn't exist.</summary>
        private static string? GetDiagramSource(string text, bool isMarkdown, int index)
        {
            var block = MermaidElementLocator.EnumerateBlocks(text, isMarkdown).FirstOrDefault(b => b.Index == index);
            if (block == null) return null;
            var lines = MarkdownFenceScanner.SplitLines(text);
            var start = System.Math.Max(1, block.ContentStartLine);
            var end = System.Math.Min(lines.Length, block.ContentEndLine);
            return end < start ? string.Empty : string.Join("\n", lines.Skip(start - 1).Take(end - start + 1));
        }

        /// <summary>
        /// Updates the panel badge, the last-published line, the remote link, the Publish/Re-Sync label and
        /// the status-bar badge (shown only when the active file has a publish state).
        /// </summary>
        private void RefreshPublishStatus()
        {
            try
            {
                var path = _tabService.ActiveTab?.FilePath;
                var fileKey = PublishMetadataService.GetFileKey(path);
                var text = _tabService.ActiveTab == null ? string.Empty : GetEditorText();
                var isMarkdown = IsActiveDocumentMarkdown();
                var states = fileKey == null
                    ? new List<PublishFileState>()
                    : PublishMetadata.FileStates.Where(s => s.FileKey == fileKey).ToList();

                // Panel (selected target + diagram)
                var profile = (PublishTargetCombo.SelectedItem as PublishProfileItem)?.Profile;
                var diagram = PublishDiagramCombo.SelectedItem as DiagramChoiceItem;
                PublishFileState? state = null;
                PublishStatusItem panelStatus;
                if (profile == null || diagram == null || fileKey == null)
                {
                    panelStatus = new PublishStatusItem(PublishSyncState.NeverPublished);
                    PublishLastPublishedText.Text = _tabService.ActiveTab == null ? "Open a document to publish its diagrams."
                        : fileKey == null ? PublishSyncService.UnsavedFileMessage
                        : diagram == null ? "This document has no diagram."
                        : "Add a publish target with Manage….";
                }
                else
                {
                    state = states.FirstOrDefault(s => s.ProfileId == profile.Id && s.DiagramIndex == diagram.Index);
                    var sync = PublishSync.GetState(profile.Id, path, diagram.Index, GetDiagramSource(text, isMarkdown, diagram.Index));
                    panelStatus = BuildPublishStatusItem(sync, state);
                    PublishLastPublishedText.Text = DescribeLastPublished(state);
                }
                PublishStatusBadge.Content = panelStatus;
                SetPublishRemoteLink(state?.RemoteUrl);
                PublishNowButton.Content = state?.LastPublishedUtc != null ? "Re-Sync" : "Publish Now";
                UpdatePublishButtons();

                // Status bar: the selected target's state for the diagram at the caret, else any state of this file
                if (states.Count == 0)
                {
                    PublishSyncStatusButton.Visibility = Visibility.Collapsed;
                    return;
                }
                var caretIndex = GetDiagramIndexAtCaret();
                var barState = states.FirstOrDefault(s => s.ProfileId == profile?.Id && s.DiagramIndex == caretIndex)
                               ?? states.FirstOrDefault(s => s.DiagramIndex == caretIndex)
                               ?? states[0];
                var barSync = PublishSync.GetState(barState.ProfileId, path, barState.DiagramIndex, GetDiagramSource(text, isMarkdown, barState.DiagramIndex));
                var barStatus = BuildPublishStatusItem(barSync, barState);
                PublishSyncStatusText.Text = barStatus.ShortLabel;
                PublishSyncStatusIcon.Glyph = barStatus.Glyph;
                ToolTipService.SetToolTip(PublishSyncStatusButton, barStatus.ToolTip + " · Publish & Sync (Ctrl+Shift+U)");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PublishSyncStatusButton, barStatus.AccessibleName);
                PublishSyncStatusButton.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Publish status not refreshed: {ex.Message}");
            }
        }

        private static PublishStatusItem BuildPublishStatusItem(PublishSyncState sync, PublishFileState? state)
        {
            string? detail = sync switch
            {
                PublishSyncState.OutOfSync when state?.LastPublishedUtc is { } at => "edited since " + FormatPublishTime(at),
                PublishSyncState.UpToDate when state?.LastPublishedUtc is { } at => "published " + FormatPublishTime(at),
                PublishSyncState.Failed => state?.LastError,
                _ => null
            };
            return new PublishStatusItem(sync, detail);
        }

        private static string DescribeLastPublished(PublishFileState? state)
        {
            if (state?.LastPublishedUtc is not { } at) return "Not published to this target yet.";
            var version = state.RemoteVersion is int v ? " · v" + v.ToString(CultureInfo.InvariantCulture) : string.Empty;
            return "Last published " + FormatPublishTime(at) + version;
        }

        private static string FormatPublishTime(DateTimeOffset utc) =>
            utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);

        /// <summary>The remote link is shown only for https URLs (never launched from code).</summary>
        private void SetPublishRemoteLink(string? url)
        {
            if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            {
                PublishRemoteLink.NavigateUri = uri;
                ToolTipService.SetToolTip(PublishRemoteLink, uri.GetLeftPart(UriPartial.Path));
                PublishRemoteLink.Visibility = Visibility.Visible;
            }
            else
            {
                PublishRemoteLink.NavigateUri = null;
                PublishRemoteLink.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdatePublishButtons()
        {
            var ready = !_isPublishing
                        && PublishTargetCombo.SelectedItem is PublishProfileItem
                        && PublishDiagramCombo.SelectedItem is DiagramChoiceItem
                        && PublishMetadataService.GetFileKey(_tabService.ActiveTab?.FilePath) != null;
            PublishNowButton.IsEnabled = ready;
            PublishDryRunButton.IsEnabled = ready;
            PublishTargetCombo.IsEnabled = !_isPublishing;
            PublishDiagramCombo.IsEnabled = !_isPublishing;
            PublishManageButton.IsEnabled = !_isPublishing;
            PublishCancelButton.Visibility = _isPublishing ? Visibility.Visible : Visibility.Collapsed;
            PublishProgressRing.IsActive = _isPublishing;
            PublishProgressRing.Visibility = _isPublishing ? Visibility.Visible : Visibility.Collapsed;
        }

        private sealed record PublishContext(PublishTargetProfile Profile, string FilePath, int DiagramIndex, string Title, string Source);

        /// <summary>The selected target + diagram with the current source; null (and a status message) when something is missing.</summary>
        private PublishContext? GetPublishContext()
        {
            if (PublishTargetCombo.SelectedItem is not PublishProfileItem target)
            {
                PublishStatusText.Text = PublishSyncService.NoProfileMessage;
                return null;
            }
            var path = _tabService.ActiveTab?.FilePath;
            if (PublishMetadataService.GetFileKey(path) == null || string.IsNullOrEmpty(path))
            {
                PublishStatusText.Text = PublishSyncService.UnsavedFileMessage;
                return null;
            }
            if (PublishDiagramCombo.SelectedItem is not DiagramChoiceItem diagram)
            {
                PublishStatusText.Text = "Choose a diagram to publish.";
                return null;
            }
            var source = GetDiagramSource(GetEditorText(), IsActiveDocumentMarkdown(), diagram.Index);
            if (source == null)
            {
                PublishStatusText.Text = "The diagram changed. Pick it again.";
                RefreshPublishDiagramChoices(preferCaret: false);
                return null;
            }
            return new PublishContext(target.Profile, path, diagram.Index, diagram.Title, source);
        }

        #endregion

        #region Publish: dry run and publish

        private async void PublishDryRunButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dryRun = await BuildPublishDryRunAsync();
                if (dryRun != null) PublishStatusText.Text = dryRun.IsValid ? dryRun.Summary : dryRun.Error ?? dryRun.Summary;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish dry run failed: {ex.Message}");
                PublishStatusText.Text = "The dry run failed.";
            }
        }

        /// <summary>Builds the Dry-Run Preview (no network, no token) and fills the list and body preview.</summary>
        private async Task<PublishDryRun?> BuildPublishDryRunAsync()
        {
            var context = GetPublishContext();
            if (context == null) return null;
            var svg = await GetDiagramSvgAtAsync(context.DiagramIndex);
            var dryRun = PublishSync.DryRun(context.Profile.Id, context.FilePath, context.DiagramIndex, context.Title, context.Source, svg);

            _publishCallItems.Clear();
            var number = 1;
            foreach (var call in dryRun.Calls) _publishCallItems.Add(new PublishCallItem(number++, call));
            PublishBodyPreviewText.Text = dryRun.Calls.LastOrDefault(c => !string.IsNullOrEmpty(c.BodyPreview))?.BodyPreview ?? string.Empty;
            _logger.LogInformation($"Publish dry run: {dryRun.Calls.Count} call(s), valid={dryRun.IsValid}");
            return dryRun;
        }

        private async void PublishNowButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isPublishing) return;
                if (PublishSettings.LoadConfirmBeforePublish())
                {
                    var dryRun = await BuildPublishDryRunAsync();
                    if (dryRun == null) return;
                    if (!dryRun.IsValid)
                    {
                        PublishStatusText.Text = dryRun.Error ?? dryRun.Summary;
                        return;
                    }
                    PublishConfirmText.Text = dryRun.Summary;
                    PublishConfirmFlyout.ShowAt(PublishNowButton);
                    return;
                }
                await PublishSelectedDiagramAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish failed: {ex.Message}");
            }
        }

        private async void PublishConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            PublishConfirmFlyout.Hide();
            try
            {
                await PublishSelectedDiagramAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish failed: {ex.Message}");
            }
        }

        private void PublishCancelButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _publishCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished
            }
        }

        /// <summary>Publishes (or re-syncs) the selected diagram; one publish at a time per window.</summary>
        private async Task PublishSelectedDiagramAsync()
        {
            if (_isPublishing) return;
            var context = GetPublishContext();
            if (context == null) return;

            _isPublishing = true;
            _publishCts = new CancellationTokenSource();
            UpdatePublishButtons();
            PublishStatusText.Text = "Publishing…";
            try
            {
                var svg = await GetDiagramSvgAtAsync(context.DiagramIndex);
                byte[]? png = null;
                if (context.Profile.AttachmentFormat == PublishAttachmentFormat.Png
                    && context.Profile.Provider is PublishProviderKind.ConfluenceCloud or PublishProviderKind.ConfluenceServer
                    && !string.IsNullOrEmpty(svg))
                {
                    png = await RasterizeSvgWithWhiteBackgroundAsync(svg, 2.0f);
                    if (png.Length == 0) png = null;
                }

                var result = await PublishSync.PublishAsync(context.Profile.Id, context.FilePath, context.DiagramIndex, context.Title,
                    context.Source, svg, png, _publishCts.Token);
                if (_isClosed) return;

                if (result.Success)
                {
                    var version = result.RemoteVersion is int v ? " · v" + v.ToString(CultureInfo.InvariantCulture) : string.Empty;
                    PublishStatusText.Text = $"{(result.Created ? "Published" : "Re-synced")} {DateTime.Now.ToString("HH:mm", CultureInfo.CurrentCulture)}{version}. {result.Message}".Trim();
                    ShowToast(result.Created ? "Diagram published" : "Diagram re-synced");
                }
                else
                {
                    var retry = result.RetryAfter is { } wait ? $" Try again in {System.Math.Ceiling(wait.TotalSeconds):0} s." : string.Empty;
                    PublishStatusText.Text = result.Message + retry;
                }
                _logger.LogInformation($"Publish finished: success={result.Success}, kind={result.ErrorKind}, provider={context.Profile.Provider}");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish failed: {ex.GetType().Name}");
                PublishStatusText.Text = "The publish failed.";
            }
            finally
            {
                _isPublishing = false;
                _publishCts?.Dispose();
                _publishCts = null;
                if (!_isClosed)
                {
                    UpdatePublishButtons();
                    RefreshPublishTargets();
                    RefreshPublishStatus();
                }
            }
        }

        #endregion

        #region Publish: target profiles dialog

        private async void PublishManageButton_Click(object sender, RoutedEventArgs e)
        {
            if (IsContentDialogOpen() || _isClosed || _isPublishing) return;
            try
            {
                RefreshPublishDialogList((PublishTargetCombo.SelectedItem as PublishProfileItem)?.Id);
                if (PublishProfileList.SelectedItem == null) LoadPublishProfileIntoForm(null);
                PublishTokenPasswordBox.Password = string.Empty;
                PublishTestInfoBar.IsOpen = false;
                await PrepareDialog(PublishProfileDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish targets dialog failed: {ex.Message}");
            }
            finally
            {
                PublishTokenPasswordBox.Password = string.Empty;
                RefreshPublishTargets();
                if (_editingPublishProfileId != null && _publishTargetItems.FirstOrDefault(p => p.Id == _editingPublishProfileId) is { } edited)
                {
                    PublishTargetCombo.SelectedItem = edited;
                    PublishSettings.SaveLastProfileId(edited.Id);
                }
                ClearPublishDryRun();
                RefreshPublishStatus();
            }
        }

        private void PublishProfileDialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
        {
            // Never keep a typed token around
            PublishTokenPasswordBox.Password = string.Empty;
        }

        private void RefreshPublishDialogList(string? selectId)
        {
            _isPopulatingPublish = true;
            try
            {
                _publishDialogItems.Clear();
                foreach (var profile in PublishMetadata.Profiles)
                {
                    _publishDialogItems.Add(new PublishProfileItem(profile, PublishSecrets.HasSecret(profile.Id)));
                }
                PublishProfileList.SelectedItem = _publishDialogItems.FirstOrDefault(p => p.Id == selectId) ?? _publishDialogItems.FirstOrDefault();
            }
            finally
            {
                _isPopulatingPublish = false;
            }
            LoadPublishProfileIntoForm((PublishProfileList.SelectedItem as PublishProfileItem)?.Profile);
        }

        private void PublishProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingPublish) return;
            if (PublishProfileList.SelectedItem is PublishProfileItem item) LoadPublishProfileIntoForm(item.Profile);
        }

        private void PublishAddProfileButton_Click(object sender, RoutedEventArgs e)
        {
            _isPopulatingPublish = true;
            try
            {
                PublishProfileList.SelectedItem = null;
            }
            finally
            {
                _isPopulatingPublish = false;
            }
            LoadPublishProfileIntoForm(null);
            PublishProfileNameBox.Focus(FocusState.Programmatic);
        }

        private void LoadPublishProfileIntoForm(PublishTargetProfile? profile)
        {
            _editingPublishProfileId = profile?.Id;
            _isPopulatingPublish = true;
            try
            {
                var provider = profile?.Provider ?? PublishProviderKind.ConfluenceCloud;
                PublishProviderCombo.SelectedItem = PublishProviderCombo.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => string.Equals(i.Tag as string, provider.ToString(), StringComparison.Ordinal));
                PublishProfileNameBox.Text = profile?.Name ?? string.Empty;
                PublishBaseUrlBox.Text = profile?.BaseUrl ?? string.Empty;
                PublishPageIdBox.Text = profile?.PageId ?? string.Empty;
                PublishEmailBox.Text = profile?.Email ?? string.Empty;
                PublishRepositoryBox.Text = profile?.Repository ?? string.Empty;
                PublishPrNumberBox.Text = profile?.PullRequestNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                PublishImageTemplateBox.Text = profile?.ImageUrlTemplate ?? string.Empty;
                PublishAttachmentFormatCombo.SelectedIndex = profile?.AttachmentFormat == PublishAttachmentFormat.Png ? 1 : 0;
                PublishIncludeSourceCheckBox.IsChecked = profile?.IncludeSource ?? true;
                PublishIncludeMetadataCheckBox.IsChecked = profile?.IncludeMetadata ?? true;
                LoadPublishV210Fields(profile);
            }
            finally
            {
                _isPopulatingPublish = false;
            }
            PublishTokenPasswordBox.Password = string.Empty;
            PublishValidationText.Visibility = Visibility.Collapsed;
            PublishTestInfoBar.IsOpen = false;
            PublishDeleteProfileButton.IsEnabled = profile != null;
            UpdatePublishProviderFields();
            UpdatePublishTokenStatus();
        }

        private PublishProviderKind SelectedPublishProvider() =>
            (PublishProviderCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && Enum.TryParse<PublishProviderKind>(tag, out var kind)
                ? kind
                : PublishProviderKind.ConfluenceCloud;

        private void PublishProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingPublish) return;
            UpdatePublishProviderFields();
        }

        /// <summary>Shows only the fields the provider uses.</summary>
        private void UpdatePublishProviderFields()
        {
            var kind = SelectedPublishProvider();
            var confluence = kind is PublishProviderKind.ConfluenceCloud or PublishProviderKind.ConfluenceServer;
            var github = kind == PublishProviderKind.GitHubPullRequest;
            var notion = kind == PublishProviderKind.Notion;
            var jira = kind == PublishProviderKind.JiraCloud;

            PublishBaseUrlBox.Visibility = notion ? Visibility.Collapsed : Visibility.Visible;
            PublishBaseUrlBox.Header = github ? "API base URL" : "Base URL";
            PublishBaseUrlBox.PlaceholderText = kind switch
            {
                PublishProviderKind.GitHubPullRequest => PublishTargetValidator.DefaultGitHubApiBase,
                PublishProviderKind.ConfluenceServer => "https://confluence.acme.local",
                PublishProviderKind.JiraCloud => "https://acme.atlassian.net",
                _ => "https://acme.atlassian.net/wiki"
            };
            PublishPageIdBox.Visibility = github || jira ? Visibility.Collapsed : Visibility.Visible;
            PublishPageIdBox.Header = notion ? "Notion page ID or page URL" : "Confluence page ID or page URL";
            PublishEmailBox.Visibility = kind is PublishProviderKind.ConfluenceCloud or PublishProviderKind.JiraCloud ? Visibility.Visible : Visibility.Collapsed;
            PublishGitHubFieldsPanel.Visibility = github ? Visibility.Visible : Visibility.Collapsed;
            PublishImageTemplateBox.Visibility = github ? Visibility.Visible : Visibility.Collapsed;
            PublishAttachmentFormatCombo.Visibility = confluence ? Visibility.Visible : Visibility.Collapsed;
            PublishIncludeSourceCheckBox.Visibility = confluence ? Visibility.Visible : Visibility.Collapsed;
            PublishIncludeMetadataCheckBox.Visibility = notion ? Visibility.Visible : Visibility.Collapsed;
            PublishTokenHintText.Text = kind switch
            {
                PublishProviderKind.ConfluenceCloud => "Atlassian API token (with the e-mail above). Stored encrypted for your Windows account; never shown again.",
                PublishProviderKind.ConfluenceServer => "Confluence Personal Access Token. Stored encrypted for your Windows account; never shown again.",
                PublishProviderKind.GitHubPullRequest => "GitHub fine-grained PAT with Pull requests: Read and write (or classic repo). Stored encrypted; never shown again.",
                PublishProviderKind.JiraCloud => "Atlassian API token (with the e-mail above). Stored encrypted for your Windows account; never shown again.",
                _ => "Notion internal integration secret (share the page with the integration). Stored encrypted; never shown again."
            };
            UpdatePublishV210Fields(kind);
        }

        /// <summary>The form as a profile (the id is kept when editing, new otherwise).</summary>
        private PublishTargetProfile ReadPublishProfileForm()
        {
            var kind = SelectedPublishProvider();
            int? prNumber = int.TryParse(PublishPrNumberBox.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
            var baseUrl = string.IsNullOrWhiteSpace(PublishBaseUrlBox.Text) && kind == PublishProviderKind.GitHubPullRequest
                ? PublishTargetValidator.DefaultGitHubApiBase
                : PublishBaseUrlBox.Text?.Trim();
            return new PublishTargetProfile(_editingPublishProfileId ?? PublishTargetValidator.NewProfileId(), PublishProfileNameBox.Text?.Trim() ?? string.Empty, kind)
            {
                BaseUrl = kind == PublishProviderKind.Notion ? null : baseUrl,
                PageId = kind is PublishProviderKind.GitHubPullRequest or PublishProviderKind.JiraCloud ? null : PublishPageIdBox.Text?.Trim(),
                Email = kind is PublishProviderKind.ConfluenceCloud or PublishProviderKind.JiraCloud ? PublishEmailBox.Text?.Trim() : null,
                Repository = kind == PublishProviderKind.GitHubPullRequest ? PublishRepositoryBox.Text?.Trim() : null,
                PullRequestNumber = kind == PublishProviderKind.GitHubPullRequest ? prNumber : null,
                ImageUrlTemplate = kind == PublishProviderKind.GitHubPullRequest && !string.IsNullOrWhiteSpace(PublishImageTemplateBox.Text)
                    ? PublishImageTemplateBox.Text.Trim()
                    : null,
                AttachmentFormat = PublishAttachmentFormatCombo.SelectedIndex == 1 ? PublishAttachmentFormat.Png : PublishAttachmentFormat.Svg,
                IncludeSource = PublishIncludeSourceCheckBox.IsChecked != false,
                IncludeMetadata = PublishIncludeMetadataCheckBox.IsChecked != false,
                // v2.1 (MainWindow.V210Wiki.cs)
                IssueKey = kind == PublishProviderKind.JiraCloud ? PublishIssueKeyBox.Text?.Trim().ToUpperInvariant() : null,
                JiraTarget = kind == PublishProviderKind.JiraCloud ? SelectedJiraTarget() : JiraPublishTarget.Comment,
                RoundTripMetadata = WikiAdapterRegistry.FormatFor(kind) != null && PublishRoundTripCheckBox.IsChecked == true
            };
        }

        private void ShowPublishValidation(string? message)
        {
            PublishValidationText.Text = message ?? string.Empty;
            PublishValidationText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void PublishSaveProfileButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var profile = ReadPublishProfileForm();
                var validation = PublishTargetValidator.ValidateProfile(profile, PublishMetadata.Profiles);
                if (!validation.IsValid)
                {
                    ShowPublishValidation(validation.Error);
                    return;
                }
                if (!PublishMetadata.SaveProfile(profile, out var error))
                {
                    ShowPublishValidation(error);
                    return;
                }

                ShowPublishValidation(null);
                _editingPublishProfileId = profile.Id;
                RefreshPublishDialogList(profile.Id);
                if (validation.Warnings.Count > 0)
                {
                    PublishTestInfoBar.Severity = InfoBarSeverity.Warning;
                    PublishTestInfoBar.Title = "Saved";
                    PublishTestInfoBar.Message = string.Join(" ", validation.Warnings);
                    PublishTestInfoBar.IsOpen = true;
                }
                _logger.LogInformation($"Publish target saved ({profile.Provider})");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish target not saved: {ex.Message}");
                ShowPublishValidation("The target couldn't be saved.");
            }
        }

        private void PublishConfirmDeleteProfileButton_Click(object sender, RoutedEventArgs e)
        {
            PublishDeleteProfileFlyout.Hide();
            var id = _editingPublishProfileId;
            if (id == null) return;
            try
            {
                if (!PublishSync.DeleteProfile(id))
                {
                    ShowPublishValidation(PublishMetadata.IsReadOnly ? PublishMetadataService.ReadOnlyError : "The target couldn't be deleted.");
                    return;
                }
                _editingPublishProfileId = null;
                RefreshPublishDialogList(null);
                _logger.LogInformation("Publish target deleted");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish target not deleted: {ex.Message}");
            }
        }

        private void UpdatePublishTokenStatus()
        {
            var id = _editingPublishProfileId;
            var saved = id != null && PublishSecrets.HasSecret(id);
            PublishTokenStatusText.Text = id == null
                ? "Save the target first"
                : saved ? (PublishSecrets.IsPersistent ? "Saved ✓" : "Saved for this session ✓") : "Not saved";
            PublishSaveTokenButton.IsEnabled = id != null;
            PublishRemoveTokenButton.IsEnabled = saved;
            PublishTestConnectionButton.IsEnabled = id != null && !_isTestingPublishConnection;
        }

        private void PublishSaveTokenButton_Click(object sender, RoutedEventArgs e)
        {
            var id = _editingPublishProfileId;
            if (id == null || PublishMetadata.GetProfile(id) == null)
            {
                PublishTokenPasswordBox.Password = string.Empty;
                ShowPublishValidation("Save the target first, then add its token.");
                return;
            }
            try
            {
                var ok = PublishSecrets.TrySetSecret(id, PublishTokenPasswordBox.Password, out var error);
                PublishTokenPasswordBox.Password = string.Empty;
                ShowPublishValidation(ok ? null : error ?? "The value couldn't be saved.");
                if (ok) _logger.LogInformation("Publish credential saved for a target");
            }
            catch (Exception ex)
            {
                PublishTokenPasswordBox.Password = string.Empty;
                _logger.LogWarning($"Publish credential not saved: {ex.GetType().Name}");
                ShowPublishValidation("The value couldn't be saved.");
            }
            UpdatePublishTokenStatus();
            RefreshPublishDialogList(id);
        }

        private void PublishRemoveTokenButton_Click(object sender, RoutedEventArgs e)
        {
            var id = _editingPublishProfileId;
            if (id == null) return;
            try
            {
                PublishSecrets.RemoveSecret(id);
                PublishTokenPasswordBox.Password = string.Empty;
                _logger.LogInformation("Publish credential removed for a target");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Publish credential not removed: {ex.GetType().Name}");
            }
            UpdatePublishTokenStatus();
            RefreshPublishDialogList(id);
        }

        private async void PublishTestConnectionButton_Click(object sender, RoutedEventArgs e)
        {
            var id = _editingPublishProfileId;
            if (id == null || _isTestingPublishConnection) return;
            _isTestingPublishConnection = true;
            UpdatePublishTokenStatus();
            PublishTestInfoBar.Severity = InfoBarSeverity.Informational;
            PublishTestInfoBar.Title = "Testing…";
            PublishTestInfoBar.Message = string.Empty;
            PublishTestInfoBar.IsOpen = true;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(PublishSettings.LoadTimeoutSeconds() + 5));
                var result = await PublishSync.TestConnectionAsync(id, cts.Token);
                PublishTestInfoBar.Severity = result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error;
                PublishTestInfoBar.Title = result.Success ? "Connected" : "Connection failed";
                PublishTestInfoBar.Message = result.Message;
                _logger.LogInformation($"Publish connection test: success={result.Success}, kind={result.ErrorKind}");
            }
            catch (Exception ex)
            {
                PublishTestInfoBar.Severity = InfoBarSeverity.Error;
                PublishTestInfoBar.Title = "Connection failed";
                PublishTestInfoBar.Message = "The connection test failed.";
                _logger.LogWarning($"Publish connection test failed: {ex.GetType().Name}");
            }
            finally
            {
                _isTestingPublishConnection = false;
                UpdatePublishTokenStatus();
            }
        }

        #endregion
    }
}
