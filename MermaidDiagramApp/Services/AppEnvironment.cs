using System;
using System.IO;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Provides runtime-aware access to the application's asset directory and a writable
    /// local-data directory, working in BOTH MSIX-packaged and unpackaged (portable) modes.
    ///
    /// When running packaged (MSIX), packaged-only WinRT APIs such as
    /// <c>Package.Current</c> and <c>ApplicationData.Current</c> are available. When running
    /// as a standalone/portable exe those APIs throw, so this helper falls back to paths
    /// relative to the executable (assets) and a writable data folder next to the exe — or,
    /// if the install directory is read-only, under <c>%LocalAppData%</c>.
    /// </summary>
    public static class AppEnvironment
    {
        private static readonly Lazy<bool> _isPackaged = new(DetectPackaged);
        private static readonly Lazy<string> _assetsPath = new(ResolveAssetsPath);
        private static readonly Lazy<string> _localDataPath = new(ResolveLocalDataPath);

        /// <summary>
        /// True when the app is running inside an MSIX package; false when running as a
        /// standalone/portable executable.
        /// </summary>
        public static bool IsPackaged => _isPackaged.Value;

        /// <summary>
        /// Absolute path to the bundled <c>Assets</c> folder (containing the WebView2 HTML,
        /// mermaid.min.js, KaTeX, fonts, etc.), valid in both packaged and portable modes.
        /// </summary>
        public static string AssetsPath => _assetsPath.Value;

        /// <summary>
        /// Absolute path to a writable directory for logs, settings, recent files, and other
        /// per-user state. In packaged mode this is the MSIX local folder; in portable mode it
        /// is a <c>Data</c> folder next to the exe (or under %LocalAppData% as a fallback).
        /// </summary>
        public static string LocalDataPath => _localDataPath.Value;

        /// <summary>
        /// Returns the absolute path of a subfolder under <see cref="LocalDataPath"/>, creating
        /// it if necessary.
        /// </summary>
        public static string GetLocalDataSubfolder(string name)
        {
            var path = Path.Combine(LocalDataPath, name);
            Directory.CreateDirectory(path);
            return path;
        }

        private static bool DetectPackaged()
        {
            // Package.Current throws InvalidOperationException when running unpackaged.
            try
            {
                _ = Windows.ApplicationModel.Package.Current.Id.Name;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ResolveAssetsPath()
        {
            if (IsPackaged)
            {
                try
                {
                    return Path.Combine(
                        Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Assets");
                }
                catch
                {
                    // Fall through to the unpackaged resolution below.
                }
            }

            // Unpackaged: assets are copied next to the executable.
            return Path.Combine(AppContext.BaseDirectory, "Assets");
        }

        private static string ResolveLocalDataPath()
        {
            if (IsPackaged)
            {
                try
                {
                    return Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                }
                catch
                {
                    // Fall through to the unpackaged resolution below.
                }
            }

            // Portable: prefer a Data folder next to the exe so the app is fully self-contained.
            var portableData = Path.Combine(AppContext.BaseDirectory, "Data");
            try
            {
                Directory.CreateDirectory(portableData);

                // Verify the directory is actually writable (e.g. not under Program Files).
                var probe = Path.Combine(portableData, ".write-test");
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
                return portableData;
            }
            catch
            {
                // Install directory is read-only: fall back to a per-user app-data folder.
                var fallback = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MermaidDiagramApp");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }
    }
}
