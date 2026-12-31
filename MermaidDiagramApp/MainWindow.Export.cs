// MainWindow.Export.cs
// Partial class for MainWindow containing SVG/PNG export handlers
// and Mermaid.js update checking/installation logic.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Windows.AppLifecycle;
using Windows.Storage;
using Windows.Storage.Pickers;
using Svg.Skia;
using SkiaSharp;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Export Handlers

        private async void ExportSvg_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (PreviewBrowser?.CoreWebView2 == null) return;

                // Off-screen diagrams render lazily; make sure every diagram exists before export
                await EnsureAllDiagramsRenderedAsync();

                var svg = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync("getSvg()");
                var unescapedSvg = System.Text.Json.JsonSerializer.Deserialize<string>(svg);

                if (string.IsNullOrEmpty(unescapedSvg)) return;

                var modifiedSvg = AddBackgroundToSvg(unescapedSvg);

                var savePicker = new FileSavePicker();
                WinRT_InterOp.InitializeWithWindow(savePicker, this);

                savePicker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                savePicker.FileTypeChoices.Add("SVG Image", new List<string>() { ".svg" });
                savePicker.SuggestedFileName = "Diagram";

                var file = await savePicker.PickSaveFileAsync();
                if (file != null)
                {
                    await FileIO.WriteTextAsync(file, modifiedSvg);
                    _logger.LogInformation($"SVG exported to {file.Path} ({modifiedSvg.Length} characters)");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"SVG export failed: {ex.Message}", ex);
            }
        }

        private async void ExportPng_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ExportPngAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"PNG export failed: {ex.Message}", ex);
            }
        }

        private async Task ExportPngAsync()
        {
            if (PreviewBrowser?.CoreWebView2 == null) return;

            PngExportDialog.XamlRoot = this.Content.XamlRoot;
            var result = await PngExportDialog.ShowAsync();

            if (result != ContentDialogResult.Primary) return;

            var scale = (float)ScaleNumberBox.Value;

            var savePicker = new FileSavePicker();
            WinRT_InterOp.InitializeWithWindow(savePicker, this);

            savePicker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            savePicker.FileTypeChoices.Add("PNG Image", new List<string>() { ".png" });
            savePicker.SuggestedFileName = "Diagram";

            var file = await savePicker.PickSaveFileAsync();
            if (file != null)
            {
                try
                {
                    // Off-screen diagrams render lazily; make sure every diagram exists before capture
                    await EnsureAllDiagramsRenderedAsync();

                    using var stream = new MemoryStream();
                    await PreviewBrowser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream.AsRandomAccessStream());
                    stream.Position = 0;

                    if (Math.Abs(scale - 1.0f) > 0.01f)
                    {
                        using var originalBitmap = SKBitmap.Decode(stream);
                        var newWidth = (int)(originalBitmap.Width * scale);
                        var newHeight = (int)(originalBitmap.Height * scale);

                        using var scaledBitmap = originalBitmap.Resize(new SKImageInfo(newWidth, newHeight), SKFilterQuality.High);
                        using var fileStream = await file.OpenStreamForWriteAsync();
                        using var data = scaledBitmap.Encode(SKEncodedImageFormat.Png, 100);
                        data.SaveTo(fileStream);
                    }
                    else
                    {
                        using var fileStream = await file.OpenStreamForWriteAsync();
                        await stream.CopyToAsync(fileStream);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Failed to capture WebView2 screenshot: {ex.Message}", ex);
                    await ExportPngFallback(file, scale);
                }
            }
        }

        private async Task ExportPngFallback(StorageFile file, float scale)
        {
            try
            {
                var svgJson = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync("getSvg()");
                var svgString = System.Text.Json.JsonSerializer.Deserialize<string>(svgJson);

                if (string.IsNullOrEmpty(svgString)) return;

                using var svg = new SKSvg();
                using var svgStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svgString));
                if (svg.Load(svgStream) is { } picture)
                {
                    var dimensions = new SKSizeI((int)(picture.CullRect.Width * scale), (int)(picture.CullRect.Height * scale));
                    using var bitmap = new SKBitmap(new SKImageInfo(dimensions.Width, dimensions.Height));
                    using var canvas = new SKCanvas(bitmap);
                    canvas.Clear(SKColor.Parse("#222222"));
                    var matrix = SKMatrix.CreateScale(scale, scale);
                    canvas.DrawPicture(picture, ref matrix);
                    canvas.Flush();

                    using var fileStream = await file.OpenStreamForWriteAsync();
                    using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                    data.SaveTo(fileStream);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Fallback PNG export also failed: {ex.Message}", ex);
            }
        }

        private string AddBackgroundToSvg(string svgContent)
        {
            return _exportService.AddBackgroundToSvg(svgContent);
        }

        private async Task ExportDiagramAsPngAsync(string svgContent)
        {
            try
            {
                var savePicker = new FileSavePicker();
                WinRT_InterOp.InitializeWithWindow(savePicker, this);

                savePicker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                savePicker.FileTypeChoices.Add("PNG Image", new List<string>() { ".png" });
                savePicker.SuggestedFileName = "Diagram";

                var file = await savePicker.PickSaveFileAsync();
                if (file == null) return;

                var pngBytes = await _diagramExportService.RasterizeSvgToPngAsync(svgContent);
                if (pngBytes.Length == 0)
                {
                    _logger.LogWarning("Diagram PNG export produced empty output — SVG may be invalid.");
                    return;
                }

                await _exportService.SavePngAsync(file.Path, pngBytes);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to export diagram as PNG: {ex.Message}", ex);
            }
        }

        #endregion

        #region Mermaid Update

        private async Task CheckForMermaidUpdatesAsync()
        {
            await Task.Delay(TimeSpan.FromSeconds(5));

            try
            {
                if (_isClosed) return;

                // Automatic check: at most once per 24 hours (timestamp persisted in settings),
                // using the small npm "latest" manifest. Returns null when not due.
                var versionInfo = await _mermaidUpdateService.ThrottledCheckForUpdatesAsync();
                if (versionInfo == null)
                {
                    _logger.LogDebug("Mermaid update check skipped (already checked within 24 hours)");
                    return;
                }

                _logger.LogInformation($"Mermaid update check: Current={versionInfo.CurrentVersion}, Latest={versionInfo.LatestVersion}, UpdateAvailable={versionInfo.UpdateAvailable}");

                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    try
                    {
                        if (UpdateInfoBar == null)
                        {
                            _logger.LogError("Error: UpdateInfoBar is null");
                            return;
                        }

                        if (UpdateInfoBar.ActionButton is Button button)
                        {
                            if (versionInfo.UpdateAvailable)
                            {
                                _logger.LogInformation("Showing update notification in UI");
                                button.Visibility = Visibility.Visible;
                                button.IsEnabled = true;
                                UpdateInfoBar.Message = $"A new version of Mermaid.js ({versionInfo.LatestVersion}) is available. You are using version {versionInfo.CurrentVersion}.";
                                UpdateInfoBar.Severity = InfoBarSeverity.Informational;
                                UpdateInfoBar.IsOpen = true;
                            }
                            else
                            {
                                _logger.LogInformation("No update available, hiding notification");
                                button.Visibility = Visibility.Collapsed;
                                UpdateInfoBar.IsOpen = false;
                            }
                        }
                        else
                        {
                            _logger.LogWarning("Warning: Update button not found in UpdateInfoBar");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError($"Error updating UI: {ex.Message}", ex);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to check for Mermaid.js updates: {ex.Message}", ex);
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    if (UpdateInfoBar?.ActionButton is Button button)
                    {
                        button.Visibility = Visibility.Collapsed;
                        UpdateInfoBar.IsOpen = false;
                    }
                });
            }
        }

        private async void UpdateMermaid_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (UpdateInfoBar.ActionButton is Button updateButton)
                {
                    updateButton.IsEnabled = false;
                }
                UpdateInfoBar.Message = "Updating Mermaid.js...";
                UpdateInfoBar.Severity = InfoBarSeverity.Informational;

                var versionInfo = await _mermaidUpdateService.CheckForUpdatesAsync();

                if (string.IsNullOrEmpty(versionInfo.LatestVersion))
                {
                    ShowUpdateError("Could not determine the latest version.");
                    return;
                }

                var success = await _mermaidUpdateService.DownloadAndInstallUpdateAsync(versionInfo.LatestVersion);

                if (!success)
                {
                    ShowUpdateError("Failed to download and install the update.");
                    return;
                }

                _logger.LogInformation($"Mermaid.js {versionInfo.LatestVersion} installed to Data\\Mermaid");

                // Only the HTTP disk cache can hold the old mermaid.min.js; cookies, local
                // storage and other user data are left untouched.
                if (PreviewBrowser?.CoreWebView2 != null)
                {
                    try
                    {
                        await PreviewBrowser.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
                        _logger.LogInformation("Cleared WebView2 disk cache");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning($"Failed to clear WebView2 disk cache: {ex.Message}");
                    }
                }

                // The new Mermaid.js is mapped at startup: ask before restarting if work would be lost
                if (!await ConfirmRestartWithUnsavedChangesAsync(versionInfo.LatestVersion))
                {
                    UpdateInfoBar.Message = $"Mermaid.js {versionInfo.LatestVersion} is installed and will be used the next time you start the app.";
                    UpdateInfoBar.Severity = InfoBarSeverity.Success;
                    UpdateInfoBar.IsOpen = true;
                    if (UpdateInfoBar.ActionButton is Button laterButton)
                    {
                        laterButton.Visibility = Visibility.Collapsed;
                    }
                    return;
                }

                UpdateInfoBar.Message = $"Mermaid.js has been successfully updated to version {versionInfo.LatestVersion}. Restarting application...";
                UpdateInfoBar.Severity = InfoBarSeverity.Success;
                UpdateInfoBar.IsOpen = true;

                // Let the message render before the window goes away
                await Task.Delay(1000);

                _logger.LogInformation("Restarting application to apply Mermaid.js update...");
                LoggingService.Instance.Flush(TimeSpan.FromSeconds(2));
                var failure = AppInstance.Restart("");
                _logger.LogWarning($"Automatic restart failed ({failure}); exiting");
                Application.Current.Exit();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to update Mermaid.js: {ex.Message}", ex);
                ShowUpdateError($"Update failed: {ex.Message}");
            }
        }

        private void ShowUpdateError(string message)
        {
            UpdateInfoBar.Message = message;
            UpdateInfoBar.Severity = InfoBarSeverity.Error;
            if (UpdateInfoBar.ActionButton is Button button)
            {
                button.IsEnabled = true;
            }
        }

        /// <summary>
        /// Returns true when the app may restart now: either nothing is unsaved, or the user chose
        /// "Restart Now" after being warned which documents have unsaved changes.
        /// </summary>
        private async Task<bool> ConfirmRestartWithUnsavedChangesAsync(string version)
        {
            SyncEditorToActiveTab();

            var unsaved = _tabService.Tabs.Where(t => t.IsDirty).Select(t => t.FileName).ToList();
            if (_isBuilderVisible && DiagramCanvasControl?.ViewModel.HasUnsavedChanges == true)
            {
                unsaved.Add("Diagram Builder");
            }

            if (unsaved.Count == 0)
            {
                return true;
            }

            var dialog = new ContentDialog
            {
                Title = "Restart to Apply Mermaid.js Update",
                Content = $"Mermaid.js {version} is installed. Restarting now will discard unsaved changes in:\n\n"
                    + string.Join("\n", unsaved.Select(name => "• " + name))
                    + "\n\nSave your work first, or restart later to use the new version.",
                PrimaryButtonText = "Restart Now",
                CloseButtonText = "Later",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = this.Content.XamlRoot
            };

            var result = await dialog.ShowAsync();
            _logger.LogInformation($"Unsaved changes in {unsaved.Count} document(s); user chose {(result == ContentDialogResult.Primary ? "restart now" : "restart later")}");
            return result == ContentDialogResult.Primary;
        }

        #endregion

        #region About and Log Handlers

        private async void About_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ShowAboutDialogAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to show About dialog: {ex.Message}", ex);
            }
        }

        private async Task ShowAboutDialogAsync()
        {
            string versionString;
            string installDateString;

            if (MermaidDiagramApp.Services.AppEnvironment.IsPackaged)
            {
                var package = Windows.ApplicationModel.Package.Current;
                var version = package.Id.Version;
                versionString = $"App Version: {version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
                installDateString = $"Installed: {package.InstalledDate.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
            }
            else
            {
                // Portable mode: derive the version from the assembly and the install date
                // from the executable's last-write time.
                var asmVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version
                                 ?? new Version(1, 0, 0, 0);
                versionString = $"App Version: {asmVersion.Major}.{asmVersion.Minor}.{asmVersion.Build}.{asmVersion.Revision}";
                try
                {
                    var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName
                                  ?? System.Reflection.Assembly.GetExecutingAssembly().Location;
                    var installDate = System.IO.File.GetLastWriteTime(exePath);
                    installDateString = $"Installed: {installDate:yyyy-MM-dd HH:mm:ss}";
                }
                catch
                {
                    installDateString = "Installed: (portable)";
                }
            }

            string mermaidVersionString;
            try
            {
                // Prefer what the renderer actually loaded; otherwise what it is configured to load
                var location = _mermaidLocation ?? await Task.Run(() => _mermaidUpdateService.ResolveMermaidScript());
                var version = _loadedMermaidVersion ?? location.DisplayVersion;
                var source = _loadedMermaidSource ?? location.SourceName;
                mermaidVersionString = $"Mermaid.js Version: {version} ({source})";
                _logger.LogInformation($"Mermaid version: {version} ({source})");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error determining Mermaid.js version: {ex.Message}", ex);
                mermaidVersionString = "Mermaid.js Version: Error checking version";
            }

            string markdownVersionString = "markdown-it Version: Checking...";
            try
            {
                if (_isWebViewReady && PreviewBrowser?.CoreWebView2 != null)
                {
                    var markdownVersionJson = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                        "window.md && window.md.constructor && window.md.constructor.version ? window.md.constructor.version : 'Unknown'");
                    var markdownVersion = System.Text.Json.JsonSerializer.Deserialize<string>(markdownVersionJson);
                    
                    if (!string.IsNullOrEmpty(markdownVersion) && markdownVersion != "Unknown")
                    {
                        markdownVersionString = $"markdown-it Version: {markdownVersion}";
                    }
                    else
                    {
                        markdownVersionString = "markdown-it Version: 13.0.1";
                    }
                }
                else
                {
                    markdownVersionString = "markdown-it Version: 13.0.1";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error determining markdown-it version: {ex.Message}", ex);
                markdownVersionString = "markdown-it Version: 13.0.1";
            }

            string katexVersionString = "KaTeX Version: Checking...";
            try
            {
                string katexVersion = string.Empty;

                if (_isWebViewReady && PreviewBrowser?.CoreWebView2 != null)
                {
                    var katexVersionJson = await PreviewBrowser.CoreWebView2.ExecuteScriptAsync(
                        "window.katex && window.katex.version ? window.katex.version : 'Unknown'");
                    var runtimeVersion = System.Text.Json.JsonSerializer.Deserialize<string>(katexVersionJson);

                    if (!string.IsNullOrEmpty(runtimeVersion) && runtimeVersion != "Unknown")
                    {
                        katexVersion = runtimeVersion;
                    }
                }

                if (string.IsNullOrWhiteSpace(katexVersion))
                {
                    // Fall back to the bundled katex-version.txt shipped in the package Assets.
                    var assetsPath = MermaidDiagramApp.Services.AppEnvironment.AssetsPath;
                    var katexVersionFile = await StorageFile.GetFileFromPathAsync(Path.Combine(assetsPath, "katex-version.txt"));
                    var fileContents = await FileIO.ReadTextAsync(katexVersionFile);
                    katexVersion = fileContents?.Trim() ?? string.Empty;
                }

                katexVersionString = string.IsNullOrWhiteSpace(katexVersion)
                    ? "KaTeX Version: 0.16.9"
                    : $"KaTeX Version: {katexVersion}";
                _logger.LogInformation($"KaTeX version: {katexVersion}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error determining KaTeX version: {ex.Message}", ex);
                katexVersionString = "KaTeX Version: 0.16.9";
            }

            VersionTextBlock.Text = versionString;
            InstallDateTextBlock.Text = installDateString;
            MermaidVersionTextBlock.Text = mermaidVersionString;
            MarkdownVersionTextBlock.Text = markdownVersionString;
            KatexVersionTextBlock.Text = katexVersionString;

            AboutDialog.XamlRoot = this.Content.XamlRoot;
            await AboutDialog.ShowAsync();
        }

        private async void OpenLogFile_Click(object sender, RoutedEventArgs e)
        {
            var provider = LoggingService.Instance.LogFileProvider;
            if (provider == null)
            {
                _logger.LogWarning("Log file provider is not available.");
                await ShowMessageAsync("Logs unavailable", "Logging has not been initialised yet. Please try again after restarting the application.");
                return;
            }

            try
            {
                Directory.CreateDirectory(provider.LogsDirectory);

                if (!File.Exists(provider.CurrentLogFilePath))
                {
                    using (File.Create(provider.CurrentLogFilePath)) { }
                }

                var storageFile = await StorageFile.GetFileFromPathAsync(provider.CurrentLogFilePath);
                var launched = await Windows.System.Launcher.LaunchFileAsync(storageFile);
                if (!launched)
                {
                    _logger.LogWarning("Windows failed to open the log file automatically.");
                    await ShowMessageAsync("Open Log File", "Windows could not open the log file automatically. It is located in the Logs folder inside the app's LocalState.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to open log file: {ex.Message}", ex);
                await ShowMessageAsync("Open Log File Failed", $"Could not open the log file.\n\n{ex.Message}");
            }
        }

        private async void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        {
            var provider = LoggingService.Instance.LogFileProvider;
            if (provider == null)
            {
                _logger.LogWarning("Log file provider is not available.");
                await ShowMessageAsync("Logs unavailable", "Logging has not been initialised yet. Please try again after restarting the application.");
                return;
            }

            try
            {
                Directory.CreateDirectory(provider.LogsDirectory);

                var storageFolder = await StorageFolder.GetFolderFromPathAsync(provider.LogsDirectory);
                var launched = await Windows.System.Launcher.LaunchFolderAsync(storageFolder);
                if (!launched)
                {
                    _logger.LogWarning("Windows failed to open the log folder automatically.");
                    await ShowMessageAsync("Open Log Folder", "Windows could not open the log folder automatically. Please browse to the folder manually.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to open log folder: {ex.Message}", ex);
                await ShowMessageAsync("Open Log Folder Failed", $"Could not open the log folder.\n\n{ex.Message}");
            }
        }

        #endregion
    }
}
