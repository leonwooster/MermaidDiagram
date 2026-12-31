// MainWindow.CommandLine.cs
// Partial class for MainWindow that opens files passed on the command line, via Explorer
// (.md file association / MSIX file activation) or forwarded from a second app instance.
// Files are queued only until the window content is loaded (dialogs need a XamlRoot), then
// opened through the shared OpenFileInTabAsync path while WebView2 is still initializing: the
// editor shows the text immediately and the preview renders as soon as the renderer is ready.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        private readonly TaskCompletionSource _contentLoadedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _externalOpenLock = new(1, 1);

        /// <summary>
        /// Opens files requested from outside the app (startup arguments, Explorer, another instance).
        /// Safe to call before the window has loaded; must be called on the UI thread.
        /// </summary>
        internal async void OpenExternalFiles(CommandLineParseResult request, bool bringToFront)
        {
            if (request == null || (request.FilePaths.Count == 0 && request.Errors.Count == 0))
            {
                if (bringToFront)
                {
                    BringToForeground();
                }
                return;
            }

            try
            {
                if (bringToFront)
                {
                    BringToForeground();
                }

                await _externalOpenLock.WaitAsync();
                try
                {
                    // No wait for the WebView2 preview: the file loads into the editor right away
                    // and OnWebViewReady renders the active tab once the renderer is up.
                    await _contentLoadedTcs.Task;

                    // The restored session goes in first, so requested files open on top of it
                    // (an already-open file is just activated) and never replace the user's tabs
                    await _sessionRestoredTcs.Task;
                    if (!_isWebViewReady)
                    {
                        _logger.LogInformation("Opening requested files while the preview is still initializing");
                    }

                    await OpenExternalFilesCoreAsync(request);
                }
                finally
                {
                    _externalOpenLock.Release();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error opening files from command line: {ex.Message}", ex);
            }
        }

        private async Task OpenExternalFilesCoreAsync(CommandLineParseResult request)
        {
            var problems = new List<string>();
            foreach (var error in request.Errors)
            {
                _logger.LogWarning($"Command-line file rejected ({error.Kind}): {error.FullPath ?? error.Argument}");
                problems.Add(error.Message);
            }

            foreach (var path in request.FilePaths)
            {
                try
                {
                    // Re-check: the file may have been removed since the arguments were parsed/forwarded.
                    if (!File.Exists(path))
                    {
                        problems.Add(new CommandLineFileError(path, path, CommandLineFileErrorKind.NotFound).Message);
                        continue;
                    }

                    _logger.LogInformation($"Opening file from command line: {path}");
                    await OpenFileInTabAsync(path);
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Failed to open '{path}' from command line: {ex.Message}", ex);
                    problems.Add($"'{Path.GetFileName(path)}' could not be opened: {ex.Message}");
                }
            }

            if (problems.Count > 0)
            {
                await ShowMessageAsync(
                    problems.Count == 1 ? "Could Not Open File" : "Could Not Open Files",
                    CommandLineFileArguments.FormatErrors(problems));
            }
        }

        /// <summary>
        /// Restores the window if minimized and brings it to the foreground. The forwarding
        /// instance grants us foreground rights via AllowSetForegroundWindow.
        /// </summary>
        private void BringToForeground()
        {
            try
            {
                var appWindow = GetAppWindowForCurrentWindow();
                if (appWindow.Presenter is OverlappedPresenter presenter
                    && presenter.State == OverlappedPresenterState.Minimized)
                {
                    presenter.Restore();
                }

                Activate();
                SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Could not bring window to foreground: {ex.Message}");
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
    }
}
