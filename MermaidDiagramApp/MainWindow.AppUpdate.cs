// MainWindow.AppUpdate.cs
// Partial class for MainWindow containing the in-app update check against the GitHub releases of
// the app: a quiet check shortly after startup (at most once per 24 hours, skipped versions stay
// quiet) and Help > Check for App Updates… (always checks, always reports). Results appear in a
// non-blocking InfoBar with Download (installer or release page), Release notes and
// "Skip this version". Network, parsing, throttling and the skip list live in AppUpdateService.
// v1.9 (C8): the Microsoft Store edition (packaged) never checks GitHub; Help shows
// "Updates from the Microsoft Store…" instead, gated by DistributionPolicy.

using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region App updates (GitHub releases)

        /// <summary>The startup check waits until the window has settled (and after the Mermaid.js check).</summary>
        private static readonly TimeSpan AppUpdateStartupDelay = TimeSpan.FromSeconds(10);

        private AppUpdateService? _appUpdateService;
        private AppReleaseInfo? _availableAppRelease;
        private bool _isCheckingForAppUpdates;

        /// <summary>Opens the Microsoft Store's Downloads and updates page (C8, Store edition only).</summary>
        internal const string StoreUpdatesUri = "ms-windows-store://downloadsandupdates";

        /// <summary>Shown when an update check is requested in the Store edition.</summary>
        internal const string StoreUpdatesMessage = "The Microsoft Store keeps this edition up to date. Open the Store's Downloads and updates page to check now.";

        private AppUpdateService AppUpdates => _appUpdateService ??= new AppUpdateService(_logger);

        /// <summary>
        /// Help menu swap (C8): packaged → "Updates from the Microsoft Store…" visible and
        /// "Check for App Updates…" collapsed; standalone → unchanged v1.8 menu.
        /// </summary>
        private void ApplyDistributionPolicyToUpdateMenus()
        {
            var policy = DistributionPolicy.Current;
            CheckAppUpdatesMenuItem.Visibility = policy.AllowsInAppAppUpdates ? Visibility.Visible : Visibility.Collapsed;
            StoreUpdatesMenuItem.Visibility = policy.AllowsInAppAppUpdates ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Throttled automatic check; only an available (not skipped) update is shown.</summary>
        private async Task CheckForAppUpdatesOnStartupAsync()
        {
            try
            {
                // Runs synchronously on the UI thread up to the first await (called from the window setup).
                ApplyDistributionPolicyToUpdateMenus();

                await Task.Delay(AppUpdateStartupDelay);
                if (!DistributionPolicy.Current.AllowsInAppAppUpdates) return;
                if (_isClosed || _isCheckingForAppUpdates) return;

                _isCheckingForAppUpdates = true;
                var result = await AppUpdates.CheckForUpdatesAsync(isManual: false);
                if (_isClosed) return;

                if (result.Status == AppUpdateStatus.UpdateAvailable)
                {
                    ShowAppUpdateResult(result);
                }
                else if (result.Status != AppUpdateStatus.NotDue)
                {
                    _logger.LogDebug($"Automatic app update check: {result.Status}");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Automatic app update check failed: {ex.Message}");
            }
            finally
            {
                _isCheckingForAppUpdates = false;
            }
        }

        /// <summary>Help > Check for App Updates…: always fetches and reports the outcome.</summary>
        private async void CheckAppUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (!DistributionPolicy.Current.AllowsInAppAppUpdates)
            {
                // Defensive: the item is collapsed in the Store edition.
                ShowToast(StoreUpdatesMessage);
                return;
            }

            if (_isCheckingForAppUpdates) return;

            _isCheckingForAppUpdates = true;
            CheckAppUpdatesMenuItem.IsEnabled = false;
            ShowToast("Checking for updates…");
            try
            {
                var result = await AppUpdates.CheckForUpdatesAsync(isManual: true);
                if (_isClosed) return;
                ShowAppUpdateResult(result);
            }
            catch (Exception ex)
            {
                _logger.LogError($"App update check failed: {ex.Message}", ex);
            }
            finally
            {
                _isCheckingForAppUpdates = false;
                CheckAppUpdatesMenuItem.IsEnabled = true;
            }
        }

        /// <summary>Help > Updates from the Microsoft Store… (Store edition only, C8).</summary>
        private async void StoreUpdates_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var launched = await Windows.System.Launcher.LaunchUriAsync(new Uri(StoreUpdatesUri));
                if (!launched)
                {
                    _logger.LogWarning("The Microsoft Store could not be opened");
                    ShowToast(StoreUpdatesMessage);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to open the Microsoft Store: {ex.Message}", ex);
            }
        }

        private void ShowAppUpdateResult(AppUpdateCheckResult result)
        {
            // The Store edition never shows the GitHub update InfoBar (C8).
            if (!DistributionPolicy.Current.AllowsInAppAppUpdates) return;

            var hasUpdate = result.Status is AppUpdateStatus.UpdateAvailable or AppUpdateStatus.SkippedByUser
                            && result.Release != null;
            _availableAppRelease = hasUpdate ? result.Release : null;

            switch (result.Status)
            {
                case AppUpdateStatus.UpdateAvailable:
                case AppUpdateStatus.SkippedByUser:
                    AppUpdateInfoBar.Title = "Update available";
                    AppUpdateInfoBar.Severity = InfoBarSeverity.Informational;
                    break;
                case AppUpdateStatus.UpToDate:
                    AppUpdateInfoBar.Title = "No updates";
                    AppUpdateInfoBar.Severity = InfoBarSeverity.Success;
                    break;
                case AppUpdateStatus.Failed:
                    AppUpdateInfoBar.Title = "Couldn't check for updates";
                    AppUpdateInfoBar.Severity = InfoBarSeverity.Warning;
                    break;
                default:
                    return;
            }

            AppUpdateInfoBar.Message = result.Message;
            AppUpdateDownloadButton.Content = string.IsNullOrEmpty(_availableAppRelease?.InstallerUrl) ? "View release" : "Download";
            AppUpdateDownloadButton.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
            AppUpdateActionsPanel.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
            AppUpdateInfoBar.IsOpen = true;
        }

        private async void AppUpdateDownload_Click(object sender, RoutedEventArgs e)
        {
            var release = _availableAppRelease;
            if (release == null) return;

            await LaunchUrlAsync(release.DownloadUrl);
            AppUpdateInfoBar.IsOpen = false;
        }

        private async void AppUpdateReleaseNotes_Click(object sender, RoutedEventArgs e)
        {
            await LaunchUrlAsync(_availableAppRelease?.HtmlUrl ?? AppUpdateService.ReleasesPageUrl);
        }

        private void AppUpdateSkip_Click(object sender, RoutedEventArgs e)
        {
            var release = _availableAppRelease;
            AppUpdateInfoBar.IsOpen = false;
            if (release == null) return;

            AppUpdates.SkipVersion(release.Version.ToString());
            ShowToast($"Version {release.Version} won't be announced again");
        }

        private async Task LaunchUrlAsync(string url)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                {
                    _logger.LogWarning($"Refusing to open a non-HTTPS update link: {url}");
                    return;
                }

                var launched = await Windows.System.Launcher.LaunchUriAsync(uri);
                if (!launched)
                {
                    _logger.LogWarning($"The browser could not be started for {url}");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to open {url}: {ex.Message}", ex);
            }
        }

        #endregion
    }
}
