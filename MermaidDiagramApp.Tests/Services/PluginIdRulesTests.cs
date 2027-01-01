using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Plugin id, contribution id, extension and path-segment rules (spec §3.2.2, C20, C30, T4).</summary>
public class PluginIdRulesTests
{
    [Theory]
    [InlineData("acme.sample")]
    [InlineData("com.example.my-plugin")]
    [InlineData("a1.b2")]
    [InlineData("io.github.user.tool-2")]
    [InlineData("x.y")]
    public void ValidIds(string id)
    {
        Assert.True(PluginIdRules.IsValidIdFormat(id));
        Assert.Null(PluginIdRules.Validate(id, isBundled: false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("nodots")]
    [InlineData("Acme.sample")]
    [InlineData("acme.Sample")]
    [InlineData("acme..sample")]
    [InlineData("acme.sample.")]
    [InlineData(".acme.sample")]
    [InlineData("acme.-sample")]
    [InlineData("acme.sample-")]
    [InlineData("acme.sam--ple")]
    [InlineData("acme.sam_ple")]
    [InlineData("acme/sample")]
    [InlineData("acme.sample ")]
    [InlineData("acme.sämple")]
    public void InvalidFormats(string? id) => Assert.Equal("E-ID-FORMAT", PluginIdRules.Validate(id, isBundled: false));

    [Fact]
    public void Length_3To64()
    {
        Assert.True(PluginIdRules.IsValidIdFormat("a.b"));
        var sixtyFour = "a." + new string('b', 62);
        Assert.Equal(64, sixtyFour.Length);
        Assert.True(PluginIdRules.IsValidIdFormat(sixtyFour));
        Assert.False(PluginIdRules.IsValidIdFormat(sixtyFour + "b"));
    }

    [Theory]
    [InlineData("acme.con")]
    [InlineData("con.acme")]
    [InlineData("acme.prn")]
    [InlineData("acme.aux")]
    [InlineData("acme.nul")]
    [InlineData("acme.com1")]
    [InlineData("acme.com9")]
    [InlineData("acme.lpt1")]
    [InlineData("acme.lpt9.tools")]
    public void DeviceNameSegments_AreReserved(string id)
    {
        Assert.True(PluginIdRules.IsValidIdFormat(id));
        Assert.Equal("E-ID-RESERVED", PluginIdRules.Validate(id, isBundled: false));
        Assert.Equal("E-ID-RESERVED", PluginIdRules.Validate(id, isBundled: true));
    }

    [Theory]
    [InlineData("acme.com10")]
    [InlineData("acme.lpt0")]
    [InlineData("acme.console")]
    [InlineData("acme.com")]
    [InlineData("com.acme")]
    public void NearDeviceNames_AreFine(string id) => Assert.Null(PluginIdRules.Validate(id, isBundled: false));

    [Theory]
    [InlineData("mdd.tools")]
    [InlineData("app.tools")]
    [InlineData("host.tools")]
    [InlineData("builtin.tools")]
    public void ReservedFirstSegments(string id) => Assert.Equal("E-ID-RESERVED", PluginIdRules.Validate(id, isBundled: true));

    [Fact]
    public void ReservedFirstSegment_OnlyAppliesToFirst() => Assert.Null(PluginIdRules.Validate("acme.app", isBundled: false));

    [Fact]
    public void BundledPrefix_IsReservedForUsers_AllowedForBundled()
    {
        Assert.Equal("E-ID-RESERVED", PluginIdRules.Validate("com.mermaiddiagram.drawio-interop", isBundled: false));
        Assert.Null(PluginIdRules.Validate("com.mermaiddiagram.drawio-interop", isBundled: true));
        Assert.True(PluginIdRules.IsReservedForBundled("com.mermaiddiagram.x"));
        Assert.False(PluginIdRules.IsReservedForBundled("com.mermaiddiagramx.x"));
    }

    [Theory]
    [InlineData("con", true)]
    [InlineData("CON", true)]
    [InlineData("con.x", true)]
    [InlineData("Nul.plugin", true)]
    [InlineData("com1.txt", true)]
    [InlineData("lpt9", true)]
    [InlineData("con .txt", true)]
    [InlineData("cone", false)]
    [InlineData("acon", false)]
    [InlineData("com10", false)]
    [InlineData("", false)]
    public void IsDeviceName(string segment, bool expected) => Assert.Equal(expected, PluginIdRules.IsDeviceName(segment));

    [Theory]
    [InlineData("a", true)]
    [InlineData("open-desktop", true)]
    [InlineData("drawio-svg", true)]
    [InlineData("0abc", true)]
    [InlineData("-abc", false)]
    [InlineData("Open", false)]
    [InlineData("open in", false)]
    [InlineData("open.in", false)]
    [InlineData("open_in", false)]
    [InlineData("", false)]
    public void ContributionIds(string id, bool expected) => Assert.Equal(expected, PluginIdRules.IsValidContributionId(id));

    [Fact]
    public void ContributionId_Max40()
    {
        Assert.True(PluginIdRules.IsValidContributionId(new string('a', 40)));
        Assert.False(PluginIdRules.IsValidContributionId(new string('a', 41)));
    }

    [Theory]
    [InlineData(".drawio", true)]
    [InlineData(".drawio.svg", true)]
    [InlineData(".drawio.xml", true)]
    [InlineData(".xml", true)]
    [InlineData(".a1", true)]
    [InlineData(".abcdefghij", true)]
    [InlineData(".abcdefghijk", false)]
    [InlineData(".Drawio", false)]
    [InlineData("drawio", false)]
    [InlineData(".a.b.c", false)]
    [InlineData(".", false)]
    [InlineData(".dra-wio", false)]
    [InlineData(null, false)]
    public void Extensions(string? ext, bool expected) => Assert.Equal(expected, PluginIdRules.IsValidExtension(ext));

    [Theory]
    [InlineData("api-token", true)]
    [InlineData("a", true)]
    [InlineData("API", false)]
    [InlineData("-x", false)]
    public void SecretNames(string name, bool expected) => Assert.Equal(expected, PluginIdRules.IsValidSecretName(name));

    [Theory]
    [InlineData("main.js", new[] { "main.js" })]
    [InlineData("dist/main.js", new[] { "dist", "main.js" })]
    [InlineData("dist\\main.js", new[] { "dist", "main.js" })]
    [InlineData("a/b\\c.js", new[] { "a", "b", "c.js" })]
    [InlineData("icons/", new[] { "icons" })]
    public void RelativePaths_Valid(string path, string[] segments)
    {
        Assert.True(PluginIdRules.TryNormalizeRelativePath(path, out var result));
        Assert.Equal(segments, result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/abs/main.js")]
    [InlineData("\\abs\\main.js")]
    [InlineData("\\\\server\\share\\x.js")]
    [InlineData("//server/share/x.js")]
    [InlineData("C:\\x.js")]
    [InlineData("C:x.js")]
    [InlineData("\\\\?\\C:\\x.js")]
    [InlineData("../x.js")]
    [InlineData("a/../../x.js")]
    [InlineData("./x.js")]
    [InlineData("a//x.js")]
    [InlineData("x.js:ads")]
    [InlineData("a./x.js")]
    [InlineData("a /x.js")]
    [InlineData("con/x.js")]
    [InlineData("lib/nul.js")]
    [InlineData("a\u0001b.js")]
    [InlineData("a*b.js")]
    [InlineData("a?b.js")]
    public void RelativePaths_Invalid(string path) => Assert.False(PluginIdRules.TryNormalizeRelativePath(path, out _));

    [Fact]
    public void RelativePaths_DepthAndLengthCaps()
    {
        Assert.True(PluginIdRules.TryNormalizeRelativePath(string.Join("/", Enumerable.Repeat("d", 16)), out _));
        Assert.False(PluginIdRules.TryNormalizeRelativePath(string.Join("/", Enumerable.Repeat("d", 17)), out _));
        Assert.False(PluginIdRules.TryNormalizeRelativePath(new string('a', 201), out _));
    }

    [Fact]
    public void NamespacedIds()
    {
        Assert.Equal("acme.sample/run", PluginIdRules.CommandKey("acme.sample", "run"));
        Assert.Equal("plugin:acme.sample:ocean", PluginIdRules.ThemePresetId("acme.sample", "ocean"));
    }

    [Fact]
    public void IconPackId_IsPlgPlus8Hex_StableAndDistinct()
    {
        var id = PluginIdRules.IconPackId("acme.sample", "cloud");
        Assert.Matches("^plg-[0-9a-f]{8}$", id);
        Assert.Equal(id, PluginIdRules.IconPackId("acme.sample", "cloud"));
        Assert.NotEqual(id, PluginIdRules.IconPackId("acme.sample", "cloud2"));
        Assert.NotEqual(id, PluginIdRules.IconPackId("acme.other", "cloud"));
        // Fits the icon pack id pattern ^[a-z0-9][a-z0-9-]{0,31}
        Assert.Matches("^[a-z0-9][a-z0-9-]{0,31}$", id);
    }

    [Fact]
    public void IconPackId_MatchesSha256Definition()
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("acme.sample/cloud"));
        Assert.Equal("plg-" + Convert.ToHexString(bytes).Substring(0, 8).ToLowerInvariant(), PluginIdRules.IconPackId("acme.sample", "cloud"));
    }
}
