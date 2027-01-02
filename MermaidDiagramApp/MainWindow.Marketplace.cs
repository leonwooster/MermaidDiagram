using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

// MainWindow.Marketplace.cs (v2.0 Pass 2, spec §7.2–§7.3, C17): the Marketplace tab of the Plugin Manager.
// - No network at startup: the registry is fetched only when the Marketplace tab opens (once per dialog session,
//   24 h cache) or on Refresh. Offline / fetch errors fall back to the cache, then Assets/marketplace-catalog.json.
// - Install (Standalone only, DistributionPolicy.AllowsMarketplaceInstall): MarketplacePackageDownloader (https +
//   host allowlist + SHA-256) → PluginInstallService.PrepareFromZipAsync → MarketplaceInstallVerifier.TryVerify →
//   the existing install review panel (Installed tab) → CommitAsync from the review buttons. The temp zip is deleted
//   as soon as it has been staged.
// - Store edition: Install becomes "Get plugin…", which opens the plugin's https homepage through the guarded
//   LaunchUrlAsync used by PluginHomepage_Click; the user then installs with Install ▸ From .zip file…

namespace MermaidDiagramApp
{
    /// <summary>Plugin Manager tabs (spec §7.3): Ctrl+Shift+X opens Installed; <c>Plugins.Marketplace</c> opens Marketplace.</summary>
    internal enum PluginManagerTab { Installed, Marketplace }

    public sealed partial class MainWindow
    {
        private PluginManagerTab _pluginManagerRequestedTab = PluginManagerTab.Installed;
        private MarketplaceCatalogService? _marketplaceCatalogService;
        private MarketplaceCatalog _marketplaceCatalog = MarketplaceCatalog.Empty;
        private MarketplaceFetchResult? _marketplaceFetch;
        private IReadOnlyList<MarketplaceListing> _marketplaceListings = Array.Empty<MarketplaceListing>();
        private readonly ObservableCollection<MarketplaceListItem> _marketplaceItems = new();
        private readonly ObservableCollection<PluginPermissionItem> _marketplacePermissionItems = new();
        private MarketplaceListing? _selectedMarketplaceListing;
        private CancellationTokenSource? _marketplaceCts;
        private CancellationTokenSource? _marketplaceInstallCts;
        private bool _marketplaceLoaded;
        private bool _marketplaceBusy;
        private bool _suppressPluginManagerTabChange;

        private MarketplaceCatalogService MarketplaceListingsService =>
            _marketplaceCatalogService ??= ResolveAppService<MarketplaceCatalogService>() ?? new MarketplaceCatalogService();

        #region Tabs

        /// <summary>Selects <paramref name="tab"/> in the open dialog (called by ShowPluginManagerCoreAsync before ShowAsync).</summary>
        private void ApplyPluginManagerTab(PluginManagerTab tab)
        {
            try
            {
                _suppressPluginManagerTabChange = true;
                PluginManagerInstalledTab.IsSelected = tab == PluginManagerTab.Installed;
                PluginManagerMarketplaceTab.IsSelected = tab == PluginManagerTab.Marketplace;
            }
            finally
            {
                _suppressPluginManagerTabChange = false;
            }
            ShowPluginManagerPane(tab);
        }

