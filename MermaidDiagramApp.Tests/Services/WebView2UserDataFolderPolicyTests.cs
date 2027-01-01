using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// WebView2 user data folder policy (spec §6.1.2/§6.1.3, C4): unpackaged working installs keep the
/// WebView2 default (null → <c>&lt;exe&gt;.WebView2</c>, cookies/cache survive the upgrade); a
/// read-only install gets <c>&lt;DataRoot&gt;\WebView2</c>; packaged uses <c>LocalState</c>
/// (WebView2 creates <c>EBWebView</c> inside it).
/// </summary>
public class WebView2UserDataFolderPolicyTests
{
    [Theory]
    [InlineData("unix")]
    [InlineData("windows")]
    public void Unpackaged_Writable_IsNull_TheV18Default(string style)
    {
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(V190StorageInputs.Get(style)), writable: true);

        Assert.Null(paths.WebView2UserDataFolder);
    }

    [Theory]
    [InlineData("unix")]
    [InlineData("windows")]
    public void Unpackaged_ReadOnly_IsWebView2UnderLocalAppDataFallback(string style)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable: false);

        Assert.Equal(Path.Combine(Path.Combine(s.LocalAppData, "MermaidDiagramApp"), "WebView2"), paths.WebView2UserDataFolder);
    }

    [Theory]
    [InlineData("unix")]
    [InlineData("windows")]
    public void Packaged_IsLocalState(string style)
    {
        var s = V190StorageInputs.Get(style);
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Packaged(s), writable: true);

        Assert.Equal(s.LocalState, paths.WebView2UserDataFolder);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Packaged_WithoutFolders_FollowsTheUnpackagedRows(bool writable)
    {
        var s = V190StorageInputs.Windows;
        var packaged = V190StorageInputs.Resolve(V190StorageInputs.PackagedWithoutFolders(s), writable);
        var unpackaged = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable);

        Assert.Equal(unpackaged.WebView2UserDataFolder, packaged.WebView2UserDataFolder);
    }

    [Fact]
    public void ReadOnlyFallback_IsNeverInsideTheInstallFolder()
    {
        var s = V190StorageInputs.Windows;
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(s), writable: false);

        Assert.DoesNotContain(s.BaseDirectory, paths.WebView2UserDataFolder!, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(paths.DataRoot, paths.WebView2UserDataFolder!, StringComparison.Ordinal);
    }

    [Fact]
    public void WebView2Folder_IsSeparateFromDataFilesInFallback()
    {
        var paths = V190StorageInputs.Resolve(V190StorageInputs.Unpackaged(V190StorageInputs.Unix), writable: false);

        Assert.NotEqual(paths.DataRoot, paths.WebView2UserDataFolder);
        Assert.NotEqual(paths.LogsFolder, paths.WebView2UserDataFolder);
        Assert.NotEqual(paths.PluginsFolder, paths.WebView2UserDataFolder);
    }

    [Fact]
    public void FolderName_IsWebView2()
    {
        Assert.Equal("WebView2", AppStoragePaths.WebView2FolderName);
    }

    [Fact]
    public void Current_InTheTestHost_FollowsItsDataRootKind()
    {
        var current = AppStoragePaths.Current;

        switch (current.DataRootKind)
        {
            case AppDataRootKind.PortableNextToExe:
                Assert.Null(current.WebView2UserDataFolder);
                break;
            case AppDataRootKind.LocalAppDataFallback:
                Assert.Equal(Path.Combine(current.DataRoot, "WebView2"), current.WebView2UserDataFolder);
                break;
            default:
                Assert.Fail("the xUnit host is never packaged");
                break;
        }
    }

    [Theory]
    [InlineData("MermaidDiagramApp", "MainWindow.WebView.cs")]
    [InlineData("MermaidDiagramApp", "MainWindow.ThemeStudio.cs")]
    [InlineData("MermaidDiagramApp/Views", "ZoomPanel.xaml.cs")]
    [InlineData("MermaidDiagramApp/Services/Export", "OffscreenWebView2Renderer.cs")]
    public void ExistingCallSites_UseTheFactory(string folder, string file)
    {
        // v1.9 Pass 2: every call site goes through WebView2EnvironmentFactory.CreateAsync(),
        // which passes WebView2UserDataFolder (null = default) to CreateWithOptionsAsync.
        var relative = Path.Combine(folder.Split('/'));
        var code = File.ReadAllText(AppStoragePathsTests.FindRepoFile(relative, file));
        Assert.Contains("WebView2EnvironmentFactory.CreateAsync()", code, StringComparison.Ordinal);
        Assert.DoesNotContain("CoreWebView2Environment.CreateAsync(", code, StringComparison.Ordinal);
    }
}
