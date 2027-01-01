using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// G3 cross-platform path rules for the v1.9 storage helpers: Unix roots, Windows roots (Windows-only
/// assertions guarded), mixed and trailing separators, <c>\\?\</c> and UNC names rejected where a
/// plain name is required, and containment of the plugin folders with the platform comparison.
/// </summary>
public sealed class PathNormalizationV190Tests : IDisposable
{
    private static readonly StringComparison PlatformComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mdd-pathnorm-" + Guid.NewGuid().ToString("N")));

    public PathNormalizationV190Tests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private AppStoragePaths RealPaths(string baseDirectory) =>
        AppStoragePaths.Resolve(
            new AppStorageInputs(false, null, baseDirectory, null, null, null, Path.Combine(_root, "local"), Path.Combine(_root, "tmp")),
            new V190StorageInputs.FakeProbe(true));

    [Theory]
    [InlineData("PluginsFolder")]
    [InlineData("PluginDataFolder")]
    [InlineData("PluginStateFile")]
    [InlineData("PluginSecretsFile")]
    [InlineData("LogsFolder")]
    [InlineData("MermaidUpdateFolder")]
    [InlineData("SettingsFile")]
    public void DataLocations_AreContainedInDataRoot(string property)
    {
        var paths = RealPaths(_root);

        Assert.True(CrossFileLinkResolverService.IsInsideRoot(V190StorageInputs.Get(paths, property)!, paths.DataRoot, PlatformComparison));
    }

    [Fact]
    public void TrailingSeparator_OnBaseDirectory_NormalizesToTheSameFullPaths()
    {
        var withSlash = RealPaths(_root + Path.DirectorySeparatorChar);
        var without = RealPaths(_root);

        Assert.Equal(Path.GetFullPath(without.DataRoot), Path.GetFullPath(withSlash.DataRoot));
        Assert.Equal(Path.GetFullPath(without.PluginsFolder), Path.GetFullPath(withSlash.PluginsFolder));
    }

    [Fact]
    public void AltSeparator_OnBaseDirectory_NormalizesToTheSameFullPaths()
    {
        var alt = RealPaths(_root.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.AltDirectorySeparatorChar);

        Assert.Equal(Path.GetFullPath(RealPaths(_root).PluginDataFolder), Path.GetFullPath(alt.PluginDataFolder));
    }

    [Theory]
    [InlineData(@"C:/data\app/")]
    [InlineData(@"C:\data/app\")]
    [InlineData("/data\\app/")]
    public void MixedSeparators_AreCombinedExactlyLikeV18(string baseDirectory)
    {
        var paths = V190StorageInputs.Resolve(new AppStorageInputs(false, null, baseDirectory, null, null, null, "/l", "/t"), writable: true);

        Assert.Equal(Path.Combine(baseDirectory, "Data"), paths.DataRoot);
        Assert.Equal(Path.Combine(Path.Combine(baseDirectory, "Data"), "session.json"), paths.SessionFile);
    }

    [Fact]
    public void SiblingWithSamePrefix_IsNotInsidePluginsFolder()
    {
        var paths = RealPaths(_root);

        Assert.False(CrossFileLinkResolverService.IsInsideRoot(paths.PluginsFolder + "-evil", paths.PluginsFolder, PlatformComparison));
        Assert.False(CrossFileLinkResolverService.IsInsideRoot(paths.PluginDataFolder, paths.PluginsFolder, PlatformComparison));
    }

    [Theory]
    [InlineData("x/../../settings.json")]
    [InlineData("x/../..")]
    [InlineData("../plugin-data/x")]
    public void DotDotTraversal_FromPluginsFolder_EscapesContainment(string relative)
    {
        var paths = RealPaths(_root);
        var candidate = Path.Combine(paths.PluginsFolder, relative.Replace('/', Path.DirectorySeparatorChar));

        Assert.False(CrossFileLinkResolverService.IsInsideRoot(candidate, paths.PluginsFolder, PlatformComparison));
    }

    [Fact]
    public void PluginFolder_WithBackslashOrSlashSpelling_IsInside()
    {
        var paths = RealPaths(_root);
        var viaAlt = paths.PluginsFolder + Path.AltDirectorySeparatorChar + "acme.tool";

        Assert.True(CrossFileLinkResolverService.IsInsideRoot(viaAlt, paths.PluginsFolder, PlatformComparison));
    }

    [Theory]
    [InlineData(@"\\?\C:\data\plugins\x")]
    [InlineData(@"\\?\UNC\server\share\x")]
    [InlineData(@"\\server\share\plugins")]
    [InlineData("//server/share/plugins")]
    [InlineData(@"C:\data\plugins\x")]
    [InlineData("/data/plugins/x")]
    [InlineData("data/plugins")]
    [InlineData(@"data\plugins")]
    public void PlainFileName_RejectsEveryPathForm(string value)
    {
        Assert.False(AppStoragePaths.IsPlainFileName(value));
    }

    [Theory]
    [InlineData("x")]
    [InlineData("plugins-state.json")]
    [InlineData("storage.json")]
    public void PlainFileName_AcceptsSingleSegments(string value)
    {
        Assert.True(AppStoragePaths.IsPlainFileName(value));
    }

    [Fact]
    public void WindowsRoots_CompareCaseInsensitively_OnWindowsOnly()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Ordinal elsewhere: case differences are different folders.
            Assert.False(CrossFileLinkResolverService.IsInsideRoot("/DATA/plugins/x", "/data/plugins", PlatformComparison));
            return;
        }

        Assert.True(CrossFileLinkResolverService.IsInsideRoot(@"C:\DATA\Plugins\x", @"c:\data\plugins", PlatformComparison));
    }

    [Fact]
    public void ExportTempSubfolder_IsInsideTempFolder()
    {
        var paths = RealPaths(_root);
        var export = Path.Combine(paths.TempFolder, "export-" + Guid.NewGuid().ToString("N"));

        Assert.True(CrossFileLinkResolverService.IsInsideRoot(export, paths.TempFolder, PlatformComparison));
        Assert.Equal("MermaidDiagramApp", Path.GetFileName(paths.TempFolder));
    }

    [Theory]
    [InlineData(@"C:\work\board.drawio.svg")]
    [InlineData("/home/leon/board.drawio.svg")]
    [InlineData(@"C:/work\board.drawio.svg")]
    [InlineData(@"\\server\share\board.drawio.svg")]
    public void DrawioSuffix_IsDetected_InEveryPathStyle(string path)
    {
        Assert.True(CommandLineFileArguments.IsDrawioFile(path));
        Assert.True(CommandLineFileArguments.IsSupportedFile(path));
    }

    [Fact]
    public void GetDataFile_ResultIsContainedInDataRoot()
    {
        var paths = RealPaths(_root);

        Assert.True(CrossFileLinkResolverService.IsInsideRoot(paths.GetDataFile("x.json"), paths.DataRoot, PlatformComparison));
        Assert.Throws<ArgumentException>(() => paths.GetDataFile(@"..\x.json"));
        Assert.Throws<ArgumentException>(() => paths.GetDataFile("../x.json"));
    }
}
