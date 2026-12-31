using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Mermaid.js path resolution: the newer (by SemVer) of a usable Data\Mermaid script and the
/// bundled Assets copy (13.0.0) is used; Data\Mermaid wins ties and unknown versions.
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
        WriteScript(_bundled, "13.0.0");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Resolve_UserDataPresent_UsesUserData()
    {
        WriteScript(_userData, "13.1.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        Assert.Equal(MermaidScriptSource.UserData, location.Source);
        Assert.True(location.IsUserData);
        Assert.Equal(_userData, location.Directory);
        Assert.Equal(Path.Combine(_userData, "mermaid.min.js"), location.ScriptPath);
        Assert.Equal("13.1.0", location.Version);
        Assert.Equal(@"Data\Mermaid", location.SourceName);
    }

    [Fact]
    public void Resolve_UserDataFolderMissing_FallsBackToBundled()
    {
        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "13.0.0");
    }

    [Fact]
    public void Resolve_UserDataFolderWithoutScript_FallsBackToBundled()
    {
        // e.g. only a stray version file left behind
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "mermaid-version.txt"), "14.0.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "13.0.0");
    }

    [Fact]
    public void Resolve_EmptyUserDataScript_FallsBackToBundled()
    {
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "mermaid.min.js"), string.Empty);
        File.WriteAllText(Path.Combine(_userData, "mermaid-version.txt"), "14.0.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "13.0.0");
    }

    [Fact]
    public void Resolve_TruncatedUserDataScript_FallsBackToBundled()
    {
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "mermaid.min.js"), "/* partial */");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "13.0.0");
    }

    [Fact]
    public void Resolve_UserDataOlderThanBundled_UsesBundled()
    {
        // The app was upgraded with a newer bundled Mermaid than the earlier download
        WriteScript(_userData, "12.1.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "13.0.0");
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

        AssertBundled(location, "13.0.0");
    }

    [Fact]
    public void Resolve_VersionIsTrimmed()
    {
        WriteScript(_userData, "  13.12.1\n");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        Assert.Equal("13.12.1", location.Version);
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
        WriteScript(_userData, "13.1.0");
        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        var query = MermaidVersionResolver.BuildRendererQuery(location);

        var parameters = ParseQuery(query);
        Assert.Equal("https://mermaid-data.local/mermaid.min.js?v=13.1.0", parameters["mermaidDataUrl"]);
        Assert.Equal("13.1.0", parameters["mermaidDataVersion"]);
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

    [Fact]
    public void Resolve_Bundled13_ResolvesBundledAssetsCopy()
    {
        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "13.0.0");
        Assert.Equal("bundled Assets", location.SourceName);
        Assert.Equal(string.Empty, MermaidVersionResolver.BuildRendererQuery(location));
    }

    [Fact]
    public void Resolve_StaleUserData12_1_0_VsBundled13_0_0_PicksBundled()
    {
        // App upgraded from a build that had downloaded 12.1.0 into Data\Mermaid: never downgrade.
        WriteScript(_userData, "12.1.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "13.0.0");
    }

    [Theory]
    [InlineData("13.1.0")]
    [InlineData("14.0.0")]
    [InlineData("13.0.1")]
    [InlineData("13.1.0-beta.1")]
    [InlineData("v13.1.0")]
    public void Resolve_UserDataNewerThanBundled13_PicksUserData(string userVersion)
    {
        WriteScript(_userData, userVersion);

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        Assert.Equal(MermaidScriptSource.UserData, location.Source);
        Assert.Equal(_userData, location.Directory);
        Assert.Equal(userVersion, location.Version);
    }

    [Theory]
    [InlineData("12.1.0")]
    [InlineData("10.9.0")]
    [InlineData("12.99.99")]
    [InlineData("13.0.0-rc.1")]  // pre-release has lower precedence than the 13.0.0 release
    [InlineData("13.0.0-beta")]
    public void Resolve_UserDataOlderThanBundled13_PicksBundled(string userVersion)
    {
        WriteScript(_userData, userVersion);

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "13.0.0");
    }

    [Theory]
    [InlineData("13.0.0")]
    [InlineData("13.0")]
    [InlineData("13")]
    [InlineData("13.0.0+build.5")]
    public void Resolve_SameVersionAsBundled_PicksUserDataDeterministically(string userVersion)
    {
        WriteScript(_userData, userVersion);

        for (var i = 0; i < 3; i++)
        {
            var location = MermaidVersionResolver.Resolve(_userData, _bundled);
            Assert.Equal(MermaidScriptSource.UserData, location.Source);
            Assert.Equal(userVersion, location.Version);
        }
    }

    [Fact]
    public void Resolve_UnparseableUserDataVersion_UsesUserData()
    {
        WriteScript(_userData, "nightly");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        Assert.Equal(MermaidScriptSource.UserData, location.Source);
        Assert.Equal("nightly", location.Version);
    }

    [Fact]
    public void Resolve_BundledVersionUnknown_UsesUserData()
    {
        File.Delete(Path.Combine(_bundled, "mermaid-version.txt"));
        WriteScript(_userData, "12.1.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        Assert.Equal(MermaidScriptSource.UserData, location.Source);
        Assert.Equal("12.1.0", location.Version);
    }

    [Fact]
    public void Resolve_NewerUserDataButTruncatedScript_PicksBundled()
    {
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "mermaid.min.js"), "/* partial */");
        File.WriteAllText(Path.Combine(_userData, "mermaid-version.txt"), "14.0.0");

        var location = MermaidVersionResolver.Resolve(_userData, _bundled);

        AssertBundled(location, "13.0.0");
    }

    [Theory]
    // SemVer 2.0 spec section 11 precedence chain
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0-alpha.beta", "1.0.0-beta", -1)]
    [InlineData("1.0.0-beta", "1.0.0-beta.2", -1)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11", -1)]
    [InlineData("1.0.0-beta.11", "1.0.0-rc.1", -1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    // Numeric (not lexical) core comparison
    [InlineData("12.1.0", "13.0.0", -1)]
    [InlineData("13.10.0", "13.9.0", 1)]
    [InlineData("14.0.0", "13.99.99", 1)]
    [InlineData("13.1.0", "13.0.0", 1)]
    // Equal precedence
    [InlineData("13.0.0", "13.0.0", 0)]
    [InlineData("13.0", "13.0.0", 0)]
    [InlineData("13", "13.0.0", 0)]
    [InlineData("v13.0.0", "13.0.0", 0)]
    [InlineData(" 13.0.0 ", "13.0.0", 0)]
    [InlineData("13.0.0+build.1", "13.0.0+build.2", 0)]
    public void TryCompareVersions_FollowsSemVerPrecedence(string left, string right, int expected)
    {
        Assert.True(MermaidVersionResolver.TryCompareVersions(left, right, out var comparison));
        Assert.Equal(expected, comparison);

        Assert.True(MermaidVersionResolver.TryCompareVersions(right, left, out var reversed));
        Assert.Equal(-expected, reversed);

        Assert.Equal(expected, MermaidVersionResolver.CompareVersions(left, right));
        Assert.Equal(expected > 0, MermaidVersionResolver.IsNewer(left, right));
    }

    [Theory]
    [InlineData(null, "13.0.0")]
    [InlineData("13.0.0", null)]
    [InlineData("", "13.0.0")]
    [InlineData("latest", "13.0.0")]
    [InlineData("13.0.0", "1.x")]
    public void TryCompareVersions_UnparseableVersion_ReturnsFalse(string? left, string? right)
    {
        Assert.False(MermaidVersionResolver.TryCompareVersions(left, right, out var comparison));
        Assert.Equal(0, comparison);
        Assert.False(MermaidVersionResolver.IsNewer(left, right));
    }

    [Fact]
    public void BundledVersion_Is13_0_0_AndMatchesShippedAssets()
    {
        Assert.Equal("13.0.0", MermaidVersionResolver.BundledVersion);

        var assets = FindAssetsDirectory();
        Assert.Equal(MermaidVersionResolver.BundledVersion, MermaidVersionResolver.ReadVersion(assets));

        // The shipped bundle itself reports the same version
        var script = File.ReadAllText(Path.Combine(assets, MermaidVersionResolver.ScriptFileName));
        Assert.Contains("\"" + MermaidVersionResolver.BundledVersion + "\"", script);
    }

    [Fact]
    public void Resolve_RealAssetsWithStaleUserData_PicksBundled13()
    {
        WriteScript(_userData, "12.1.0");

        var location = MermaidVersionResolver.Resolve(_userData, FindAssetsDirectory());

        Assert.Equal(MermaidScriptSource.Bundled, location.Source);
        Assert.Equal("13.0.0", location.Version);
    }

    private static string FindAssetsDirectory()
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, "MermaidDiagramApp", "Assets");
            if (File.Exists(Path.Combine(candidate, MermaidVersionResolver.VersionFileName)))
                return candidate;

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new DirectoryNotFoundException(
            $"Could not find MermaidDiagramApp/Assets searching upward from '{Directory.GetCurrentDirectory()}'.");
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
