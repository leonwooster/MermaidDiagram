using System;
using System.Diagnostics;
using System.IO;

namespace MermaidDiagramApp.Services
{
    /// <summary>Outcome of <see cref="DrawioDesktopLauncher.Launch"/>.</summary>
    internal enum DrawioLaunchOutcome
    {
        /// <summary>draw.io Desktop was started with the file.</summary>
        Launched,
        /// <summary>draw.io Desktop isn't installed at a known location: the caller offers the app picker / web / Save a copy.</summary>
        NotFound,
        /// <summary>The file is invalid or the process could not be started.</summary>
        Failed
    }

    internal sealed record DrawioLaunchResult(DrawioLaunchOutcome Outcome, string? ExecutablePath, string Message);

    /// <summary>
    /// Starts draw.io Desktop on a bridge file (spec §5.8). The executable comes only from
    /// <see cref="DrawioDesktopLocator"/> (fixed candidates or a validated override), the process is
    /// started with <c>UseShellExecute = false</c> and exactly one <c>ArgumentList</c> entry (the file),
    /// never a command line string. When draw.io isn't found the caller (Pass 2) falls back to
    /// <c>Launcher.LaunchFileAsync</c> with the application picker. TODO-PASS2: the WinRT picker
    /// fallback lives in <c>MainWindow.Drawio.cs</c>; this class stays free of WinRT types.
    /// </summary>
    internal sealed class DrawioDesktopLauncher
    {
        public const string NotFoundMessage = "draw.io Desktop wasn't found.";

        private readonly Func<string, string?> _getEnvironmentVariable;
        private readonly Func<string, bool> _fileExists;
        private readonly Func<ProcessStartInfo, bool> _start;

        public DrawioDesktopLauncher(Func<string, string?>? getEnvironmentVariable = null, Func<string, bool>? fileExists = null,
                                     Func<ProcessStartInfo, bool>? start = null)
        {
            _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
            _fileExists = fileExists ?? File.Exists;
            _start = start ?? StartProcess;
        }

        /// <summary>Launches draw.io on <paramref name="fullFilePath"/> (must be absolute, end with <c>.drawio</c> and exist). Never throws.</summary>
        public DrawioLaunchResult Launch(string? fullFilePath, string? userOverride = null)
        {
            if (string.IsNullOrWhiteSpace(fullFilePath) || !Path.IsPathFullyQualified(fullFilePath)
                || !fullFilePath.EndsWith(".drawio", StringComparison.OrdinalIgnoreCase))
            {
                return new DrawioLaunchResult(DrawioLaunchOutcome.Failed, null, "The draw.io file path is invalid.");
            }
            if (!SafeExists(fullFilePath))
            {
                return new DrawioLaunchResult(DrawioLaunchOutcome.Failed, null, "The draw.io file doesn't exist.");
            }

            var location = DrawioDesktopLocator.Locate(_getEnvironmentVariable, _fileExists, userOverride);
            if (location == null) return new DrawioLaunchResult(DrawioLaunchOutcome.NotFound, null, NotFoundMessage);

            try
            {
                var started = _start(CreateStartInfo(location.ExecutablePath, fullFilePath));
                return started
                    ? new DrawioLaunchResult(DrawioLaunchOutcome.Launched, location.ExecutablePath, "Opened in draw.io.")
                    : new DrawioLaunchResult(DrawioLaunchOutcome.Failed, location.ExecutablePath, "draw.io Desktop couldn't be started.");
            }
            catch (Exception)
            {
                return new DrawioLaunchResult(DrawioLaunchOutcome.Failed, location.ExecutablePath, "draw.io Desktop couldn't be started.");
            }
        }

        /// <summary>No shell, one argument (the file), working directory = the executable's folder.</summary>
        internal static ProcessStartInfo CreateStartInfo(string executablePath, string fullFilePath)
        {
            var info = new ProcessStartInfo(executablePath)
            {
                UseShellExecute = false,
                CreateNoWindow = false
            };
            info.ArgumentList.Add(fullFilePath);
            var folder = Path.GetDirectoryName(executablePath);
            if (!string.IsNullOrEmpty(folder)) info.WorkingDirectory = folder;
            return info;
        }

        private static bool StartProcess(ProcessStartInfo info)
        {
            using var process = Process.Start(info);
            return process != null;
        }

        private bool SafeExists(string path)
        {
            try { return _fileExists(path); }
            catch (Exception) { return false; }
        }
    }
}
