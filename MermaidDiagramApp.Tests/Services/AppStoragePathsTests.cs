using System.Reflection;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Shared <see cref="AppStorageInputs"/> for the v1.9 storage tests, in both path styles (G3).
/// Expected values are built with <c>Path.Combine</c> exactly as the v1.8 code did, so they are
/// byte-identical to v1.8 whatever the platform does with the foreign separator.
/// </summary>
internal static class V190StorageInputs
{
    public const string Pfn = "PixlrLabs.MermaidDiagram_1.9.0.0_x64__8wekyb3d8bbwe";

    public sealed record Style(string Name, string BaseDirectory, string LocalAppData, string SystemTemp,
        string InstalledPath, string LocalState, string TempState);

    public static readonly Style Unix = new("unix", "/opt/mermaid-diagram/", "/home/leon/.local/share", "/tmp/",
        "/opt/WindowsApps/" + Pfn, "/home/leon/Packages/MermaidDiagram/LocalState", "/home/leon/Packages/MermaidDiagram/TempState");

    public static readonly Style Windows = new("windows", @"C:\Program Files\MermaidDiagram\", @"C:\Users\leon\AppData\Local",
        @"C:\Users\leon\AppData\Local\Temp\", @"C:\Program Files\WindowsApps\" + Pfn,
        @"C:\Users\leon\AppData\Local\Packages\PixlrLabs.MermaidDiagram_8wekyb3d8bbwe\LocalState",
        @"C:\Users\leon\AppData\Local\Packages\PixlrLabs.MermaidDiagram_8wekyb3d8bbwe\TempState");

    public static Style Get(string name) => name == "unix" ? Unix : Windows;

    public static readonly string[] StyleNames = { "unix", "windows" };

    public static AppStorageInputs Unpackaged(Style s) =>
        new(false, null, s.BaseDirectory, null, null, null, s.LocalAppData, s.SystemTemp);

    public static AppStorageInputs Packaged(Style s) =>
        new(true, Pfn, s.BaseDirectory, s.InstalledPath, s.LocalState, s.TempState, s.LocalAppData, s.SystemTemp);

    /// <summary>Packaged identity, but the WinRT folder calls failed.</summary>
    public static AppStorageInputs PackagedWithoutFolders(Style s) =>
        new(true, Pfn, s.BaseDirectory, null, null, null, s.LocalAppData, s.SystemTemp);

    public sealed class FakeProbe : IStorageProbe
    {
        private readonly bool _writable;
        public List<string> Asked { get; } = new();
        public FakeProbe(bool writable) => _writable = writable;
        public bool CanWrite(string folder) { Asked.Add(folder); return _writable; }
    }

    public static AppStoragePaths Resolve(AppStorageInputs inputs, bool writable) => AppStoragePaths.Resolve(inputs, new FakeProbe(writable));

    /// <summary>v1.8 <c>AppEnvironment.LocalDataPath</c> for the unpackaged rows.</summary>
    public static string V18DataRoot(Style s, bool writable) =>
        writable ? Path.Combine(s.BaseDirectory, "Data") : Path.Combine(s.LocalAppData, "MermaidDiagramApp");

    /// <summary>(property, file name under DataRoot) for every DataRoot-relative location.</summary>
    public static readonly (string Property, string Name)[] DataLocations =
    {
        ("SettingsFile", "settings.json"),
        ("SessionFile", "session.json"),
        ("RecentFilesFile", "recent-files.json"),
        ("WindowStateFile", "window-state.json"),
        ("ThemesFile", "themes.json"),
        ("SnippetsFile", "snippets.json"),
        ("AiConfigFile", "ai-config.json"),
        ("AiSecretsFile", "ai-secrets.dat"),
        ("PublishTargetsFile", "publish-targets.json"),
        ("PublishSecretsFile", "publish-secrets.dat"),
        ("LogsFolder", "Logs"),
        ("MermaidUpdateFolder", "Mermaid"),
        ("PluginsFolder", "plugins"),
        ("PluginDataFolder", "plugin-data"),
        ("PluginStateFile", "plugins-state.json"),
        ("PluginSecretsFile", "plugin-secrets" + ".dat"),
    };

    public static string? Get(IAppStoragePaths paths, string property) =>
        (string?)typeof(IAppStoragePaths).GetProperty(property)!.GetValue(paths);
}

