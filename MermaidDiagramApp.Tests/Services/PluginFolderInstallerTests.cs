using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class PluginFolderInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-v190-folder-" + Guid.NewGuid().ToString("N"));
    private readonly string _source;
    private readonly string _plugins;
    private readonly string _bundled;
    private readonly string _staging;

    public PluginFolderInstallerTests()
    {
        _source = Path.Combine(_root, "src", "my-plugin");
        _plugins = Path.Combine(_root, "data", "plugins");
        _bundled = Path.Combine(_root, "app", "bundled-plugins");
        _staging = Path.Combine(_plugins, ".staging", "s1");
        Directory.CreateDirectory(_source);
        Directory.CreateDirectory(_plugins);
        Directory.CreateDirectory(_bundled);
        Write("plugin.json", "{}");
        Write("main.js", "code");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private void Write(string relative, string text = "x", string? root = null)
    {
        var path = Path.Combine(new[] { root ?? _source }.Concat(relative.Split('/')).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private PluginFolderCopyResult Copy(PluginFolderLimits? limits = null, string? source = null) =>
        new PluginFolderInstaller(limits).Copy(source ?? _source, _staging, _plugins, _bundled);

    private string Staged(string relative) => Path.Combine(new[] { _staging }.Concat(relative.Split('/')).ToArray());

    private bool StagingIsEmpty() => !Directory.Exists(_staging) || !Directory.EnumerateFileSystemEntries(_staging).Any();

    [Fact]
    public void Copies_FilesAndSubfolders()
    {
        Write("lib/util.js", "u");
        Write("assets/icons/a.svg", "<svg/>");
        var result = Copy();
        Assert.True(result.Success, result.FirstError?.Message);
        Assert.Equal(4, result.FileCount);
        Assert.Equal("u", File.ReadAllText(Staged("lib/util.js")));
        Assert.Equal("<svg/>", File.ReadAllText(Staged("assets/icons/a.svg")));
        Assert.Equal(_staging, result.PluginRoot);
    }

    [Fact]
    public void Copies_NeverMoves_SourceIsUntouched()
    {
        var result = Copy();
        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(_source, "main.js")));
        Assert.True(File.Exists(Staged("main.js")));
    }

    [Fact]
    public void EmptySubfolders_AreCreated()
    {
        Directory.CreateDirectory(Path.Combine(_source, "empty"));
        Assert.True(Copy().Success);
        Assert.True(Directory.Exists(Staged("empty")));
    }

    [Fact]
    public void TotalBytes_AreReported()
    {
        var result = Copy();
        Assert.Equal(2 + 4, result.TotalBytes);
    }

    [Fact]
    public void MissingManifest_IsNoManifest()
    {
        File.Delete(Path.Combine(_source, "plugin.json"));
        Assert.Equal(PluginInstallCodes.NoManifest, Copy().FirstError!.Code);
    }

    [Fact]
    public void ManifestInSubfolderOnly_IsNoManifest()
    {
        File.Delete(Path.Combine(_source, "plugin.json"));
        Write("inner/plugin.json", "{}");
        Assert.Equal(PluginInstallCodes.NoManifest, Copy().FirstError!.Code);
    }

    [Fact]
    public void MissingSource_IsInvalid()
    {
        Assert.Equal(PluginInstallCodes.FolderInvalid, Copy(source: Path.Combine(_root, "nope")).FirstError!.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankSource_IsInvalid(string source)
    {
        Assert.Equal(PluginInstallCodes.FolderInvalid, new PluginFolderInstaller().Copy(source, _staging, _plugins, _bundled).FirstError!.Code);
    }

    [Theory]
    [InlineData(@"\\server\share\plugin")]
    [InlineData("//server/share/plugin")]
    [InlineData(@"\\?\C:\plugin")]
    public void UncOrDevicePath_IsRefused(string source)
    {
        var result = new PluginFolderInstaller().Copy(source, _staging, _plugins, _bundled);
        Assert.Equal(PluginInstallCodes.FolderInvalid, result.FirstError!.Code);
    }

    [Fact]
    public void SourceInsidePluginsFolder_IsRefused()
    {
        var inside = Path.Combine(_plugins, "someone");
        Directory.CreateDirectory(inside);
        Write("plugin.json", "{}", inside);
        Assert.Equal(PluginInstallCodes.FolderInvalid, Copy(source: inside).FirstError!.Code);
    }

    [Fact]
    public void SourceEqualToPluginsFolder_IsRefused()
    {
        Write("plugin.json", "{}", _plugins);
        Assert.Equal(PluginInstallCodes.FolderInvalid, Copy(source: _plugins).FirstError!.Code);
    }

    [Fact]
    public void SourceInsideBundledFolder_IsRefused()
    {
        var inside = Path.Combine(_bundled, "drawio-interop");
        Directory.CreateDirectory(inside);
        Write("plugin.json", "{}", inside);
        Assert.Equal(PluginInstallCodes.FolderInvalid, Copy(source: inside).FirstError!.Code);
    }

    [Fact]
    public void SourceContainingPluginsFolder_IsRefused()
    {
        var data = Path.Combine(_root, "data");
        Write("plugin.json", "{}", data);
        Assert.Equal(PluginInstallCodes.FolderInvalid, Copy(source: data).FirstError!.Code);
    }

    [Fact]
    public void SourceWithTrailingSeparator_Works()
    {
        var result = Copy(source: _source + Path.DirectorySeparatorChar);
        Assert.True(result.Success, result.FirstError?.Message);
    }

    [Fact]
    public void SkipsGitAndDotFolders_Silently()
    {
        Write(".git/config", "secret");
        Write(".vscode/settings.json");
        Write(".DS_Store");
        var result = Copy();
        Assert.True(result.Success);
        Assert.False(Directory.Exists(Staged(".git")));
        Assert.False(File.Exists(Staged(".DS_Store")));
        Assert.Contains(".git", result.Skipped);
        Assert.DoesNotContain(result.Issues, i => i.Message.Contains(".git"));
    }

    [Fact]
    public void SkipsNodeModules_WithWarning()
    {
        Write("node_modules/left-pad/index.js");
        var result = Copy();
        Assert.True(result.Success);
        Assert.False(Directory.Exists(Staged("node_modules")));
        var warning = Assert.Single(result.Issues);
        Assert.True(warning.IsWarning);
        Assert.Equal(PluginInstallCodes.SkippedWarning, warning.Code);
    }

    [Fact]
    public void SkipsReparsePoints_FileSymlink()
    {
        var outside = Path.Combine(_root, "outside.txt");
        File.WriteAllText(outside, "secret");
        try
        {
            File.CreateSymbolicLink(Path.Combine(_source, "link.txt"), outside);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            return; // symlink creation needs Developer Mode / admin on Windows
        }
        var result = Copy();
        Assert.True(result.Success);
        Assert.False(File.Exists(Staged("link.txt")));
        Assert.Contains(result.Issues, i => i.IsWarning && i.Message.Contains("link.txt"));
    }

    [Fact]
    public void SkipsReparsePoints_DirectorySymlink_NeverFollowed()
    {
        var outside = Path.Combine(_root, "outside-dir");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_source, "linked"), outside);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            return;
        }
        var result = Copy();
        Assert.True(result.Success);
        Assert.False(Directory.Exists(Staged("linked")));
    }

    [Fact]
    public void SourceFolderThatIsALink_IsRefused()
    {
        var link = Path.Combine(_root, "src", "linked-plugin");
        try
        {
            Directory.CreateSymbolicLink(link, _source);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            return;
        }
        Assert.Equal(PluginInstallCodes.FolderInvalid, Copy(source: link).FirstError!.Code);
    }

    [Fact]
    public void ManifestThatIsALink_IsNoManifest()
    {
        var real = Path.Combine(_root, "real.json");
        File.WriteAllText(real, "{}");
        File.Delete(Path.Combine(_source, "plugin.json"));
        try
        {
            File.CreateSymbolicLink(Path.Combine(_source, "plugin.json"), real);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            return;
        }
        Assert.Equal(PluginInstallCodes.NoManifest, Copy().FirstError!.Code);
    }

    [Fact]
    public void TooManyFiles_IsTooLarge_AndNothingWritten()
    {
        for (var i = 0; i < 5; i++) Write($"f{i}.js");
        var result = Copy(new PluginFolderLimits(MaxFiles: 4));
        Assert.Equal(PluginInstallCodes.TooLarge, result.FirstError!.Code);
        Assert.True(StagingIsEmpty());
    }

    [Fact]
    public void TooManyBytes_IsTooLarge()
    {
        Write("big.bin", new string('x', 200));
        Assert.Equal(PluginInstallCodes.TooLarge, Copy(new PluginFolderLimits(MaxTotalBytes: 100)).FirstError!.Code);
    }

    [Fact]
    public void TooDeep_IsTooLarge()
    {
        Write(string.Join("/", Enumerable.Repeat("d", 4)) + "/f.js");
        Assert.Equal(PluginInstallCodes.TooLarge, Copy(new PluginFolderLimits(MaxDepth: 3)).FirstError!.Code);
    }

    [Fact]
    public void DepthAtLimit_IsAccepted()
    {
        Write("a/b/f.js");
        Assert.True(Copy(new PluginFolderLimits(MaxDepth: 3)).Success);
    }

    [Fact]
    public void DeviceNameInFolder_IsRefused_OnLinux()
    {
        if (OperatingSystem.IsWindows()) return; // Windows can't create the file in the first place
        Write("lib/con.js");
        Assert.Equal(PluginInstallCodes.FolderInvalid, Copy().FirstError!.Code);
    }

    [Fact]
    public void CaseDuplicateNames_AreRefused_OnCaseSensitiveFileSystems()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return;
        Write("Main.js", "other");
        Assert.Equal(PluginInstallCodes.FolderInvalid, Copy().FirstError!.Code);
    }

    [Fact]
    public void NonEmptyStaging_IsRefused()
    {
        Directory.CreateDirectory(_staging);
        File.WriteAllText(Path.Combine(_staging, "keep"), "k");
        Assert.False(Copy().Success);
        Assert.True(File.Exists(Path.Combine(_staging, "keep")));
    }

    [Fact]
    public void StagingInsideSource_IsRefused()
    {
        var result = new PluginFolderInstaller().Copy(_source, Path.Combine(_source, "stage"), _plugins, _bundled);
        Assert.Equal(PluginInstallCodes.FolderInvalid, result.FirstError!.Code);
    }

    [Fact]
    public void Cancellation_IsReported()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = new PluginFolderInstaller().Copy(_source, _staging, _plugins, _bundled, cts.Token);
        Assert.Equal(PluginInstallCodes.Cancelled, result.FirstError!.Code);
        Assert.True(StagingIsEmpty());
    }

    [Fact]
    public void NullGuardFolders_AreAllowed()
    {
        var result = new PluginFolderInstaller().Copy(_source, _staging, null, null);
        Assert.True(result.Success, result.FirstError?.Message);
    }
}
