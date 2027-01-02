using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Source scan of the write-location inventory (spec §6.1.4, C4/C6/C7): every writable location comes
/// from <c>AppStoragePaths</c>, so the Store edition never writes through a path MSIX would redirect.
/// Scans <c>MermaidDiagramApp/**/*.cs</c> (not tests, not obj/bin); <c>//</c> comment lines are ignored.
/// </summary>
public class WriteLocationInventoryTests
{
    private static readonly Lazy<IReadOnlyList<(string Name, string Code)>> _sources = new(LoadSources);

    private static IReadOnlyList<(string Name, string Code)> Sources => _sources.Value;

    private static string AppFolder =>
        Path.GetDirectoryName(AppStoragePathsTests.FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"))!;

    private static IReadOnlyList<(string Name, string Code)> LoadSources()
    {
        var root = AppFolder;
        var list = new List<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal))
            {
                continue;
            }

            var code = string.Join("\n", File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            list.Add((Path.GetFileName(file), code));
        }

        return list;
    }

    private static string[] FilesMatching(Regex pattern) =>
        Sources.Where(s => pattern.IsMatch(s.Code)).Select(s => s.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static void AssertOnlyIn(Regex pattern, params string[] allowed)
    {
        var offenders = FilesMatching(pattern).Except(allowed, StringComparer.Ordinal).ToArray();
        Assert.True(offenders.Length == 0, $"{pattern} found outside the allowlist in: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Scan_SeesTheWholeApp()
    {
        Assert.True(Sources.Count > 200, $"only {Sources.Count} files scanned");
        Assert.Contains(Sources, s => s.Name == "AppStoragePaths.cs");
    }

    [Fact]
    public void GetTempPath_OnlyInAppStoragePaths()
    {
        // v2.1: the standalone CLI (Engine/Cli, never hosted by the app) can't link AppStoragePaths (C1)
        AssertOnlyIn(new Regex(@"Path\.GetTempPath\("), "AppStoragePaths.cs", "CliEnvironment.cs");
    }

    [Fact]
    public void UserSpecialFolders_OnlyInTheAllowlist()
    {
        AssertOnlyIn(new Regex(@"SpecialFolder\.(LocalApplicationData|ApplicationData|MyDocuments)\b"),
            "AppStoragePaths.cs", "LocalIconPackLoaderService.cs", "MainWindow.PptxExport.cs", "DrawioDesktopLocator.cs");
    }

    [Fact]
    public void ApplicationDataCurrent_OnlyInTheSeamAndTheTwoLocalSettingsServices()
    {
        // C7: ShortcutPreferencesService / MarkdownStyleSettingsService keep LocalSettings when packaged.
        AssertOnlyIn(new Regex(@"ApplicationData\.Current\b"),
            "WinRtPackagedFolders.cs", "ShortcutPreferencesService.cs", "MarkdownStyleSettingsService.cs");
    }

    [Fact]
    public void WebView2Environments_OnlyFromTheFactory()
    {
        // v1.9 Pass 2: the four v1.8 call sites use WebView2EnvironmentFactory.CreateAsync().
        AssertOnlyIn(new Regex(@"CoreWebView2Environment\.(CreateAsync|CreateWithOptionsAsync)\("),
            "WebView2EnvironmentFactory.cs");
    }

    [Fact]
    public void WriteProbe_OnlyInAppStoragePaths()
    {
        AssertOnlyIn(new Regex(@"""\.write-test"""), "AppStoragePaths.cs");
    }

    [Theory]
    [InlineData("OffscreenWebView2Renderer.cs")]
    [InlineData("MarkdownToWordExportService.cs")]
    [InlineData("MarkdownToWordViewModel.cs")]
    public void ExportTempFiles_UseTheTempFolder(string file)
    {
        var code = Sources.Single(s => s.Name == file).Code;

        Assert.Contains("AppStoragePaths.Current.TempFolder", code);
    }

    [Fact]
    public void LoggingFallback_UsesLogsFolder()
    {
        var code = Sources.Single(s => s.Name == "LoggingService.cs").Code;

        Assert.Contains("AppStoragePaths.Current.LogsFolder", code);
        Assert.DoesNotContain("SpecialFolder", code);
    }

    [Fact]
    public void AppEnvironment_IsAFacade_WithoutWinRt()
    {
        var code = Sources.Single(s => s.Name == "AppEnvironment.cs").Code;

        Assert.Contains("AppStoragePaths.Current.DataRoot", code);
        Assert.Contains("AppStoragePaths.Current.AssetsFolder", code);
        Assert.Contains("AppStoragePaths.Current.IsPackaged", code);
        Assert.DoesNotContain("Windows.", code);
        Assert.DoesNotContain("Package.Current", code);
    }

    [Theory]
    [InlineData("AppStoragePaths.cs")]
    [InlineData("PackageIdentity.cs")]
    [InlineData("DistributionPolicy.cs")]
    [InlineData("PluginTierPolicy.cs")]
    [InlineData("AppEnvironment.cs")]
    public void P4Services_HaveNoWinRt(string file)
    {
        // G10: WinRtPackagedFolders.cs is the only storage seam.
        var code = Sources.Single(s => s.Name == file).Code;

        Assert.DoesNotMatch(new Regex(@"\b(Windows\.Storage|Windows\.ApplicationModel|Microsoft\.UI|Microsoft\.Web\.WebView2)\b"), code);
    }

    [Fact]
    public void PackageIdentity_UsesPInvoke_NotWinRt()
    {
        var code = Sources.Single(s => s.Name == "PackageIdentity.cs").Code;

        Assert.Contains("GetCurrentPackageFullName", code);
        Assert.Contains("DllImport(\"kernel32.dll\"", code);
    }

    [Fact]
    public void WinRtPackagedFolders_IsOnlyUsedByAppStoragePaths()
    {
        AssertOnlyIn(new Regex(@"WinRtPackagedFolders\.TryGet\("), "AppStoragePaths.cs");
    }

    [Fact]
    public void P4Services_UseSystemMath()
    {
        foreach (var file in new[] { "AppStoragePaths.cs", "PackageIdentity.cs", "DistributionPolicy.cs", "PluginTierPolicy.cs", "WinRtPackagedFolders.cs", "AppEnvironment.cs" })
        {
            Assert.DoesNotMatch(new Regex(@"[^.\w]Math\."), Sources.Single(s => s.Name == file).Code);
        }
    }
}