/// <summary>
/// <see cref="AppStoragePaths.Resolve"/> for the three resolution rows of spec §6.1.2 × every
/// property × both path styles, the file-name constants against their owning v1.8 services,
/// <see cref="AppStoragePaths.GetDataFile"/> validation and <see cref="AppStoragePaths.EnsureFolder"/>.
/// </summary>
public sealed class AppStoragePathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-paths-" + Guid.NewGuid().ToString("N"));

    public AppStoragePathsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    public static IEnumerable<object[]> StyleAndLocation() =>
        from style in V190StorageInputs.StyleNames
        from location in V190StorageInputs.DataLocations
        select new object[] { style, location.Property, location.Name };

    // ---------- Row: unpackaged, Data writable (v1.8 portable) ----------

    [Theory]
    [MemberData(nameof(StyleAndLocation))]
    public void Unpackaged_Writable_EveryDataLocation_IsUnderExeData(string style, string property, string name)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable: true);

        Assert.Equal(Path.Combine(Path.Combine(s.BaseDirectory, "Data"), name), V190StorageInputs.Get(paths, property));
    }

    [Theory]
    [InlineData("unix")]
    [InlineData("windows")]
    public void Unpackaged_Writable_Roots(string style)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable: true);

        Assert.False(paths.IsPackaged);
        Assert.Null(paths.PackageFullName);
        Assert.Equal(AppDataRootKind.PortableNextToExe, paths.DataRootKind);
        Assert.Equal(s.BaseDirectory, paths.AppDirectory);
        Assert.Equal(Path.Combine(s.BaseDirectory, "Data"), paths.DataRoot);
        Assert.Equal(Path.Combine(s.BaseDirectory, "Assets"), paths.AssetsFolder);
        Assert.Equal(Path.Combine(s.BaseDirectory, "bundled-plugins"), paths.BundledPluginsFolder);
        Assert.Equal(Path.Combine(s.SystemTemp, "MermaidDiagramApp"), paths.TempFolder);
        Assert.Null(paths.WebView2UserDataFolder);
    }

    // ---------- Row: unpackaged, not writable (v1.8 %LocalAppData% fallback) ----------

    [Theory]
    [MemberData(nameof(StyleAndLocation))]
    public void Unpackaged_ReadOnly_EveryDataLocation_IsUnderLocalAppData(string style, string property, string name)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable: false);

        Assert.Equal(Path.Combine(Path.Combine(s.LocalAppData, "MermaidDiagramApp"), name), V190StorageInputs.Get(paths, property));
    }

    [Theory]
    [InlineData("unix")]
    [InlineData("windows")]
    public void Unpackaged_ReadOnly_Roots(string style)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable: false);

        Assert.Equal(AppDataRootKind.LocalAppDataFallback, paths.DataRootKind);
        Assert.Equal(Path.Combine(s.LocalAppData, "MermaidDiagramApp"), paths.DataRoot);
        Assert.Equal(Path.Combine(s.BaseDirectory, "Assets"), paths.AssetsFolder);
        Assert.Equal(Path.Combine(s.BaseDirectory, "bundled-plugins"), paths.BundledPluginsFolder);
        Assert.Equal(Path.Combine(s.SystemTemp, "MermaidDiagramApp"), paths.TempFolder);
        Assert.Equal(Path.Combine(paths.DataRoot, "WebView2"), paths.WebView2UserDataFolder);
    }

    // ---------- Row: packaged with LocalState ----------

    [Theory]
    [MemberData(nameof(StyleAndLocation))]
    public void Packaged_EveryDataLocation_IsUnderLocalState(string style, string property, string name)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Packaged(s), writable: true);

        Assert.Equal(Path.Combine(s.LocalState, name), V190StorageInputs.Get(paths, property));
    }

    [Theory]
    [InlineData("unix")]
    [InlineData("windows")]
    public void Packaged_Roots(string style)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Packaged(s), writable: true);

        Assert.True(paths.IsPackaged);
        Assert.Equal(V190StorageInputs.Pfn, paths.PackageFullName);
        Assert.Equal(AppDataRootKind.PackageLocalState, paths.DataRootKind);
        Assert.Equal(s.LocalState, paths.DataRoot);
        Assert.Equal(Path.Combine(s.InstalledPath, "Assets"), paths.AssetsFolder);
        Assert.Equal(Path.Combine(s.InstalledPath, "bundled-plugins"), paths.BundledPluginsFolder);
        Assert.Equal(s.TempState, paths.TempFolder);
        Assert.Equal(s.LocalState, paths.WebView2UserDataFolder);
    }

    [Fact]
    public void Packaged_IsNeverProbed()
    {
        var probe = new V190StorageInputs.FakeProbe(false);
        var paths = AppStoragePaths.Resolve(V190StorageInputs.Packaged(V190StorageInputs.Windows), probe);

        Assert.Empty(probe.Asked);
        Assert.Equal(AppDataRootKind.PackageLocalState, paths.DataRootKind);
    }

    [Fact]
    public void Unpackaged_ProbesExactlyTheV18DataFolder()
    {
        var s = V190StorageInputs.Windows;
        var probe = new V190StorageInputs.FakeProbe(true);
        AppStoragePaths.Resolve(V190StorageInputs.Unpackaged(s), probe);

        Assert.Equal(new[] { Path.Combine(s.BaseDirectory, "Data") }, probe.Asked);
    }

    // ---------- Row: packaged but WinRT folders failed ----------

    [Theory]
    [InlineData("unix", true)]
    [InlineData("unix", false)]
    [InlineData("windows", true)]
    [InlineData("windows", false)]
    public void Packaged_WithoutFolders_FallsThroughToV18Rows(string style, bool writable)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.PackagedWithoutFolders(s), writable);

        Assert.True(paths.IsPackaged);
        Assert.Equal(V190StorageInputs.V18DataRoot(s, writable), paths.DataRoot);
        Assert.Equal(writable ? AppDataRootKind.PortableNextToExe : AppDataRootKind.LocalAppDataFallback, paths.DataRootKind);
        Assert.Equal(Path.Combine(s.BaseDirectory, "Assets"), paths.AssetsFolder);
        Assert.Equal(Path.Combine(s.SystemTemp, "MermaidDiagramApp"), paths.TempFolder);
    }

    [Fact]
    public void Packaged_WithLocalStateButNoTempState_UsesSystemTempSubfolder()
    {
        var s = V190StorageInputs.Windows;
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Packaged(s) with { PackagedTemporaryFolder = null }, writable: true);

        Assert.Equal(s.LocalState, paths.DataRoot);
        Assert.Equal(Path.Combine(s.SystemTemp, "MermaidDiagramApp"), paths.TempFolder);
    }

    [Fact]
    public void Packaged_WithoutInstalledPath_UsesBaseDirectoryForAssets()
    {
        var s = V190StorageInputs.Windows;
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Packaged(s) with { PackagedInstalledPath = "  " }, writable: true);

        Assert.Equal(Path.Combine(s.BaseDirectory, "Assets"), paths.AssetsFolder);
        Assert.Equal(Path.Combine(s.BaseDirectory, "bundled-plugins"), paths.BundledPluginsFolder);
    }

    [Fact]
    public void Unpackaged_IgnoresPackageNameAndPackagedFolders()
    {
        var s = V190StorageInputs.Windows;
        var inputs = V190StorageInputs.Packaged(s) with { IsPackaged = false };
        var paths = V190StorageInputs.Resolve(inputs, writable: true);

        Assert.False(paths.IsPackaged);
        Assert.Null(paths.PackageFullName);
        Assert.Equal(Path.Combine(s.BaseDirectory, "Data"), paths.DataRoot);
        Assert.Equal(Path.Combine(s.BaseDirectory, "Assets"), paths.AssetsFolder);
    }

    [Fact]
    public void Resolve_KeepsInputs()
    {
        var inputs = V190StorageInputs.Unpackaged(V190StorageInputs.Unix);
        Assert.Same(inputs, V190StorageInputs.Resolve(inputs, true).Inputs);
    }

    [Fact]
    public void Resolve_RejectsNullAndEmptyBase()
    {
        Assert.Throws<ArgumentNullException>(() => AppStoragePaths.Resolve(null!, new V190StorageInputs.FakeProbe(true)));
        Assert.Throws<ArgumentNullException>(() => AppStoragePaths.Resolve(V190StorageInputs.Unpackaged(V190StorageInputs.Unix), null!));
        Assert.Throws<ArgumentException>(() => AppStoragePaths.Resolve(V190StorageInputs.Unpackaged(V190StorageInputs.Unix) with { BaseDirectory = " " }, new V190StorageInputs.FakeProbe(true)));
    }

    // ---------- Constants equal the owning v1.8 services ----------

    private static object? Const(Type type, string name) =>
        type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetRawConstantValue();

    public static IEnumerable<object[]> OwnerConstants() => new[]
    {
        new object[] { typeof(SessionService), "FileName", AppStoragePaths.SessionFileName },
        new object[] { typeof(ThemePresetService), "FileName", AppStoragePaths.ThemesFileName },
        new object[] { typeof(SnippetLibraryService), "FileName", AppStoragePaths.SnippetsFileName },
        new object[] { typeof(ProtectedFileAiSecretStore), "DefaultFileName", AppStoragePaths.AiSecretsFileName },
        new object[] { typeof(ProtectedFilePublishSecretStore), "DefaultFileName", AppStoragePaths.PublishSecretsFileName },
        new object[] { typeof(PublishMetadataService), "DefaultFileName", AppStoragePaths.PublishTargetsFileName },
        new object[] { typeof(MermaidVersionResolver), "UserDataFolderName", "Mermaid" },
        new object[] { typeof(RecentFilesService), "RecentFilesFileName", AppStoragePaths.RecentFilesFileName },
        new object[] { typeof(WindowStateManager), "SettingsFileName", AppStoragePaths.WindowStateFileName },
        new object[] { typeof(AiLegacyConfigMigrator), "FileName", AppStoragePaths.AiConfigFileName },
        new object[] { typeof(MermaidDiagramApp.Services.AI.AiConfigStorageService), "FileName", AppStoragePaths.AiConfigFileName },
    };

    [Theory]
    [MemberData(nameof(OwnerConstants))]
    public void FileNameConstants_MatchOwningServices(Type owner, string field, string expected)
    {
        Assert.Equal(expected, Const(owner, field));
    }

    [Fact]
    public void SettingsFileName_MatchesPortableKeyValueStore()
    {
        var source = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Services"), "PortableKeyValueStore.cs"));
        Assert.Contains($"Path.Combine(AppEnvironment.LocalDataPath, \"{AppStoragePaths.SettingsFileName}\")", source);
    }

    [Fact]
    public void LogsFolderName_MatchesLoggingConfigurationDefault()
    {
        Assert.Equal(AppStoragePaths.LogsFolderName, new LoggingConfiguration().LogsFolderName);
    }

    [Theory]
    [InlineData("MermaidDiagramApp.Services.PluginStateStore", AppStoragePaths.PluginStateFileName)]
    [InlineData("MermaidDiagramApp.Services.ProtectedFilePluginSecretStore", AppStoragePaths.PluginSecretsFileName)]
    public void PluginFileNames_MatchPluginServices_WhenPresent(string typeName, string expected)
    {
        var type = typeof(AppStoragePaths).Assembly.GetType(typeName);
        if (type == null) return; // merged later (P1/P2); this pins the names once both exist

        var values = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string) && (f.Name.EndsWith("FileName", StringComparison.Ordinal)))
            .Select(f => (string?)f.GetRawConstantValue())
            .ToList();
        Assert.Contains(expected, values);
    }

    [Fact]
    public void PluginSecretsFileName_IsPluginSecretsDat()
    {
        Assert.Equal("plugin-secrets.dat", AppStoragePaths.PluginSecretsFileName);
    }

    [Fact]
    public void AppStoragePathsSource_DoesNotContainPluginSecretsLiteral()
    {
        // V190 S3: only ProtectedFilePluginSecretStore.cs names the file.
        var source = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Services"), "AppStoragePaths.cs"));
        Assert.DoesNotContain("plugin-secrets.dat", source);
    }

    // ---------- GetDataFile ----------

    [Theory]
    [InlineData("settings.json")]
    [InlineData("plugins-state.json")]
    [InlineData(".hidden")]
    [InlineData("a b.txt")]
    [InlineData("ünïcödé.json")]
    [InlineData("x..y")]
    public void GetDataFile_PlainName_IsUnderDataRoot(string name)
    {
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(V190StorageInputs.Windows), true);

        Assert.Equal(Path.Combine(paths.DataRoot, name), paths.GetDataFile(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b.json")]
    [InlineData(@"a\b.json")]
    [InlineData("/etc/passwd")]
    [InlineData(@"\\server\share\x")]
    [InlineData(@"C:\x.json")]
    [InlineData("c:x.json")]
    [InlineData("file.json:stream")]
    [InlineData("../settings.json")]
    [InlineData(@"..\settings.json")]
    [InlineData("name.")]
    [InlineData("name ")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a|b")]
    [InlineData("a<b>")]
    public void GetDataFile_RejectsAnythingButAPlainName(string name)
    {
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(V190StorageInputs.Unix), true);

        Assert.Throws<ArgumentException>(() => paths.GetDataFile(name));
    }

    [Fact]
    public void GetDataFile_Null_Throws()
    {
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(V190StorageInputs.Unix), true);

        Assert.Throws<ArgumentException>(() => paths.GetDataFile(null!));
    }

    // ---------- EnsureFolder ----------

    [Fact]
    public void EnsureFolder_CreatesNestedFolder_AndReturnsIt()
    {
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(V190StorageInputs.Unix), true);
        var folder = Path.Combine(_root, "a", "b", "c");

        Assert.Equal(folder, paths.EnsureFolder(folder));
        Assert.True(Directory.Exists(folder));
        Assert.Equal(folder, paths.EnsureFolder(folder)); // idempotent
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void EnsureFolder_RejectsEmpty(string? folder)
    {
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(V190StorageInputs.Unix), true);

        Assert.Throws<ArgumentException>(() => paths.EnsureFolder(folder!));
    }

    // ---------- PhysicalStorageProbe ----------

    [Fact]
    public void PhysicalProbe_WritableFolder_True_AndLeavesNoProbeFile()
    {
        var folder = Path.Combine(_root, "Data");

        Assert.True(PhysicalStorageProbe.Instance.CanWrite(folder));
        Assert.True(Directory.Exists(folder));
        Assert.False(File.Exists(Path.Combine(folder, PhysicalStorageProbe.ProbeFileName)));
    }

    [Fact]
    public void PhysicalProbe_FolderBlockedByAFile_False()
    {
        var blocker = Path.Combine(_root, "blocker");
        File.WriteAllText(blocker, "x");

        Assert.False(PhysicalStorageProbe.Instance.CanWrite(Path.Combine(blocker, "Data")));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void PhysicalProbe_Empty_False(string? folder)
    {
        Assert.False(PhysicalStorageProbe.Instance.CanWrite(folder!));
    }

    [Fact]
    public void PhysicalProbe_FileName_IsTheV18Name()
    {
        Assert.Equal(".write-test", PhysicalStorageProbe.ProbeFileName);
    }

    // ---------- Current (xUnit host: unpackaged) ----------

    [Fact]
    public void Current_IsUnpackaged_AndMatchesV18Rules()
    {
        var current = AppStoragePaths.Current;

        Assert.False(current.IsPackaged);
        Assert.Same(current, AppStoragePaths.Current);
        Assert.Equal(AppContext.BaseDirectory, current.AppDirectory);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Assets"), current.AssetsFolder);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "MermaidDiagramApp"), current.TempFolder);
        if (current.DataRootKind == AppDataRootKind.PortableNextToExe)
        {
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Data"), current.DataRoot);
            Assert.Null(current.WebView2UserDataFolder);
        }
        else
        {
            Assert.Equal(AppDataRootKind.LocalAppDataFallback, current.DataRootKind);
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MermaidDiagramApp"), current.DataRoot);
        }
    }

    [Fact]
    public void AppEnvironment_IsAFacadeOverCurrent()
    {
        var current = AppStoragePaths.Current;

        Assert.Equal(current.IsPackaged, AppEnvironment.IsPackaged);
        Assert.Equal(current.AssetsFolder, AppEnvironment.AssetsPath);
        Assert.Equal(current.DataRoot, AppEnvironment.LocalDataPath);
    }

    [Fact]
    public void GatherCurrentInputs_OffWindows_NeverTouchesWinRt()
    {
        var inputs = AppStoragePaths.GatherCurrentInputs();

        Assert.False(inputs.IsPackaged);
        Assert.Null(inputs.PackagedInstalledPath);
        Assert.Null(inputs.PackagedLocalFolder);
        Assert.Null(inputs.PackagedTemporaryFolder);
        Assert.Equal(AppContext.BaseDirectory, inputs.BaseDirectory);
        Assert.Equal(Path.GetTempPath(), inputs.SystemTemp);
    }

    internal static string FindRepoFile(string folder, string fileName)
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, folder, fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new FileNotFoundException($"Could not find {folder}/{fileName}");
    }
}
