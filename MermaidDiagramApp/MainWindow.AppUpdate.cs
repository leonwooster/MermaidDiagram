// MainWindow.AppUpdate.cs
// Partial class for MainWindow containing the in-app update check against the GitHub releases of
// the app: a quiet check shortly after startup (at most once per 24 hours, skipped versions stay
// quiet) and Help > Check for App Updates… (always checks, always reports). Results appear in a
// non-blocking InfoBar with Download (installer or release page), Release notes and
// "Skip this version". Network, parsing, throttling and the skip list live in AppUpdateService.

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

        private AppUpdateService AppUpdates => _appUpdateService ??= new AppUpdateService(_logger);

        /// <summary>Throttled automatic check; only an available (not skipped) update is shown.</summary>
        private async Task CheckForAppUpdatesOnStartupAsync()
        {
            try
            {
                await Task.Delay(AppUpdateStartupDelay);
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

        private void ShowAppUpdateResult(AppUpdateCheckResult result)
        {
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
