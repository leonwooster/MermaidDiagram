// MainWindow.CommandLine.cs
// Partial class for MainWindow that opens files passed on the command line, via Explorer
// (.md file association / MSIX file activation) or forwarded from a second app instance.
// Files are queued until the window content is loaded and the WebView2 preview is ready,
// then opened through the shared OpenFileInTabAsync path.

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
        /// <summary>
        /// Maximum time to wait for the preview to become ready before opening external files
        /// anyway (the preview re-renders the active document once it does become ready).
        /// </summary>
        private static readonly TimeSpan ExternalOpenPreviewTimeout = TimeSpan.FromSeconds(20);

        private readonly TaskCompletionSource _contentLoadedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _previewReadyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
                    await _contentLoadedTcs.Task;
                    var ready = await Task.WhenAny(_previewReadyTcs.Task, Task.Delay(ExternalOpenPreviewTimeout));
                    if (ready != _previewReadyTcs.Task)
                    {
                        _logger.LogWarning("Preview not ready yet; opening requested files anyway");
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