        private void PluginManagerTabSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_suppressPluginManagerTabChange) return;
            var tab = ReferenceEquals(sender.SelectedItem, PluginManagerMarketplaceTab) ? PluginManagerTab.Marketplace : PluginManagerTab.Installed;
            ShowPluginManagerPane(tab);
        }

        private void ShowPluginManagerPane(PluginManagerTab tab)
        {
            var marketplace = tab == PluginManagerTab.Marketplace;
            PluginInstalledPane.Visibility = marketplace ? Visibility.Collapsed : Visibility.Visible;
            PluginMarketplacePane.Visibility = marketplace ? Visibility.Visible : Visibility.Collapsed;
            _pluginSettings.SaveMarketplaceLastTab(marketplace ? "marketplace" : "installed");
            if (!marketplace) return;

            MarketplaceListView.ItemsSource = _marketplaceItems;
            MarketplacePermissionsList.ItemsSource = _marketplacePermissionItems;
            MarketplaceStoreNoticeInfoBar.IsOpen = !DistributionPolicy.Current.AllowsMarketplaceInstall;
            if (_marketplaceLoaded) RebuildMarketplaceListings();
            else _ = LoadMarketplaceAsync(forceRefresh: false);
        }

        #endregion

        #region Catalog

        private void MarketplaceRefresh_Click(object sender, RoutedEventArgs e) => _ = LoadMarketplaceAsync(forceRefresh: true);

        /// <summary>Fetches the registry (TTL-aware unless <paramref name="forceRefresh"/>) and rebuilds the listings. Never throws.</summary>
        private async Task LoadMarketplaceAsync(bool forceRefresh)
        {
            _marketplaceCts?.Cancel();
            var cts = _marketplaceCts = new CancellationTokenSource();
            MarketplaceRefreshButton.IsEnabled = false;
            MarketplaceSourceText.Text = "Loading the catalog…";
            try
            {
                var appVersion = PluginAppVersion.ToString();
                var (fetch, offline) = await Task.Run(async () =>
                {
                    using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                    using var client = new MarketplaceRegistryClient(handler, appVersion);
                    var result = await client.FetchWithCacheFileAsync(MarketplaceRegistryClient.DefaultCachePath, forceRefresh, cts.Token).ConfigureAwait(false);
                    return (result, client.LoadOfflineCatalog());
                });
                if (cts.IsCancellationRequested || !_isPluginManagerOpen) return;

                _marketplaceFetch = fetch;
                _marketplaceCatalog = MarketplaceCatalogService.MergeBundled(fetch.Catalog, offline.Catalog);
                _marketplaceLoaded = true;
                RebuildMarketplaceListings();
                if (fetch.Error != null && !fetch.WasCanceled)
                {
                    MarketplaceStatusText.Text = fetch.Error;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Marketplace catalog failed: {ex.Message}");
                MarketplaceStatusText.Text = "The marketplace catalog couldn't be loaded.";
            }
            finally
            {
                if (ReferenceEquals(_marketplaceCts, cts))
                {
                    _marketplaceCts = null;
                    MarketplaceRefreshButton.IsEnabled = true;
                }
                cts.Dispose();
            }
        }

        /// <summary>Recomputes install states against the currently installed plugins, then the filtered list and the badge.</summary>
        private void RebuildMarketplaceListings()
        {
            _marketplaceListings = MarketplaceListingsService.BuildListings(_marketplaceCatalog, _pluginDescriptors, PluginAppVersion, DistributionPolicy.Current);
            var updates = MarketplaceCatalogService.CountUpdates(_marketplaceListings);
            MarketplaceUpdatesBadge.Value = updates;
            MarketplaceUpdatesBadge.Visibility = V200Display.UpdatesBadgeVisibility(updates);
            var fetch = _marketplaceFetch;
            MarketplaceSourceText.Text = fetch == null
                ? V200Display.SourceText(MarketplaceCatalogSource.Offline, null, DateTimeOffset.UtcNow)
                : V200Display.SourceText(fetch.Source, fetch.FetchedUtc, DateTimeOffset.UtcNow);
            RefreshMarketplaceList(_selectedMarketplaceListing?.Entry.Id);
        }

        private void MarketplaceSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) RefreshMarketplaceList(_selectedMarketplaceListing?.Entry.Id);
        }

        private void MarketplaceCategory_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (!_marketplaceLoaded) return;
            RefreshMarketplaceList(_selectedMarketplaceListing?.Entry.Id);
        }

        private string SelectedMarketplaceCategory() =>
            (MarketplaceCategoryComboBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";

        private void RefreshMarketplaceList(string? selectId)
        {
            var query = MarketplaceSearchBox.Text;
            var category = SelectedMarketplaceCategory();
            var visible = _marketplaceListings
                .Where(l => V200Display.MatchesCategory(l, category) && V200Display.MatchesSearch(l, query))
                .ToList();
            _marketplaceItems.Clear();
            foreach (var listing in visible) _marketplaceItems.Add(new MarketplaceListItem(listing));

            MarketplaceEmptyStateText.Text = _marketplaceListings.Count == 0 ? "The catalog is empty." : "No plugins match.";
            MarketplaceEmptyStateText.Visibility = _marketplaceItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var select = _marketplaceItems.FirstOrDefault(i => string.Equals(i.Id, selectId, StringComparison.Ordinal));
            MarketplaceListView.SelectedItem = select;
            if (select == null) ShowMarketplaceDetails(null);
        }

        private void MarketplaceListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (MarketplaceListView.SelectedItem is MarketplaceListItem item) ShowMarketplaceDetails(item.Listing);
        }

        private void ShowMarketplaceDetails(MarketplaceListing? listing)
        {
            _selectedMarketplaceListing = listing;
            _marketplacePermissionItems.Clear();
            if (listing == null)
            {
                MarketplaceDetailsTitleText.Text = "Select a plugin to see its details.";
                MarketplaceDetailsPublisherText.Text = string.Empty;
                MarketplaceDetailsDescriptionText.Text = string.Empty;
                MarketplaceVerifiedBadge.Visibility = Visibility.Collapsed;
                MarketplaceInstallButton.IsEnabled = false;
                MarketplaceInstallButton.Content = "Install";
                MarketplaceUpdateButton.Visibility = Visibility.Collapsed;
                MarketplaceHomepageButton.IsEnabled = false;
                return;
            }

            var entry = listing.Entry;
            MarketplaceDetailsTitleText.Text = $"{entry.Name} {V200Display.VersionText(listing)}";
            MarketplaceDetailsPublisherText.Text = $"{V200Display.PublisherText(entry)} · {V200Display.MarketplaceStateLabel(listing.State)}";
            MarketplaceVerifiedBadge.Visibility = V190Display.VisibleIf(entry.Verified);
            MarketplaceDetailsDescriptionText.Text = entry.Description;
            foreach (var permission in entry.Permissions) _marketplacePermissionItems.Add(new PluginPermissionItem(permission));

            var canUpdate = V200Display.CanUpdate(listing);
            MarketplaceInstallButton.Content = V200Display.MarketplaceActionText(canUpdate ? MarketplaceInstallState.Installed : listing.State);
            MarketplaceInstallButton.IsEnabled = !_marketplaceBusy && V200Display.CanInstall(listing);
            MarketplaceUpdateButton.Content = listing.State == MarketplaceInstallState.StoreManualInstall ? "Get update…" : "Update";
            MarketplaceUpdateButton.Visibility = V190Display.VisibleIf(canUpdate);
            MarketplaceUpdateButton.IsEnabled = !_marketplaceBusy;
            MarketplaceHomepageButton.IsEnabled = PluginManifestParser.IsValidHomepage(entry.Homepage);
            if (!_marketplaceBusy) MarketplaceStatusText.Text = listing.Reason ?? string.Empty;
        }

        #endregion

        #region Install / update / homepage

        private void MarketplaceInstall_Click(object sender, RoutedEventArgs e) => _ = InstallOrGetMarketplaceListingAsync(_selectedMarketplaceListing);

        private void MarketplaceUpdate_Click(object sender, RoutedEventArgs e) => _ = InstallOrGetMarketplaceListingAsync(_selectedMarketplaceListing);

        private async void MarketplaceHomepage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await OpenMarketplaceHomepageAsync(_selectedMarketplaceListing?.Entry);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Marketplace homepage link failed: {ex.Message}");
            }
        }

        /// <summary>The guarded launcher behind PluginHomepage_Click (https homepages only); no launcher of its own.</summary>
        private async Task OpenMarketplaceHomepageAsync(MarketplaceEntry? entry)
        {
            var homepage = entry?.Homepage;
            if (PluginManifestParser.IsValidHomepage(homepage)) await LaunchUrlAsync(homepage!);
        }

        /// <summary>
        /// Standalone: download + verify + review. Store edition (C17, <see cref="DistributionPolicy.AllowsMarketplaceInstall"/>
        /// false): "Get plugin…" opens the homepage and nothing is downloaded.
        /// </summary>
        private async Task InstallOrGetMarketplaceListingAsync(MarketplaceListing? listing)
        {
            if (listing == null || _marketplaceBusy) return;
            try
            {
                if (!DistributionPolicy.Current.AllowsMarketplaceInstall || listing.State == MarketplaceInstallState.StoreManualInstall)
                {
                    await OpenMarketplaceHomepageAsync(listing.Entry);
                    MarketplaceStatusText.Text = "Download the plugin's .zip, then use Install ▸ From .zip file… on the Installed tab.";
                    return;
                }
                if (listing.State is not (MarketplaceInstallState.Available or MarketplaceInstallState.UpdateAvailable)) return;
                await InstallFromMarketplaceAsync(listing.Entry);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Marketplace install failed: {ex.Message}", ex);
                MarketplaceStatusText.Text = "The plugin couldn't be installed.";
            }
        }

        private async Task InstallFromMarketplaceAsync(MarketplaceEntry entry)
        {
            var installer = _pluginInstaller;
            if (installer == null || _pluginInstallBusy) return;
            _marketplaceBusy = true;
            MarketplaceInstallButton.IsEnabled = false;
            MarketplaceUpdateButton.IsEnabled = false;
            MarketplaceInstallProgressBar.Value = 0;
            MarketplaceInstallProgressBar.Visibility = Visibility.Visible;
            MarketplaceStatusText.Text = $"Downloading {entry.Name} {entry.Latest.Version}…";
            var cts = _marketplaceInstallCts = new CancellationTokenSource();
            string? zipPath = null;
            try
            {
                var progress = new Progress<double>(p => MarketplaceInstallProgressBar.Value = System.Math.Clamp(p, 0d, 1d));
                var download = await Task.Run(async () =>
                {
                    using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                    using var downloader = new MarketplacePackageDownloader(handler, AppStoragePaths.Current.TempFolder, PluginAppVersion.ToString());
                    return await downloader.DownloadAsync(entry, progress, cts.Token).ConfigureAwait(false);
                });
                zipPath = download.FilePath;
                if (!download.Success || zipPath == null)
                {
                    MarketplaceStatusText.Text = download.WasCanceled ? "Download canceled." : download.Error ?? "The download failed.";
                    return;
                }
                if (!_isPluginManagerOpen) return;

                MarketplaceStatusText.Text = $"Checking {entry.Name}…";
                _pluginInstallBusy = true;
                var preparation = await installer.PrepareFromZipAsync(zipPath);
                _pluginInstallBusy = false;
                if (!_isPluginManagerOpen)
                {
                    installer.Discard(preparation);
                    return;
                }
                if (!preparation.Success || preparation.Candidate?.Manifest == null)
                {
                    installer.Discard(preparation);
                    var first = preparation.Diagnostics.FirstOrDefault(d => d.IsError);
                    MarketplaceStatusText.Text = preparation.Error ?? first?.Message ?? "The download isn't a valid plugin.";
                    return;
                }
                if (!MarketplaceInstallVerifier.TryVerify(entry, preparation, out var verifyError))
                {
                    installer.Discard(preparation);
                    MarketplaceStatusText.Text = verifyError ?? "The download doesn't match its catalog entry.";
                    return;
                }

                MarketplaceStatusText.Text = $"Review {entry.Name} on the Installed tab before installing.";
                ApplyPluginManagerTab(PluginManagerTab.Installed);
                ShowMarketplaceInstallReview(preparation, entry);
            }
            finally
            {
                _pluginInstallBusy = false;
                _marketplaceBusy = false;
                if (ReferenceEquals(_marketplaceInstallCts, cts)) _marketplaceInstallCts = null;
                cts.Dispose();
                MarketplaceInstallProgressBar.Visibility = Visibility.Collapsed;
                DeleteMarketplaceTempZip(zipPath);
                ShowMarketplaceDetails(_selectedMarketplaceListing);
            }
        }

        /// <summary>The existing install review panel (permissions, upgrade/downgrade text); its buttons commit or cancel.</summary>
        private void ShowMarketplaceInstallReview(PluginInstallPreparation preparation, MarketplaceEntry entry)
        {
            var manifest = preparation.Candidate!.Manifest!;
            HidePluginReview(discard: true);
            _pendingPluginInstall = preparation;
            _pluginReviewMode = PluginReviewMode.Install;
            PluginReviewTitleText.Text = $"Install {manifest.Name} {manifest.Version} by {manifest.Publisher}?";
            PluginReviewSourceText.Text = $"From the marketplace{(entry.Verified ? " (verified publisher)" : string.Empty)}";
            FillPluginReview(manifest, preparation.Diagnostics, preparation.IsUpgrade ? preparation.AddedPermissions : Array.Empty<string>());
            if (preparation.IsUpgrade && preparation.Existing?.Manifest is { } existing)
            {
                var newPermissions = preparation.AddedPermissions.Count > 0 ? $" (new permissions: {string.Join(", ", preparation.AddedPermissions)})" : string.Empty;
                PluginReviewUpgradeText.Text = preparation.IsDowngrade
                    ? $"Replaces version {existing.Version}. Older than the installed version{newPermissions}."
                    : $"Replaces version {existing.Version}{newPermissions}.";
                PluginReviewUpgradeText.Visibility = Visibility.Visible;
            }
            else
            {
                PluginReviewUpgradeText.Visibility = Visibility.Collapsed;
            }
            PluginReviewInstallEnableButton.Content = "Install and enable";
            AutomationPropertiesHelper.SetName(PluginReviewInstallEnableButton, "Install and enable the plugin");
            PluginReviewInstallEnableButton.IsEnabled = true;
            PluginReviewInstallDisabledButton.Visibility = Visibility.Visible;
            ShowPluginReviewPanel();
            SetPluginManagerStatus($"Review {manifest.Name} before installing");
        }

        /// <summary>The downloaded zip lives under TempFolder\marketplace; PrepareFromZipAsync has staged its content.</summary>
        private void DeleteMarketplaceTempZip(string? zipPath)
        {
            if (string.IsNullOrEmpty(zipPath)) return;
            try
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Marketplace temp zip not deleted: {ex.Message}");
            }
        }

        /// <summary>Dialog closing: stop any catalog fetch or download; the next open re-fetches (TTL cache).</summary>
        private void CancelMarketplaceWork()
        {
            try
            {
                _marketplaceCts?.Cancel();
                _marketplaceInstallCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            _marketplaceLoaded = false;
        }

        #endregion
    }
}
