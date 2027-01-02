// MainWindow.CoEdit.cs
// Partial class for MainWindow containing LAN Co-Edit (v1.8, spec §3.5.1–3.5.4): the CoEditFlyout on
// CoEditButton (Host / Join, then the live Hosting / Joined views), the host side (CoEditSession +
// LanCoEditServerService over TcpListener, loopback by default) and the guest side
// (LanCoEditClientService, a transient tab that is never saved in the session). Remote text lands in
// the editor as one minimal replacement (TextPatch.Compute → SetSelection + SelectedText, C26), so the
// caret, scroll and undo history survive; local edits are sent at most every 150 ms. Presence: peer
// chips in the popover, coloured outlines in the preview (window.setPeerCursors) and ticks in
// CoEditGutter. The PIN only lives in the PasswordBox until it's hashed or sent, and is never logged.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region LAN Co-Edit

        private enum CoEditMode { Idle, Hosting, Joined }

        private static readonly TimeSpan CoEditTickInterval = TimeSpan.FromMilliseconds(150);

        private CoEditSettingsService? _coEditSettingsService;
        private readonly ObservableCollection<CoEditPeerItem> _coEditPeers = new();
        private readonly Dictionary<Guid, string> _transientTabTitles = new();
        private CoEditMode _coEditMode = CoEditMode.Idle;
        private LanCoEditServerService? _coEditServer;
        private LanCoEditClientService? _coEditClient;
        private DispatcherQueueTimer? _coEditTimer;
        private Guid? _coEditTabId;
        private string _coEditRoom = string.Empty;
        private string _coEditSelfPeerId = string.Empty;
        private string _coEditUrl = string.Empty;
        private long _coEditEditorRevision;
        private string _coEditLastSyncedText = string.Empty;
        private string? _coEditLastSentText;
        private bool _coEditDocDirty;
        private bool _coEditCursorDirty;
        private bool _coEditPresenceDirty;
        private bool _applyingRemotePatch;
        private bool _coEditBusy;
        private bool _coEditReadOnlyToggleUpdating;
        private int _coEditTickCount;
        private string? _coEditLastPeerCursorJson;
        private string? _coEditLastRenderedCode;
        private string? _coEditElementsText;
        private IReadOnlyList<DiagramElement> _coEditElements = Array.Empty<DiagramElement>();
        private CoEditDocumentUpdate? _coEditPendingGuestUpdate;
        private CoEditJoinTarget? _coEditLastJoinTarget;

        private CoEditSettingsService CoEditSettings =>
            _coEditSettingsService ??= ResolveAppService<CoEditSettingsService>() ?? new CoEditSettingsService();

        /// <summary>Called once from MainWindow_Loaded (before the WebView2 init).</summary>
        private void InitializeCoEditAndSnapshot()
        {
            try
            {
                CoEditPeerList.ItemsSource = _coEditPeers;
                CodeEditor.TextChanged += CoEdit_EditorTextChanged;
                CodeEditor.SelectionChanged += CoEdit_EditorSelectionChanged;
                CoEditGutter.SizeChanged += (_, _) => UpdateCoEditGutter();
                UpdateCoEditChrome();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Co-edit initialization failed: {ex.Message}", ex);
            }
        }

        /// <summary>Ctrl+Shift+H / Tools > LAN Co-Edit…: opens CoEditFlyout on CoEditButton.</summary>
        private void ShowCoEditPopover()
        {
            if (_isClosed || IsContentDialogOpen()) return;
            try
            {
                if (CoEditButton.XamlRoot != null && CoEditButton.Visibility == Visibility.Visible && CoEditButton.ActualWidth > 0)
                {
                    CoEditFlyout.ShowAt(CoEditButton);
                }
                else if (Content is FrameworkElement root)
                {
                    // Toolbar hidden (Focus Mode): anchor to the window content instead
                    CoEditFlyout.ShowAt(root);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit popover not shown: {ex.Message}");
            }
        }

        private void CoEditMenuItem_Click(object sender, RoutedEventArgs e) => ShowCoEditPopover();

        private void CoEditFlyout_Opening(object sender, object e)
        {
            try
            {
                if (_coEditMode == CoEditMode.Idle) PrepareCoEditIdleFields();
                UpdateCoEditChrome();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit popover refresh failed: {ex.Message}");
            }
        }

        /// <summary>Called from CleanupOnClose: stops a hosted server / leaves a joined session. Never throws.</summary>
        private void StopCoEditOnClose()
        {
            try
            {
                _coEditTimer?.Stop();
                var server = _coEditServer;
                var client = _coEditClient;
                DetachCoEditServer();
                DetachCoEditClient();
                _coEditServer = null;
                _coEditClient = null;
                _coEditMode = CoEditMode.Idle;
                var pending = new List<Task>();
                if (server != null) pending.Add(server.StopAsync());
                if (client != null) pending.Add(client.LeaveAsync());
                if (pending.Count > 0)
                {
                    // Peers get "shutting down" + close 1001; don't hold the window longer than the protocol allows
                    Task.WaitAny(new[] { Task.WhenAll(pending) }, CoEditLimits.ShutdownTimeout);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit shutdown on close: {ex.Message}");
            }
        }

        #region Idle: Host / Join fields

        private void PrepareCoEditIdleFields()
        {
            var active = _tabService.ActiveTab;
            CoEditHostDocText.Text = active == null
                ? "Open a document to share it."
                : "Share the active document: " + GetTabDisplayName(active);

            if (string.IsNullOrWhiteSpace(CoEditNameBox.Text))
            {
                var saved = CoEditSettings.LoadDisplayName();
                CoEditNameBox.Text = string.IsNullOrWhiteSpace(saved) ? DefaultCoEditDisplayName() : saved;
            }

            var savedBind = CoEditSettings.LoadBind();
            var options = new List<CoEditBindOption> { new("This computer only (localhost)", CoEditSettingsService.BindLoopback) };
            try
            {
                foreach (var address in new LanAddressProvider().GetPrivateIPv4Addresses())
                {
                    var text = address.ToString();
                    options.Add(new CoEditBindOption("LAN: " + text, text));
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"LAN addresses not listed: {ex.Message}");
            }
            options.Add(new CoEditBindOption("All network adapters", CoEditSettingsService.BindAll));
            CoEditBindCombo.ItemsSource = options;
            CoEditBindCombo.SelectedItem = options.FirstOrDefault(o => string.Equals(o.Value, savedBind, StringComparison.OrdinalIgnoreCase)) ?? options[0];

            CoEditPortBox.Value = CoEditSettings.LoadPort();
            CoEditDefaultRoleCombo.SelectedIndex = CoEditSettings.LoadDefaultRole() == CoEditRole.ReadOnlyViewer ? 1 : 0;

            if (string.IsNullOrWhiteSpace(CoEditJoinAddressBox.Text))
            {
                CoEditJoinAddressBox.Text = CoEditSettings.LoadLastJoinAddress();
            }

            CoEditHostButton.IsEnabled = active != null && !_coEditBusy;
            UpdateCoEditModePanels();
            UpdateCoEditLanWarning();
        }

        /// <summary>The Windows user's first name ("dana.lee" → "Dana").</summary>
        private static string DefaultCoEditDisplayName()
        {
            var user = Environment.UserName ?? string.Empty;
            var first = user.Split(new[] { ' ', '.', '_', '-' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            if (first.Length == 0) return "Guest";
            first = first.Length > CoEditLimits.MaxNameLength ? first[..CoEditLimits.MaxNameLength] : first;
            return char.ToUpperInvariant(first[0]) + first[1..];
        }

        private bool IsCoEditJoinModeSelected => CoEditModeSelectorBar.SelectedItem == CoEditJoinModeItem;

        private void CoEditModeSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            UpdateCoEditModePanels();
        }

        private void UpdateCoEditModePanels()
        {
            var join = IsCoEditJoinModeSelected;
            CoEditHostPanel.Visibility = join ? Visibility.Collapsed : Visibility.Visible;
            CoEditJoinPanel.Visibility = join ? Visibility.Visible : Visibility.Collapsed;
            UpdateCoEditLanWarning();
        }

        private void CoEditBindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateCoEditLanWarning();
        }

        private void CoEditPinPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateCoEditLanWarning();
        }

        /// <summary>LAN without a PIN: anyone on the network who learns the room code can join.</summary>
        private void UpdateCoEditLanWarning()
        {
            var lan = CoEditBindCombo.SelectedItem is CoEditBindOption option
                && !string.Equals(option.Value, CoEditSettingsService.BindLoopback, StringComparison.OrdinalIgnoreCase);
            CoEditLanInfoBar.IsOpen = !IsCoEditJoinModeSelected && lan && CoEditPinPasswordBox.Password.Length == 0;
        }

        #endregion

        #region Hosting

        private async void CoEditHostButton_Click(object sender, RoutedEventArgs e)
        {
            if (_coEditMode != CoEditMode.Idle || _coEditBusy) return;
            var active = _tabService.ActiveTab;
            if (active == null) return;

            var pinText = CoEditPinPasswordBox.Password;
            CoEditPinPasswordBox.Password = string.Empty;
            _coEditBusy = true;
            CoEditHostButton.IsEnabled = false;
            CoEditInfoBar.IsOpen = false;
            LanCoEditServerService? server = null;
            try
            {
                SyncEditorToActiveTab();
                var text = NormalizeCoEditText(GetEditorText());
                if (!CoEditSession.IsShareable(text))
                {
                    ShowCoEditMessage(InfoBarSeverity.Error, "The document is too large to share (900 KB maximum).");
                    return;
                }

                var name = CleanCoEditName(CoEditNameBox.Text);
                var port = double.IsNaN(CoEditPortBox.Value) ? CoEditSettingsService.DefaultPort : CoEditPortBox.Value;
                if (!CoEditSettingsService.IsValidPort(port) || port != System.Math.Floor(port))
                {
                    ShowCoEditMessage(InfoBarSeverity.Warning, "Use port 0 (any free port) or a port from 1024 to 65535.");
                    return;
                }
                if (pinText.Length > 0 && !CoEditPinHasher.IsValidPin(pinText))
                {
                    ShowCoEditMessage(InfoBarSeverity.Warning, "The PIN must be 4 to 8 digits.");
                    return;
                }

                var bind = (CoEditBindCombo.SelectedItem as CoEditBindOption)?.Value ?? CoEditSettingsService.BindLoopback;
                var role = CoEditDefaultRoleCombo.SelectedIndex == 1 ? CoEditRole.ReadOnlyViewer : CoEditRole.Editor;
                CoEditSettings.SaveDisplayName(name);
                CoEditSettings.SavePort((int)port);
                CoEditSettings.SaveBind(bind);
                CoEditSettings.SaveDefaultRole(role);

                // PBKDF2 (50,000 iterations) off the UI thread; only the salted hash is kept
                var secret = pinText;
                var pinHash = secret.Length > 0 ? await Task.Run(() => CoEditPinHasher.Hash(secret)) : null;

                var room = CoEditRoomCode.Generate();
                var session = new CoEditSession(room, text, active.FileName, IsActiveDocumentMarkdown(), name, pinHash, role);
                server = new LanCoEditServerService(session, CoEditSettingsService.ResolveBindAddress(bind), (int)port, _logger);
                AttachCoEditServer(server);
                await server.StartAsync();

                _coEditServer = server;
                server = null;
                _coEditMode = CoEditMode.Hosting;
                _coEditRoom = session.Room;
                _coEditSelfPeerId = CoEditSession.HostPeerId;
                _coEditTabId = active.Id;
                _coEditEditorRevision = _coEditServer.Revision;
                _coEditLastSyncedText = text;
                _coEditLastSentText = null;
                _coEditUrl = _coEditServer.GetInviteUrl(ResolveCoEditInviteHost(bind));
                RebuildCoEditPeers(_coEditServer.Peers, CoEditSession.HostPeerId, viewerIsHost: true);
                StartCoEditTimer();
                UpdateCoEditChrome();
                ShowToast("Co-edit session started: room " + V180Display.RoomCodeDisplay(_coEditRoom));
                _logger.LogInformation($"Co-edit hosting room on port {_coEditServer.Port} (bind {bind})");
            }
            catch (CoEditServerException ex)
            {
                ShowCoEditMessage(InfoBarSeverity.Error, ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Co-edit host failed: {ex.GetType().Name}", ex);
                ShowCoEditMessage(InfoBarSeverity.Error, "The session couldn't be started.");
            }
            finally
            {
                if (server != null)
                {
                    DetachCoEditServer(server);
                    _ = server.StopAsync();
                }
                CoEditPinPasswordBox.Password = string.Empty;
                _coEditBusy = false;
                CoEditHostButton.IsEnabled = _coEditMode == CoEditMode.Idle;
            }
        }

        /// <summary>The address shown in the invite URL: the bound IPv4, else the first LAN address for "all", else 127.0.0.1.</summary>
        private static string ResolveCoEditInviteHost(string bind)
        {
            if (string.Equals(bind, CoEditSettingsService.BindLoopback, StringComparison.OrdinalIgnoreCase)) return "127.0.0.1";
            if (IPAddress.TryParse(bind, out var address)) return address.ToString();
            try
            {
                return new LanAddressProvider().GetPrivateIPv4Addresses().FirstOrDefault()?.ToString() ?? "127.0.0.1";
            }
            catch (Exception)
            {
                return "127.0.0.1";
            }
        }

        private void AttachCoEditServer(LanCoEditServerService server)
        {
            server.RemoteDocumentChanged += CoEditServer_RemoteDocumentChanged;
            server.CursorMoved += CoEditServer_CursorMoved;
            server.PeersChanged += CoEditServer_PeersChanged;
            server.PeerLeft += CoEditServer_PeerLeft;
            server.JoinRejected += CoEditServer_JoinRejected;
            server.Stopped += CoEditServer_Stopped;
        }

        private void DetachCoEditServer(LanCoEditServerService? server = null)
        {
            server ??= _coEditServer;
            if (server == null) return;
            server.RemoteDocumentChanged -= CoEditServer_RemoteDocumentChanged;
            server.CursorMoved -= CoEditServer_CursorMoved;
            server.PeersChanged -= CoEditServer_PeersChanged;
            server.PeerLeft -= CoEditServer_PeerLeft;
            server.JoinRejected -= CoEditServer_JoinRejected;
            server.Stopped -= CoEditServer_Stopped;
        }

        // Server events fire on background threads: everything is marshalled to the UI thread.

        private void CoEditServer_RemoteDocumentChanged(object? sender, CoEditRemoteDocumentChange change) =>
            DispatcherQueue.TryEnqueue(() => { if (ReferenceEquals(sender, _coEditServer)) OnHostRemoteDocument(change); });

        private void CoEditServer_CursorMoved(object? sender, CoEditPeerCursor cursor) =>
            DispatcherQueue.TryEnqueue(() => { if (ReferenceEquals(sender, _coEditServer)) UpdateCoEditPeerCursor(cursor.Peer.PeerId, cursor.Line, cursor.Column); });

        private void CoEditServer_PeersChanged(object? sender, IReadOnlyList<CoEditPeer> peers) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(sender, _coEditServer)) return;
                var known = new HashSet<string>(_coEditPeers.Select(p => p.PeerId));
                foreach (var peer in peers.Where(p => !known.Contains(p.PeerId) && p.PeerId != CoEditSession.HostPeerId))
                {
                    ShowToast($"{peer.Name} joined the co-edit session");
                }
                RebuildCoEditPeers(peers, CoEditSession.HostPeerId, viewerIsHost: true);
                UpdateCoEditChrome();
            });

        private void CoEditServer_PeerLeft(object? sender, CoEditPeerDeparture departure) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(sender, _coEditServer)) return;
                var verb = departure.Reason == CoEditLeaveReasons.Removed ? "was removed from" : "left";
                ShowToast($"{departure.Peer.Name} {verb} the co-edit session");
                var item = _coEditPeers.FirstOrDefault(p => p.PeerId == departure.Peer.PeerId);
                if (item != null) _coEditPeers.Remove(item);
                _coEditPresenceDirty = true;
                UpdateCoEditChrome();
            });

        private void CoEditServer_JoinRejected(object? sender, CoEditJoinRejection rejection) =>
            _logger.LogInformation($"Co-edit join refused ({rejection.Code}) from {rejection.RemoteAddress}");

        private void CoEditServer_Stopped(object? sender, EventArgs e) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(sender, _coEditServer)) EndCoEditSession("The co-edit session ended.");
            });

        /// <summary>A guest's accepted change: patched into the shared tab (merged with unsent host edits first).</summary>
        private void OnHostRemoteDocument(CoEditRemoteDocumentChange change)
        {
            var server = _coEditServer;
            var tab = GetCoEditTab();
            if (server == null || tab == null || change.Revision <= _coEditEditorRevision) return;

            var local = GetCoEditTabText(tab);
            if (!string.Equals(local, _coEditLastSyncedText, StringComparison.Ordinal))
            {
                // Unsent host edits: let the session merge them over the guest's change
                FlushHostEdit(tab, local);
                return;
            }

            TryApplyRemotePatch(tab, change.Text);
            _coEditEditorRevision = change.Revision;
            _coEditLastSyncedText = NormalizeCoEditText(change.Text);
            if (change.Conflict) ShowToast($"Overlapping edits with {change.AuthorName}: their version of those lines was kept");
        }

        /// <summary>Sends the host's text (based on the revision the editor last showed) and applies a merged result.</summary>
        private void FlushHostEdit(TabState tab, string text)
        {
            var server = _coEditServer;
            if (server == null) return;
            var result = server.HostEdit(text, _coEditEditorRevision);
            if (result.Accepted)
            {
                _coEditEditorRevision = result.Revision;
                var authoritative = NormalizeCoEditText(result.Text);
                if (!string.Equals(authoritative, text, StringComparison.Ordinal)) TryApplyRemotePatch(tab, authoritative);
                _coEditLastSyncedText = authoritative;
            }
            else if (result.Error != null)
            {
                // The popover is usually closed while typing
                ShowToast(result.Error.Message.Length > 0 ? result.Error.Message : "Co-edit: " + result.Error.Code);
            }
        }

        private async void CoEditStopButton_Click(object sender, RoutedEventArgs e) => await StopCoEditHostAsync();

        private async Task StopCoEditHostAsync()
        {
            var server = _coEditServer;
            if (server == null) return;
            try
            {
                DetachCoEditServer(server);
                EndCoEditSession("You stopped the co-edit session.");
                await server.StopAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Co-edit stop failed: {ex.GetType().Name}");
            }
        }

        private void CoEditReadOnlyToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_coEditReadOnlyToggleUpdating) return;
            try
            {
                _coEditServer?.SetReadOnly(CoEditReadOnlyToggle.IsOn);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit read-only toggle failed: {ex.Message}");
            }
        }

        private void CoEditPeerRoleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_coEditServer == null || sender is not FrameworkElement { Tag: string peerId }) return;
            var item = _coEditPeers.FirstOrDefault(p => p.PeerId == peerId);
            if (item == null) return;
            try
            {
                _coEditServer.SetRole(peerId, item.Role == CoEditRole.ReadOnlyViewer ? CoEditRole.Editor : CoEditRole.ReadOnlyViewer);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit role change failed: {ex.Message}");
            }
        }

        private void CoEditPeerRemoveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_coEditServer == null || sender is not FrameworkElement { Tag: string peerId }) return;
            try
            {
                _coEditServer.RemovePeer(peerId);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit remove failed: {ex.Message}");
            }
        }

        /// <summary>"Copy invite": the URL and the room code. Never the PIN.</summary>
        private async void CoEditCopyUrlButton_Click(object sender, RoutedEventArgs e)
        {
            if (_coEditMode != CoEditMode.Hosting || _coEditUrl.Length == 0) return;
            try
            {
                var invite = $"Join my MermaidDiagram co-edit session (Tools > LAN Co-Edit… > Join):\n{_coEditUrl}\nRoom code: {V180Display.RoomCodeDisplay(_coEditRoom)}";
                if (await _clipboardService.CopyTextToClipboardAsync(invite)) ShowToast("Invite copied");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit invite not copied: {ex.Message}");
            }
        }

        #endregion

        #region Joining

        private async void CoEditJoinButton_Click(object sender, RoutedEventArgs e)
        {
            if (_coEditMode != CoEditMode.Idle || _coEditBusy) return;

            var pinText = CoEditPinPasswordBox.Password;
            CoEditPinPasswordBox.Password = string.Empty;
            CoEditInfoBar.IsOpen = false;
            if (!CoEditJoinTarget.TryParse(CoEditJoinAddressBox.Text, CoEditRoomCodeBox.Text, out var target, out var error) || target == null)
            {
                ShowCoEditMessage(InfoBarSeverity.Warning, error ?? "Enter the host's address and room code.");
                return;
            }
            if (pinText.Length > 0 && !CoEditPinHasher.IsValidPin(pinText))
            {
                ShowCoEditMessage(InfoBarSeverity.Warning, "The PIN must be 4 to 8 digits.");
                return;
            }

            var name = CleanCoEditName(CoEditNameBox.Text);
            CoEditSettings.SaveDisplayName(name);
            CoEditSettings.SaveLastJoinAddress((CoEditJoinAddressBox.Text ?? string.Empty).Trim());
            await JoinCoEditAsync(target, name, pinText, CoEditJoinViewerCheckBox.IsChecked == true);
        }

        /// <summary>"Rejoin" after a disconnect (the PIN has to be typed again; it's never kept).</summary>
        private async void CoEditRejoinButton_Click(object sender, RoutedEventArgs e)
        {
            var target = _coEditLastJoinTarget;
            if (target == null || _coEditMode != CoEditMode.Idle || _coEditBusy) return;
            var pinText = CoEditPinPasswordBox.Password;
            CoEditPinPasswordBox.Password = string.Empty;
            CoEditInfoBar.IsOpen = false;
            await JoinCoEditAsync(target, CleanCoEditName(CoEditNameBox.Text), pinText, CoEditJoinViewerCheckBox.IsChecked == true);
        }

        private async Task JoinCoEditAsync(CoEditJoinTarget target, string name, string? pinText, bool wantViewer)
        {
            _coEditBusy = true;
            CoEditJoinButton.IsEnabled = false;
            var client = new LanCoEditClientService(_logger);
            AttachCoEditClient(client);
            _coEditClient = client;
            try
            {
                var welcome = await client.ConnectAsync(target, name, string.IsNullOrEmpty(pinText) ? null : pinText, wantViewer);
                if (!ReferenceEquals(client, _coEditClient)) return;

                _coEditLastJoinTarget = target;
                _coEditMode = CoEditMode.Joined;
                _coEditRoom = welcome.Room;
                _coEditSelfPeerId = welcome.PeerId;
                _coEditUrl = target.ToUrl();
                var text = NormalizeCoEditText(welcome.Doc.Text);
                _coEditEditorRevision = welcome.Doc.Revision;
                _coEditLastSyncedText = text;
                _coEditLastSentText = null;

                var peers = welcome.Peers.ToList();
                if (peers.All(p => p.PeerId != welcome.PeerId)) peers.Add(new CoEditPeer(welcome.PeerId, name, welcome.Role, welcome.Color));
                RebuildCoEditPeers(peers, welcome.PeerId, viewerIsHost: false);

                // The shared document opens in a transient tab (no path, never saved in the session)
                SyncEditorToActiveTab();
                var tab = _tabService.AddTab(string.Empty, text, welcome.Doc.IsMarkdown ? ContentType.MarkdownWithMermaid : ContentType.Mermaid);
                tab.IsTransient = true;
                _transientTabTitles[tab.Id] = V180Display.RoomCodeDisplay(welcome.Room) + " · " + welcome.Doc.FileName;
                _coEditTabId = tab.Id;
                await SwitchToTabAsync(tab);

                var pending = _coEditPendingGuestUpdate;
                _coEditPendingGuestUpdate = null;
                if (pending != null) OnGuestDocument(pending);

                StartCoEditTimer();
                ApplyCoEditEditorState();
                UpdateCoEditChrome();
                ShowToast(IsCoEditGuestReadOnly
                    ? "Read-only: the host controls editing"
                    : "Joined the co-edit session " + V180Display.RoomCodeDisplay(welcome.Room));
            }
            catch (CoEditClientException ex)
            {
                if (ReferenceEquals(client, _coEditClient)) ResetCoEditClient(client);
                ShowCoEditMessage(InfoBarSeverity.Error, ex.Message);
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(client, _coEditClient)) ResetCoEditClient(client);
                _logger.LogError($"Co-edit join failed: {ex.GetType().Name}", ex);
                ShowCoEditMessage(InfoBarSeverity.Error, "Couldn't join the session.");
            }
            finally
            {
                CoEditPinPasswordBox.Password = string.Empty;
                _coEditBusy = false;
                CoEditJoinButton.IsEnabled = _coEditMode == CoEditMode.Idle;
            }
        }

        private void ResetCoEditClient(LanCoEditClientService client)
        {
            DetachCoEditClient(client);
            _coEditClient = null;
            _ = client.DisposeAsync().AsTask();
        }

        private void AttachCoEditClient(LanCoEditClientService client)
        {
            client.DocumentReceived += CoEditClient_DocumentReceived;
            client.PeerJoined += CoEditClient_PeerJoined;
            client.PeerLeft += CoEditClient_PeerLeft;
            client.CursorReceived += CoEditClient_CursorReceived;
            client.SessionStateChanged += CoEditClient_SessionStateChanged;
            client.ErrorReceived += CoEditClient_ErrorReceived;
            client.Disconnected += CoEditClient_Disconnected;
        }

        private void DetachCoEditClient(LanCoEditClientService? client = null)
        {
            client ??= _coEditClient;
            if (client == null) return;
            client.DocumentReceived -= CoEditClient_DocumentReceived;
            client.PeerJoined -= CoEditClient_PeerJoined;
            client.PeerLeft -= CoEditClient_PeerLeft;
            client.CursorReceived -= CoEditClient_CursorReceived;
            client.SessionStateChanged -= CoEditClient_SessionStateChanged;
            client.ErrorReceived -= CoEditClient_ErrorReceived;
            client.Disconnected -= CoEditClient_Disconnected;
        }

        private void CoEditClient_DocumentReceived(object? sender, CoEditDocumentUpdate update) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(sender, _coEditClient)) return;
                if (_coEditMode != CoEditMode.Joined || GetCoEditTab() == null)
                {
                    // Arrived before the transient tab exists: applied right after it opens
                    if (_coEditPendingGuestUpdate == null || update.Revision > _coEditPendingGuestUpdate.Revision) _coEditPendingGuestUpdate = update;
                    return;
                }
                OnGuestDocument(update);
            });

        private void CoEditClient_PeerJoined(object? sender, CoEditPeer peer) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(sender, _coEditClient)) return;
                var existing = _coEditPeers.FirstOrDefault(p => p.PeerId == peer.PeerId);
                if (existing != null)
                {
                    existing.Role = peer.Role;
                }
                else
                {
                    _coEditPeers.Add(new CoEditPeerItem(peer, isSelf: false, viewerIsHost: false));
                    ShowToast($"{peer.Name} joined the co-edit session");
                }
                UpdateCoEditChrome();
            });

        private void CoEditClient_PeerLeft(object? sender, CoEditPeerEvent peerEvent) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(sender, _coEditClient)) return;
                var item = _coEditPeers.FirstOrDefault(p => p.PeerId == peerEvent.PeerId);
                if (item != null) _coEditPeers.Remove(item);
                _coEditPresenceDirty = true;
                UpdateCoEditChrome();
            });

        private void CoEditClient_CursorReceived(object? sender, CoEditCursor cursor) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(sender, _coEditClient) && cursor.PeerId != null) UpdateCoEditPeerCursor(cursor.PeerId, cursor.Line, cursor.Column);
            });

        private void CoEditClient_SessionStateChanged(object? sender, CoEditSessionState state) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(sender, _coEditClient)) return;
                var self = _coEditPeers.FirstOrDefault(p => p.IsSelf);
                if (self != null) self.Role = state.YourRole;
                ApplyCoEditEditorState();
                UpdateCoEditChrome();
                ShowToast(IsCoEditGuestReadOnly ? "Read-only: the host controls editing" : "You can edit the shared document");
            });

        private void CoEditClient_ErrorReceived(object? sender, CoEditError error) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(sender, _coEditClient)) return;
                // stale: the host resends the current text right away; nothing to tell the user
                if (error.Code == CoEditErrorCodes.Stale) return;
                if (error.Code is CoEditErrorCodes.Removed or CoEditErrorCodes.ShuttingDown) return; // Disconnected follows
                ShowToast(error.Message.Length > 0 ? error.Message : "Co-edit: " + error.Code);
            });

        private void CoEditClient_Disconnected(object? sender, CoEditDisconnect disconnect) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(sender, _coEditClient)) return;
                var client = _coEditClient;
                DetachCoEditClient(client);
                _coEditClient = null;
                EndCoEditSession(disconnect.Reason);
                if (_coEditLastJoinTarget != null)
                {
                    ShowCoEditMessage(InfoBarSeverity.Informational, disconnect.Reason, offerRejoin: true);
                }
            });

        /// <summary>A host broadcast: applied to the transient tab, with unsent local edits merged over it.</summary>
        private void OnGuestDocument(CoEditDocumentUpdate update)
        {
            var tab = GetCoEditTab();
            if (tab == null) return;
            var incoming = NormalizeCoEditText(update.Text);
            if (update.IsOwnEcho)
            {
                if (update.Revision > _coEditEditorRevision)
                {
                    _coEditEditorRevision = update.Revision;
                    _coEditLastSyncedText = incoming;
                }
                return;
            }
            if (update.Revision <= _coEditEditorRevision) return;

            var local = GetCoEditTabText(tab);
            var target = incoming;
            if (!string.Equals(local, _coEditLastSyncedText, StringComparison.Ordinal))
            {
                // Local edits not acknowledged yet: keep them (ours = host text, theirs = local, local wins overlaps)
                target = CoEditMergeService.ThreeWayMerge(_coEditLastSyncedText, incoming, local).Text;
            }

            TryApplyRemotePatch(tab, target);
            _coEditEditorRevision = update.Revision;
            _coEditLastSyncedText = incoming;
            _coEditLastSentText = null;
            if (!string.Equals(target, incoming, StringComparison.Ordinal)) _coEditDocDirty = true;
            if (update.Conflict && update.AuthorId != _coEditSelfPeerId) ShowToast("Overlapping edits: the latest version of those lines was kept");
        }

        private async void CoEditLeaveButton_Click(object sender, RoutedEventArgs e) => await LeaveCoEditAsync();

        private async Task LeaveCoEditAsync()
        {
            var client = _coEditClient;
            if (client == null) return;
            try
            {
                DetachCoEditClient(client);
                _coEditClient = null;
                EndCoEditSession("You left the co-edit session.");
                await client.LeaveAsync();
                _logger.LogInformation("Co-edit session left");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Co-edit leave failed: {ex.GetType().Name}");
            }
        }

        private bool IsCoEditGuestReadOnly =>
            _coEditMode == CoEditMode.Joined && _coEditClient != null
            && (_coEditClient.Role == CoEditRole.ReadOnlyViewer || (_coEditClient.SessionReadOnly && _coEditClient.Role != CoEditRole.Host));

        #endregion

        #region Shared state, editor sync and presence

        /// <summary>The shared (host) or transient (guest) tab of the live session.</summary>
        private TabState? GetCoEditTab() =>
            _coEditTabId is Guid id ? _tabService.Tabs.FirstOrDefault(t => t.Id == id) : null;

        private bool IsCoEditTabActive => _coEditTabId != null && _tabService.ActiveTab?.Id == _coEditTabId;

        private string GetCoEditTabText(TabState tab) =>
            NormalizeCoEditText(_tabService.ActiveTab?.Id == tab.Id ? GetEditorText() : tab.EditorContent);

        private static string NormalizeCoEditText(string? text) =>
            (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

        private static string CleanCoEditName(string? text)
        {
            var name = (text ?? string.Empty).Trim();
            if (name.Length > CoEditLimits.MaxNameLength) name = name[..CoEditLimits.MaxNameLength];
            return name.Length == 0 ? DefaultCoEditDisplayName() : name;
        }

        /// <summary>The tab strip title: the file name, or "K7M-Q2P · architecture.md" for a co-edit guest tab.</summary>
        private string GetTabDisplayName(TabState tab) =>
            string.IsNullOrEmpty(tab.FilePath) && _transientTabTitles.TryGetValue(tab.Id, out var title) ? title : tab.FileName;

        /// <summary>
        /// Applies <paramref name="newText"/> to <paramref name="tab"/> as one minimal replacement
        /// (<c>TextPatch.Compute(</c>old, new<c>)</c> → <c>SetSelection(</c> + <c>SelectedText</c>), keeping the local
        /// caret (mapped through the patch) and the scroll position. A background tab just gets its stored text.
        /// </summary>
        private bool TryApplyRemotePatch(TabState tab, string newText)
        {
            newText = NormalizeCoEditText(newText);
            if (_tabService.ActiveTab?.Id != tab.Id)
            {
                if (string.Equals(NormalizeCoEditText(tab.EditorContent), newText, StringComparison.Ordinal)) return false;
                _tabService.UpdateTabContent(tab.Id, newText);
                if (!tab.IsTransient && !tab.IsDirty)
                {
                    _tabService.MarkDirty(tab.Id, true);
                    UpdateTabDirtyIndicator(tab.Id);
                }
                return true;
            }

            var current = GetEditorText();
            var patch = TextPatch.Compute(current, newText);
            if (patch.IsEmpty) return false;

            var caret = GetCoEditCaretOffset(current);
            var scroll = CodeEditor.VerticalScroll;
            var wasReadOnly = CodeEditor.IsReadonly;
            _applyingRemotePatch = true;
            try
            {
                if (wasReadOnly) CodeEditor.IsReadonly = false;
                CodeEditor.SetSelection(patch.Start, patch.Length);
                CodeEditor.SelectedText = patch.Replacement;
                var mapped = System.Math.Clamp(TextPatch.MapCaret(caret, patch), 0, newText.Length);
                CodeEditor.SetSelection(mapped, 0);
                CodeEditor.VerticalScroll = scroll;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Remote co-edit patch failed: {ex.GetType().Name}");
                return false;
            }
            finally
            {
                if (wasReadOnly) CodeEditor.IsReadonly = true;
                _applyingRemotePatch = false;
            }
            _coEditPresenceDirty = true;
            return true;
        }

        /// <summary>The caret as a character offset into the <c>\n</c>-joined editor text.</summary>
        private int GetCoEditCaretOffset(string text)
        {
            try
            {
                var position = CodeEditor.CursorPosition;
                if (position == null) return 0;
                return MermaidElementLocator.GetLineStartOffset(text, position.LineNumber + 1) + System.Math.Max(0, position.CharacterPosition);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private void CoEdit_EditorTextChanged(TextControlBoxNS.TextControlBox sender)
        {
            if (_coEditMode == CoEditMode.Idle || _applyingRemotePatch || !IsCoEditTabActive) return;
            _coEditDocDirty = true;
            _coEditPresenceDirty = true;
        }

        private void CoEdit_EditorSelectionChanged(TextControlBoxNS.TextControlBox sender, TextControlBoxNS.SelectionChangedEventHandler args)
        {
            if (_coEditMode == CoEditMode.Idle || _applyingRemotePatch || !IsCoEditTabActive) return;
            _coEditCursorDirty = true;
        }

        private void StartCoEditTimer()
        {
            if (_coEditTimer == null)
            {
                _coEditTimer = DispatcherQueue.CreateTimer();
                _coEditTimer.Interval = CoEditTickInterval;
                _coEditTimer.IsRepeating = true;
                _coEditTimer.Tick += CoEditTimer_Tick;
            }
            _coEditDocDirty = false;
            _coEditCursorDirty = true;
            _coEditPresenceDirty = true;
            _coEditLastPeerCursorJson = null;
            _coEditTimer.Start();
        }

        /// <summary>Every 150 ms while live: send the local text (host throttle), the cursor (≤ 10/s) and refresh presence.</summary>
        private void CoEditTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            try
            {
                if (_coEditMode == CoEditMode.Idle)
                {
                    sender.Stop();
                    return;
                }

                var tab = GetCoEditTab();
                if (tab != null && _coEditDocDirty)
                {
                    _coEditDocDirty = false;
                    SendLocalCoEditText(tab);
                }

                if (_coEditCursorDirty && IsCoEditTabActive)
                {
                    _coEditCursorDirty = false;
                    var line = GetCaretLine();
                    var column = (CodeEditor.CursorPosition?.CharacterPosition ?? 0) + 1;
                    if (_coEditMode == CoEditMode.Hosting) _coEditServer?.HostCursor(line, column);
                    else _ = _coEditClient?.SendCursorAsync(line, column);
                    var self = _coEditPeers.FirstOrDefault(p => p.IsSelf);
                    self?.UpdateCursor(line, column);
                }

                // Presence follows re-renders (the page drops outlines on render) and peer moves
                if (++_coEditTickCount % 3 == 0 || _coEditPresenceDirty)
                {
                    if (!ReferenceEquals(_lastPreviewedCode, _coEditLastRenderedCode))
                    {
                        _coEditLastRenderedCode = _lastPreviewedCode;
                        _coEditLastPeerCursorJson = null;
                    }
                    if (_coEditPresenceDirty || _coEditLastPeerCursorJson == null)
                    {
                        _coEditPresenceDirty = false;
                        PushCoEditPresence();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit tick failed: {ex.Message}");
            }
        }

        private void SendLocalCoEditText(TabState tab)
        {
            var text = GetCoEditTabText(tab);
            if (string.Equals(text, _coEditLastSyncedText, StringComparison.Ordinal)) return;

            if (_coEditMode == CoEditMode.Hosting)
            {
                FlushHostEdit(tab, text);
            }
            else if (_coEditClient != null && !IsCoEditGuestReadOnly)
            {
                if (string.Equals(text, _coEditLastSentText, StringComparison.Ordinal)) return;
                _coEditLastSentText = text;
                _ = _coEditClient.SendDocumentAsync(text, _coEditEditorRevision);
            }
        }

        private void UpdateCoEditPeerCursor(string peerId, int line, int column)
        {
            var item = _coEditPeers.FirstOrDefault(p => p.PeerId == peerId);
            if (item == null || item.IsSelf) return;
            item.UpdateCursor(line, column);
            _coEditPresenceDirty = true;
        }

        private void RebuildCoEditPeers(IReadOnlyList<CoEditPeer> peers, string selfPeerId, bool viewerIsHost)
        {
            var cursors = _coEditPeers.ToDictionary(p => p.PeerId, p => (p.Line, p.Column));
            _coEditPeers.Clear();
            foreach (var peer in peers)
            {
                var item = new CoEditPeerItem(peer, peer.PeerId == selfPeerId, viewerIsHost);
                if (cursors.TryGetValue(peer.PeerId, out var cursor) && cursor.Line > 0) item.UpdateCursor(cursor.Line, cursor.Column);
                _coEditPeers.Add(item);
            }
            _coEditPresenceDirty = true;
        }

        /// <summary>Peer chip click: jump to that peer's line in the shared tab.</summary>
        private void CoEditPeerList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not CoEditPeerItem { Line: > 0 } item || !IsCoEditTabActive) return;
            RevealSourceLine(System.Math.Min(item.Line, System.Math.Max(1, CodeEditor.NumberOfLines)));
        }

        /// <summary>
        /// <c>window.setPeerCursors</c>: each remote peer whose line declares a diagram element (host maps the
        /// line through <c>MermaidElementLocator.EnumerateElements</c>); <c>[]</c> when the shared tab isn't shown.
        /// </summary>
        private void PushCoEditPresence()
        {
            var entries = new List<Dictionary<string, object>>();
            if (_coEditMode != CoEditMode.Idle && IsCoEditTabActive)
            {
                var text = GetEditorText();
                if (!string.Equals(text, _coEditElementsText, StringComparison.Ordinal))
                {
                    _coEditElementsText = text;
                    _coEditElements = MermaidElementLocator.EnumerateElements(text, IsActiveDocumentMarkdown());
                }
                foreach (var peer in _coEditPeers.Where(p => !p.IsSelf && p.Line > 0))
                {
                    var element = _coEditElements.FirstOrDefault(el => el.Line == peer.Line);
                    if (element == null) continue;
                    entries.Add(new Dictionary<string, object>
                    {
                        ["peerId"] = peer.PeerId,
                        ["name"] = peer.Name,
                        ["color"] = peer.ColorSlot,
                        ["diagramIndex"] = element.DiagramIndex,
                        ["elementId"] = element.Id
                    });
                }
            }

            var json = JsonSerializer.Serialize(entries);
            if (!string.Equals(json, _coEditLastPeerCursorJson, StringComparison.Ordinal))
            {
                _coEditLastPeerCursorJson = json;
                CallPageFunction("setPeerCursors", json);
            }
            UpdateCoEditGutter();
        }

        /// <summary>CoEditGutter: a thin tick per remote peer at its line, scaled to the document like a scroll bar marker.</summary>
        private void UpdateCoEditGutter()
        {
            try
            {
                CoEditGutter.Children.Clear();
                var live = _coEditMode != CoEditMode.Idle && IsCoEditTabActive;
                CoEditGutter.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
                if (!live) return;

                var height = CoEditGutter.ActualHeight;
                var lines = System.Math.Max(1, CodeEditor.NumberOfLines);
                if (height <= 0) return;
                foreach (var peer in _coEditPeers.Where(p => !p.IsSelf && p.Line > 0))
                {
                    var hex = CoEditPeerColors.Hex(peer.ColorSlot);
                    if (!StyleSwatchItem.TryParseHex(hex, out var color)) continue;
                    var tick = new Rectangle { Width = 6, Height = 3, Fill = new SolidColorBrush(color) };
                    Canvas.SetTop(tick, System.Math.Min(height - 3, (System.Math.Min(peer.Line, lines) - 1) / (double)lines * height));
                    CoEditGutter.Children.Add(tick);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit gutter not drawn: {ex.Message}");
            }
        }

        /// <summary>
        /// Editor read-only state for the active tab: on for the guest tab of a read-only viewer
        /// (or a read-only session), off everywhere else. Called on tab activation and role changes.
        /// </summary>
        private void ApplyCoEditEditorState()
        {
            try
            {
                var readOnly = IsCoEditTabActive && IsCoEditGuestReadOnly;
                if (CodeEditor.IsReadonly != readOnly) CodeEditor.IsReadonly = readOnly;
                _coEditCursorDirty = IsCoEditTabActive;
                _coEditLastPeerCursorJson = null;
                _coEditPresenceDirty = true;
                if (_coEditMode != CoEditMode.Idle && !IsCoEditTabActive) PushCoEditPresence();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Co-edit editor state not applied: {ex.Message}");
            }
        }

        /// <summary>
        /// Closing the live session's tab: the host confirms "Stop the session?", a guest confirms "Leave
        /// the session?". Returns false when the user keeps the tab.
        /// </summary>
        private async Task<bool> ConfirmCloseCoEditTabAsync(TabState tab)
        {
            if (_coEditMode == CoEditMode.Idle || _coEditTabId != tab.Id) return true;
            if (IsContentDialogOpen()) return false;

            var hosting = _coEditMode == CoEditMode.Hosting;
            var dialog = PrepareDialog(new ContentDialog
            {
                RequestedTheme = DialogTheme,
                Title = hosting ? "Stop the session?" : "Leave the session?",
                Content = new TextBlock
                {
                    Text = hosting
                        ? $"'{GetTabDisplayName(tab)}' is shared in co-edit room {V180Display.RoomCodeDisplay(_coEditRoom)}. Closing it stops the session for everyone."
                        : "The shared text stays with the host. Use Save As first if you want to keep a copy.",
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = hosting ? "Stop and close" : "Leave and close",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            });
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;

            if (hosting)
            {
                await StopCoEditHostAsync();
            }
            else
            {
                await LeaveCoEditAsync();
                // The copy was never the user's file: close without a save prompt
                _tabService.MarkDirty(tab.Id, false);
            }
            return true;
        }

        /// <summary>Back to idle: timers, presence and chrome cleared; a guest tab becomes a normal untitled tab.</summary>
        private void EndCoEditSession(string message)
        {
            var wasJoined = _coEditMode == CoEditMode.Joined;
            _coEditTimer?.Stop();
            _coEditServer = null;
            _coEditMode = CoEditMode.Idle;

            var tab = GetCoEditTab();
            if (wasJoined && tab != null && tab.IsTransient)
            {
                // Keep the last text: the tab becomes an ordinary untitled (unsaved) tab
                tab.IsTransient = false;
                _transientTabTitles.Remove(tab.Id);
                _tabService.MarkDirty(tab.Id, true);
                UpdateTabStripItem(tab);
                UpdateTabDirtyIndicator(tab.Id);
            }

            _coEditTabId = null;
            _coEditRoom = string.Empty;
            _coEditSelfPeerId = string.Empty;
            _coEditUrl = string.Empty;
            _coEditPendingGuestUpdate = null;
            _coEditLastSentText = null;
            _coEditPeers.Clear();
            _coEditLastPeerCursorJson = null;
            CallPageFunction("setPeerCursors", "[]");
            ApplyCoEditEditorState();
            UpdateCoEditGutter();
            UpdateCoEditChrome();
            if (!string.IsNullOrEmpty(message)) ShowToast(message);
        }

        private void ShowCoEditMessage(InfoBarSeverity severity, string message, bool offerRejoin = false)
        {
            CoEditInfoBar.Severity = severity;
            CoEditInfoBar.Message = message;
            CoEditRejoinButton.Visibility = offerRejoin ? Visibility.Visible : Visibility.Collapsed;
            CoEditInfoBar.IsOpen = true;
        }

        /// <summary>Flyout panels, toolbar badge and status bar text for the current state.</summary>
        private void UpdateCoEditChrome()
        {
            var live = _coEditMode != CoEditMode.Idle;
            var hosting = _coEditMode == CoEditMode.Hosting;
            var guests = _coEditPeers.Count(p => !p.IsSelf && p.PeerId != CoEditSession.HostPeerId);
            var others = _coEditPeers.Count(p => !p.IsSelf);

            CoEditIdlePanel.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
            CoEditLivePanel.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            CoEditHostingPanel.Visibility = hosting ? Visibility.Visible : Visibility.Collapsed;
            CoEditStopButton.Visibility = hosting ? Visibility.Visible : Visibility.Collapsed;
            CoEditLeaveButton.Visibility = live && !hosting ? Visibility.Visible : Visibility.Collapsed;

            var code = V180Display.RoomCodeDisplay(_coEditRoom);
            CoEditRoomCodeText.Text = live ? code : string.Empty;
            AutomationProperties.SetName(CoEditRoomCodeText, live ? "Room code " + code : "Room code");
            CoEditUrlText.Text = hosting ? _coEditUrl : string.Empty;

            if (hosting)
            {
                var tab = GetCoEditTab();
                CoEditLiveTitleText.Text = "Hosting " + (tab != null ? GetTabDisplayName(tab) : "the shared document");
                _coEditReadOnlyToggleUpdating = true;
                CoEditReadOnlyToggle.IsOn = _coEditServer?.Session.ReadOnly == true;
                _coEditReadOnlyToggleUpdating = false;
            }
            else if (live)
            {
                var host = _coEditPeers.FirstOrDefault(p => p.PeerId == CoEditSession.HostPeerId);
                var role = _coEditClient != null ? V180Display.RoleLabel(_coEditClient.Role) : string.Empty;
                CoEditLiveTitleText.Text = (host != null ? host.Name + "'s session" : "Joined session") + (role.Length > 0 ? " · you're " + role.ToLowerInvariant() : string.Empty);
            }

            CoEditPeerBadge.Value = others;
            CoEditPeerBadge.Visibility = live && others > 0 ? Visibility.Visible : Visibility.Collapsed;

            if (hosting)
            {
                CoEditStatusText.Text = $"Hosting {code} · {guests} {(guests == 1 ? "peer" : "peers")}";
            }
            else if (live)
            {
                CoEditStatusText.Text = IsCoEditGuestReadOnly ? $"Joined {code} as viewer" : $"Joined {code} as editor";
            }
            CoEditStatusText.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

        #endregion
    }
}
