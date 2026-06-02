// MainWindow.Export.cs
// Partial class for MainWindow containing SVG/PNG export handlers
// and Mermaid.js update checking/installation logic.

using System;
using System.Collections.Generic;
using System.IO;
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
            if (PreviewBrowser?.CoreWebView2 == null) return;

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
            }
        }

        private async void ExportPng_Click(object sender, RoutedEventArgs e)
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
                var versionInfo = await _mermaidUpdateService.CheckForUpdatesAsync();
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
                    if (UpdateInfoBar.ActionButton is Button button)
                    {
                        button.Visibility = Visibility.Collapsed;
                        UpdateInfoBar.IsOpen = false;
                    }
                });
            }
        }

        private async void UpdateMermaid_Click(object sender, RoutedEventArgs e)
        {
            if (UpdateInfoBar.ActionButton is Button updateButton)
            {
                updateButton.IsEnabled = false;
            }
            UpdateInfoBar.Message = "Updating Mermaid.js...";
            UpdateInfoBar.Severity = InfoBarSeverity.Informational;

            try
            {
                var versionInfo = await _mermaidUpdateService.CheckForUpdatesAsync();
                
                if (string.IsNullOrEmpty(versionInfo.LatestVersion))
                {
                    UpdateInfoBar.Message = "Could not determine the latest version.";
                    UpdateInfoBar.Severity = InfoBarSeverity.Error;
                    if (UpdateInfoBar.ActionButton is Button btn)
                    {
                        btn.IsEnabled = true;
                    }
                    return;
                }

                var success = await _mermaidUpdateService.DownloadAndInstallUpdateAsync(versionInfo.LatestVersion);
                
                if (!success)
                {
                    UpdateInfoBar.Message = "Failed to download and install the update.";
                    UpdateInfoBar.Severity = InfoBarSeverity.Error;
                    if (UpdateInfoBar.ActionButton is Button btn)
                    {
                        btn.IsEnabled = true;
                    }
                    return;
                }

                if (PreviewBrowser?.CoreWebView2 != null)
                {
                    try 
                    {
                        await PreviewBrowser.CoreWebView2.Profile.ClearBrowsingDataAsync();
                        _logger.LogInformation("Successfully cleared WebView2 cache");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning($"Failed to clear WebView2 cache: {ex.Message}");
                    }
                }

                UpdateInfoBar.Message = $"Mermaid.js has been successfully updated to version {versionInfo.LatestVersion}. Restarting application...";
                UpdateInfoBar.Severity = InfoBarSeverity.Success;
                UpdateInfoBar.IsOpen = true;
                
                await Task.Delay(1000);
                
                _logger.LogInformation("Restarting application to apply Mermaid.js update...");
                AppInstance.Restart("");
                Application.Current.Exit();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to update Mermaid.js: {ex.Message}", ex);
                UpdateInfoBar.Message = $"Update failed: {ex.Message}";
                UpdateInfoBar.Severity = InfoBarSeverity.Error;
                if (UpdateInfoBar.ActionButton is Button button)
                {
                    button.IsEnabled = true;
                }
            }
        }

        #endregion

        #region About and Log Handlers

        private async void About_Click(object sender, RoutedEventArgs e)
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

            string mermaidVersionString = "Mermaid.js Version: Checking...";
            string versionContent = string.Empty;

            try
            {
                var mermaidFolderPath = System.IO.Path.Combine(
                    MermaidDiagramApp.Services.AppEnvironment.LocalDataPath, "Mermaid");
                System.IO.Directory.CreateDirectory(mermaidFolderPath);
                var versionFilePath = System.IO.Path.Combine(mermaidFolderPath, "mermaid-version.txt");

                try
                {
                    if (System.IO.File.Exists(versionFilePath))
                    {
                        versionContent = await System.IO.File.ReadAllTextAsync(versionFilePath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Error reading version file: {ex.Message}", ex);
                }

                if (string.IsNullOrWhiteSpace(versionContent))
                {
                    versionContent = "10.9.0";
                    try
                    {
                        await System.IO.File.WriteAllTextAsync(versionFilePath, versionContent);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError($"Error writing default version: {ex.Message}", ex);
                    }
                }

                mermaidVersionString = $"Mermaid.js Version: {versionContent.Trim()}";
                _logger.LogInformation($"Mermaid version: {versionContent.Trim()}");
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
