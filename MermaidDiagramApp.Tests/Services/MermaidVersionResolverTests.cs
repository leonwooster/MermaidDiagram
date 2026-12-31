using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Mermaid.js path resolution: Data\Mermaid wins when it holds a usable script, otherwise the
/// bundled Assets copy is used.
/// </summary>
public sealed class MermaidVersionResolverTests : IDisposable
{
    private readonly string _root;
    private readonly string _userData;
    private readonly string _bundled;

    public MermaidVersionResolverTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "MermaidResolverTests-" + Guid.NewGuid().ToString("N"));
        _userData = Path.Combine(_root, "Data", "Mermaid");
        _bundled = Path.Combine(_root, "Assets");
        Directory.CreateDirectory(_bundled);
        WriteScript(_bundled, "10.9.0");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Resolve_UserDataPresent_UsesUserData()
    {
        WriteScript(_userData, "11.4.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        Assert.Equal(MermaidScriptSource.UserData, location.Source);
        Assert.True(location.IsUserData);
        Assert.Equal(_userData, location.Directory);
        Assert.Equal(Path.Combine(_userData, "mermaid.min.js"), location.ScriptPath);
        Assert.Equal("11.4.0", location.Version);
        Assert.Equal(@"Data\Mermaid", location.SourceName);
    }

    [Fact]
    public void Resolve_UserDataFolderMissing_FallsBackToBundled()
    {
        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "10.9.0");
    }

    [Fact]
    public void Resolve_UserDataFolderWithoutScript_FallsBackToBundled()
    {
        // e.g. only a stray version file left behind
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "mermaid-version.txt"), "11.4.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "10.9.0");
    }

    [Fact]
    public void Resolve_EmptyUserDataScript_FallsBackToBundled()
    {
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "mermaid.min.js"), string.Empty);
        File.WriteAllText(Path.Combine(_userData, "mermaid-version.txt"), "11.4.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "10.9.0");
    }

    [Fact]
    public void Resolve_TruncatedUserDataScript_FallsBackToBundled()
    {
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "mermaid.min.js"), "/* partial */");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "10.9.0");
    }

    [Fact]
    public void Resolve_UserDataOlderThanBundled_UsesBundled()
    {
        // The app was upgraded with a newer bundled Mermaid than the earlier download
        WriteScript(_userData, "10.2.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "10.9.0");
    }

    [Fact]
    public void Resolve_UserDataWithoutVersionFile_StillUsesUserDataWithUnknownVersion()
    {
        WriteScript(_userData, version: null);

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        Assert.Equal(MermaidScriptSource.UserData, location.Source);
        Assert.Null(location.Version);
        Assert.Equal("unknown", location.DisplayVersion);
    }

    [Fact]
    public void Resolve_EmptyVersionFiles_ReportNullVersion()
    {
        File.WriteAllText(Path.Combine(_bundled, "mermaid-version.txt"), "   \r\n");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, expectedVersion: null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_NoUserDataDirectory_UsesBundled(string? userData)
    {
        var location = MermaidVersionResolver.Resolve(userData, _bundled);

        AssertBundled(location, "10.9.0");
    }

    [Fact]
    public void Resolve_VersionIsTrimmed()
    {
        WriteScript(_userData, "  11.12.1\n");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        Assert.Equal("11.12.1", location.Version);
    }

    [Fact]
    public void GetUserDataDirectory_AppendsMermaidFolder()
    {
        var path = MermaidVersionResolver.GetUserDataDirectory(Path.Combine(_root, "Data"));

        Assert.Equal(Path.Combine(_root, "Data", "Mermaid"), path);
    }

    [Theory]
    [InlineData("11.4.0", 11, 4, 0)]
    [InlineData("v11.4", 11, 4, -1)]
    [InlineData("11", 11, 0, -1)]
    [InlineData("11.0.0-rc.1", 11, 0, 0)]
    [InlineData(" 10.9.0 ", 10, 9, 0)]
    public void TryParseVersion_AcceptsCommonFormats(string text, int major, int minor, int build)
    {
        Assert.True(MermaidVersionResolver.TryParseVersion(text, out var version));
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(build, version.Build);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1.x")]
    public void TryParseVersion_RejectsGarbage(string? text)
    {
        Assert.False(MermaidVersionResolver.TryParseVersion(text, out _));
    }

    [Fact]
    public void BuildRendererQuery_Bundled_IsEmpty()
    {
        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        Assert.Equal(string.Empty, MermaidVersionResolver.BuildRendererQuery(location));
    }

    [Fact]
    public void BuildRendererQuery_UserData_PointsAtMappedHostWithCacheBuster()
    {
        WriteScript(_userData, "11.4.0");
        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        var query = MermaidVersionResolver.BuildRendererQuery(location);

        var parameters = ParseQuery(query);
        Assert.Equal("https://mermaid-data.local/mermaid.min.js?v=11.4.0", parameters["mermaidDataUrl"]);
        Assert.Equal("11.4.0", parameters["mermaidDataVersion"]);
    }

    [Fact]
    public void BuildRendererQuery_UserDataWithoutVersion_OmitsVersion()
    {
        WriteScript(_userData, version: null);
        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        var parameters = ParseQuery(MermaidVersionResolver.BuildRendererQuery(location));

        Assert.Equal("https://mermaid-data.local/mermaid.min.js", parameters["mermaidDataUrl"]);
        Assert.False(parameters.ContainsKey("mermaidDataVersion"));
    }

    [Fact]
    public void BuildRendererQuery_EscapesUnusualVersionText()
    {
        var location = new MermaidScriptLocation(MermaidScriptSource.UserData, _userData, Path.Combine(_userData, "mermaid.min.js"), "11.0.0 rc&1");

        var parameters = ParseQuery(MermaidVersionResolver.BuildRendererQuery(location));

        Assert.Equal("11.0.0 rc&1", parameters["mermaidDataVersion"]);
        Assert.Equal("https://mermaid-data.local/mermaid.min.js?v=11.0.0%20rc%261", parameters["mermaidDataUrl"]);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        Assert.StartsWith("?", query);
        return query.Substring(1)
            .Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(kv => Uri.UnescapeDataString(kv[0]), kv => Uri.UnescapeDataString(kv[1]));
    }

    private void AssertBundled(MermaidScriptLocation location, string? expectedVersion)
    {
        Assert.Equal(MermaidScriptSource.Bundled, location.Source);
        Assert.False(location.IsUserData);
        Assert.Equal(_bundled, location.Directory);
        Assert.Equal(Path.Combine(_bundled, "mermaid.min.js"), location.ScriptPath);
        Assert.Equal(expectedVersion, location.Version);
    }

    private static void WriteScript(string directory, string? version)
    {
        Directory.CreateDirectory(directory);
        // Large enough to count as a real script (the resolver rejects truncated downloads)
        File.WriteAllText(Path.Combine(directory, "mermaid.min.js"), "/* mermaid */" + new string(' ', 4096));
        if (version != null)
        {
            File.WriteAllText(Path.Combine(directory, "mermaid-version.txt"), version);
        }
    }
}
