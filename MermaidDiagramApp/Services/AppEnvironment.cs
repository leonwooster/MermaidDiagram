using System;
using System.IO;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Provides runtime-aware access to the application's asset directory and a writable
    /// local-data directory, working in BOTH MSIX-packaged and unpackaged (portable) modes.
    ///
    /// v1.9: a façade over <see cref="AppStoragePaths.Current"/> (public API unchanged). Package
    /// identity comes from <see cref="PackageIdentity"/> (P/Invoke, no WinRT); the package folders
    /// come from <see cref="WinRtPackagedFolders"/> only when the app is packaged. Unpackaged results
    /// are identical to v1.8: assets next to the exe, data in a <c>Data</c> folder next to the exe or,
    /// if the install directory is read-only, under <c>%LocalAppData%\MermaidDiagramApp</c>.
    /// </summary>
    public static class AppEnvironment
    {
        /// <summary>
        /// True when the app is running inside an MSIX package; false when running as a
        /// standalone/portable executable.
        /// </summary>
        public static bool IsPackaged => AppStoragePaths.Current.IsPackaged;

        /// <summary>
        /// Absolute path to the bundled <c>Assets</c> folder (containing the WebView2 HTML,
        /// mermaid.min.js, KaTeX, fonts, etc.), valid in both packaged and portable modes.
        /// </summary>
        public static string AssetsPath => AppStoragePaths.Current.AssetsFolder;

        /// <summary>
        /// Absolute path to a writable directory for logs, settings, recent files, and other
        /// per-user state. In packaged mode this is the package <c>LocalState</c> folder; in portable
        /// mode it is a <c>Data</c> folder next to the exe (or under %LocalAppData% as a fallback).
        /// </summary>
        public static string LocalDataPath => AppStoragePaths.Current.DataRoot;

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
    }
}
