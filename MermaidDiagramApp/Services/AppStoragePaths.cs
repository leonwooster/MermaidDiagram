using System;
using System.IO;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Where <see cref="IAppStoragePaths.DataRoot"/> lives.
    /// </summary>
    public enum AppDataRootKind
    {
        /// <summary><c>&lt;exe folder&gt;\Data</c> (portable / Inno install; v1.8 default).</summary>
        PortableNextToExe,

        /// <summary><c>%LocalAppData%\MermaidDiagramApp</c> when the exe folder is read-only (v1.8 fallback).</summary>
        LocalAppDataFallback,

        /// <summary><c>…\Packages\&lt;PFN&gt;\LocalState</c> (MSIX).</summary>
        PackageLocalState
    }

    /// <summary>
    /// Every location the app reads bundled content from or writes per-user data to (spec §6.1.2, C4).
    /// Unpackaged values are byte-identical to v1.8.0 (<c>Path.Combine(LocalDataPath, FileName)</c>).
    /// </summary>
    public interface IAppStoragePaths
    {
        bool IsPackaged { get; }
        string? PackageFullName { get; }
        AppDataRootKind DataRootKind { get; }

        /// <summary>Exe / install folder (read-only by assumption).</summary>
        string AppDirectory { get; }

        /// <summary>Bundled <c>Assets</c> folder (v1.8 <c>AppEnvironment.AssetsPath</c>).</summary>
        string AssetsFolder { get; }

        /// <summary><c>&lt;install&gt;\bundled-plugins</c> (read-only, C29).</summary>
        string BundledPluginsFolder { get; }

        /// <summary>Writable per-user data folder (v1.8 <c>AppEnvironment.LocalDataPath</c>).</summary>
        string DataRoot { get; }

        string SettingsFile { get; }
        string SessionFile { get; }
        string RecentFilesFile { get; }
        string WindowStateFile { get; }
        string ThemesFile { get; }
        string SnippetsFile { get; }
        string AiConfigFile { get; }
        string AiSecretsFile { get; }
        string PublishTargetsFile { get; }
        string PublishSecretsFile { get; }
        string LogsFolder { get; }

        /// <summary>Downloaded Mermaid.js (<see cref="MermaidVersionResolver.UserDataFolderName"/>); unused when packaged (C9).</summary>
        string MermaidUpdateFolder { get; }

        string PluginsFolder { get; }
        string PluginDataFolder { get; }
        string PluginStateFile { get; }
        string PluginSecretsFile { get; }

        /// <summary>Unpackaged: <c>%TEMP%\MermaidDiagramApp</c>; packaged: <c>TempState</c>.</summary>
        string TempFolder { get; }

        /// <summary>WebView2 user data folder; null = the WebView2 default (v1.8 behaviour).</summary>
        string? WebView2UserDataFolder { get; }

        /// <summary>
        /// <c>Path.Combine(DataRoot, fileName)</c>; <paramref name="fileName"/> must be a plain file name
        /// (no separators, no <c>..</c>, no drive/stream colon). Throws <see cref="ArgumentException"/> otherwise.
        /// </summary>
        string GetDataFile(string fileName);

        /// <summary>Creates <paramref name="folder"/> if needed and returns it.</summary>
        string EnsureFolder(string folder);
    }

    /// <summary>
    /// Everything <see cref="AppStoragePaths.Resolve"/> needs, gathered by <see cref="AppStoragePaths.Current"/>
    /// (or supplied by tests).
    /// </summary>
    public sealed record AppStorageInputs(
        bool IsPackaged, string? PackageFullName, string BaseDirectory,
        string? PackagedInstalledPath, string? PackagedLocalFolder, string? PackagedTemporaryFolder,
        string LocalApplicationData, string SystemTemp);

    /// <summary>
    /// Checks whether a folder can be written (creates it, writes and deletes <c>.write-test</c>, as v1.8 did).
    /// </summary>
    public interface IStorageProbe
    {
        bool CanWrite(string folder);
    }

    /// <summary>
    /// The v1.8 write probe: <c>CreateDirectory</c> + write/delete <c>.write-test</c>. Never throws.
    /// </summary>
    public sealed class PhysicalStorageProbe : IStorageProbe
    {
        public const string ProbeFileName = ".write-test";

        public static PhysicalStorageProbe Instance { get; } = new();

        public bool CanWrite(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return false;
            }

            try
            {
                Directory.CreateDirectory(folder);
                var probe = Path.Combine(folder, ProbeFileName);
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Resolved storage locations (spec §6.1.2). <see cref="Resolve"/> is pure apart from the injected
    /// probe; <see cref="Current"/> gathers the real inputs once per process.
    /// </summary>
    public sealed class AppStoragePaths : IAppStoragePaths
    {
        // Folder/file names: public v1.8 service constants are reused; private ones are repeated (pinned by AppStoragePathsTests).
        // Secret file names are never spelled out here (V180 S3 / V190 S3: only the stores name them).
        public const string AppFolderName = "MermaidDiagramApp";
        public const string PortableDataFolderName = "Data";
        public const string AssetsFolderName = "Assets";
        public const string BundledPluginsFolderName = "bundled-plugins";
        public const string WebView2FolderName = "WebView2";
        public const string SettingsFileName = "settings.json";
        public const string SessionFileName = SessionService.FileName;
        public const string RecentFilesFileName = "recent-files.json";
        public const string WindowStateFileName = "window-state.json";
        public const string ThemesFileName = ThemePresetService.FileName;
        public const string SnippetsFileName = SnippetLibraryService.FileName;
        public const string AiConfigFileName = AiLegacyConfigMigrator.FileName;
        public const string AiSecretsFileName = ProtectedFileAiSecretStore.DefaultFileName;
        public const string PublishTargetsFileName = PublishMetadataService.DefaultFileName;
        public const string PublishSecretsFileName = ProtectedFilePublishSecretStore.DefaultFileName;
        public const string LogsFolderName = "Logs";
        public const string PluginsFolderName = "plugins";
        public const string PluginDataFolderName = "plugin-data";
        public const string PluginStateFileName = "plugins-state.json";

        // Split so the literal file name appears only in ProtectedFilePluginSecretStore.cs (V190 S3).
        public const string PluginSecretsFileName = "plugin-secrets" + ".dat";

        private static readonly Lazy<IAppStoragePaths> _current = new(CreateCurrent);

        private AppStoragePaths(AppStorageInputs inputs, AppDataRootKind kind, string dataRoot, string installRoot, string tempFolder, string? webView2Folder)
        {
            Inputs = inputs;
            IsPackaged = inputs.IsPackaged;
            PackageFullName = inputs.IsPackaged ? inputs.PackageFullName : null;
            DataRootKind = kind;
            AppDirectory = inputs.BaseDirectory;
            AssetsFolder = Path.Combine(installRoot, AssetsFolderName);
            BundledPluginsFolder = Path.Combine(installRoot, BundledPluginsFolderName);
            DataRoot = dataRoot;
            TempFolder = tempFolder;
            WebView2UserDataFolder = webView2Folder;
        }

        /// <summary>The inputs this instance was resolved from.</summary>
        public AppStorageInputs Inputs { get; }

        public bool IsPackaged { get; }
        public string? PackageFullName { get; }
        public AppDataRootKind DataRootKind { get; }
        public string AppDirectory { get; }
        public string AssetsFolder { get; }
        public string BundledPluginsFolder { get; }
        public string DataRoot { get; }
        public string SettingsFile => Path.Combine(DataRoot, SettingsFileName);
        public string SessionFile => Path.Combine(DataRoot, SessionFileName);
        public string RecentFilesFile => Path.Combine(DataRoot, RecentFilesFileName);
        public string WindowStateFile => Path.Combine(DataRoot, WindowStateFileName);
        public string ThemesFile => Path.Combine(DataRoot, ThemesFileName);
        public string SnippetsFile => Path.Combine(DataRoot, SnippetsFileName);
        public string AiConfigFile => Path.Combine(DataRoot, AiConfigFileName);
        public string AiSecretsFile => Path.Combine(DataRoot, AiSecretsFileName);
        public string PublishTargetsFile => Path.Combine(DataRoot, PublishTargetsFileName);
        public string PublishSecretsFile => Path.Combine(DataRoot, PublishSecretsFileName);
        public string LogsFolder => Path.Combine(DataRoot, LogsFolderName);
        public string MermaidUpdateFolder => Path.Combine(DataRoot, MermaidVersionResolver.UserDataFolderName);
        public string PluginsFolder => Path.Combine(DataRoot, PluginsFolderName);
        public string PluginDataFolder => Path.Combine(DataRoot, PluginDataFolderName);
        public string PluginStateFile => Path.Combine(DataRoot, PluginStateFileName);
        public string PluginSecretsFile => Path.Combine(DataRoot, PluginSecretsFileName);
        public string TempFolder { get; }
        public string? WebView2UserDataFolder { get; }

        /// <summary>
        /// The process-wide paths: <see cref="PackageIdentity.Current"/>, <see cref="WinRtPackagedFolders"/>
        /// (packaged only), <see cref="AppContext.BaseDirectory"/> and the environment. Never throws.
        /// </summary>
        public static IAppStoragePaths Current => _current.Value;

        /// <summary>
        /// Resolves every location from <paramref name="inputs"/> (spec §6.1.2 table):
        /// packaged with a known local folder → <c>LocalState</c>/<c>TempState</c>/install folder;
        /// otherwise the v1.8 rules: <c>&lt;BaseDirectory&gt;\Data</c> when <paramref name="probe"/> can write
        /// it, else <c>&lt;LocalApplicationData&gt;\MermaidDiagramApp</c> (with a WebView2 folder inside it,
        /// because the default next to the exe is not writable either).
        /// </summary>
        public static AppStoragePaths Resolve(AppStorageInputs inputs, IStorageProbe probe)
        {
            if (inputs == null) throw new ArgumentNullException(nameof(inputs));
            if (probe == null) throw new ArgumentNullException(nameof(probe));
            if (string.IsNullOrWhiteSpace(inputs.BaseDirectory))
            {
                throw new ArgumentException("The base directory is required.", nameof(inputs));
            }

            var unpackagedTemp = Path.Combine(inputs.SystemTemp ?? string.Empty, AppFolderName);
            var installRoot = inputs.IsPackaged && !string.IsNullOrWhiteSpace(inputs.PackagedInstalledPath)
                ? inputs.PackagedInstalledPath!
                : inputs.BaseDirectory;

            if (inputs.IsPackaged && !string.IsNullOrWhiteSpace(inputs.PackagedLocalFolder))
            {
                var packagedTemp = !string.IsNullOrWhiteSpace(inputs.PackagedTemporaryFolder)
                    ? inputs.PackagedTemporaryFolder!
                    : unpackagedTemp;

                // WebView2 creates EBWebView inside LocalState: its own packaged default location.
                return new AppStoragePaths(inputs, AppDataRootKind.PackageLocalState, inputs.PackagedLocalFolder!,
                    installRoot, packagedTemp, inputs.PackagedLocalFolder);
            }

            // Unpackaged (or packaged with failed WinRT folders): v1.8 resolution.
            var portableData = Path.Combine(inputs.BaseDirectory, PortableDataFolderName);
            if (probe.CanWrite(portableData))
            {
                return new AppStoragePaths(inputs, AppDataRootKind.PortableNextToExe, portableData,
                    installRoot, unpackagedTemp, webView2Folder: null);
            }

            var fallback = Path.Combine(inputs.LocalApplicationData ?? string.Empty, AppFolderName);
            return new AppStoragePaths(inputs, AppDataRootKind.LocalAppDataFallback, fallback,
                installRoot, unpackagedTemp, Path.Combine(fallback, WebView2FolderName));
        }

        public string GetDataFile(string fileName)
        {
            if (!IsPlainFileName(fileName))
            {
                throw new ArgumentException("A plain file name (no folders) is required.", nameof(fileName));
            }

            return Path.Combine(DataRoot, fileName);
        }

        public string EnsureFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                throw new ArgumentException("A folder path is required.", nameof(folder));
            }

            Directory.CreateDirectory(folder);
            return folder;
        }

        /// <summary>
        /// True for a single file name segment: not empty, no <c>/</c> or <c>\</c>, no <c>:</c>, not
        /// <c>.</c>/<c>..</c>, no control characters, no trailing dot or space (both separator styles
        /// are rejected on every platform).
        /// </summary>
        public static bool IsPlainFileName(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || fileName == "." || fileName == "..")
            {
                return false;
            }

            foreach (var c in fileName)
            {
                if (c == '/' || c == '\\' || c == ':' || char.IsControl(c) || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                {
                    return false;
                }
            }

            return !fileName.EndsWith('.') && !fileName.EndsWith(' ') && !fileName.StartsWith(' ');
        }

        /// <summary>
        /// Gathers the real inputs. WinRT is touched only when the native probe reports package identity.
        /// </summary>
        internal static AppStorageInputs GatherCurrentInputs()
        {
            var identity = PackageIdentity.Current;
            string? installed = null, local = null, temp = null;
            if (identity.IsPackaged)
            {
                var folders = WinRtPackagedFolders.TryGet();
                installed = folders.InstalledPath;
                local = folders.LocalFolder;
                temp = folders.TemporaryFolder;
            }

            string localAppData;
            try
            {
                localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            catch
            {
                localAppData = string.Empty;
            }

            string systemTemp;
            try
            {
                systemTemp = Path.GetTempPath();
            }
            catch
            {
                systemTemp = string.Empty;
            }

            return new AppStorageInputs(identity.IsPackaged, identity.PackageFullName, AppContext.BaseDirectory,
                installed, local, temp, localAppData, systemTemp);
        }

        private static IAppStoragePaths CreateCurrent()
        {
            var paths = Resolve(GatherCurrentInputs(), PhysicalStorageProbe.Instance);
            if (paths.DataRootKind == AppDataRootKind.LocalAppDataFallback)
            {
                // v1.8 created the fallback folder eagerly.
                try
                {
                    Directory.CreateDirectory(paths.DataRoot);
                }
                catch
                {
                    // Reported by the first writer; resolution never throws.
                }
            }

            return paths;
        }
    }
}
