using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PluginTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>App version range and manifest version checks (spec §3.3).</summary>
public class PluginCompatibilityTests
{
    private static PluginCompatibilityResult Check(string min, string? max, string app, int manifestVersion = 1) =>
        PluginCompatibility.Check(manifestVersion, SemVersion.Parse(min), max == null ? null : SemVersion.Parse(max), SemVersion.Parse(app));

    [Theory]
    [InlineData("1.9.0", null, "1.9.0")]
    [InlineData("1.9.0", null, "1.9.1")]
    [InlineData("1.9.0", null, "2.0.0")]
    [InlineData("1.0.0", null, "1.9.0")]
    [InlineData("1.9.0", "1.9.0", "1.9.0")]
    [InlineData("1.9.0", "1.9.5", "1.9.5")]
    [InlineData("1.9.0", "2.0.0", "1.9.3")]
    [InlineData("0.0.1", "9.9.9", "1.9.0")]
    public void Compatible(string min, string? max, string app)
    {
        var result = Check(min, max, app);
        Assert.True(result.IsCompatible);
        Assert.Null(result.Reason);
    }

    [Theory]
    [InlineData("2.0.0", "1.9.0", "Requires MermaidDiagram 2.0.0 or later")]
    [InlineData("1.9.1", "1.9.0", "Requires MermaidDiagram 1.9.1 or later")]
    [InlineData("1.10.0", "1.9.0", "Requires MermaidDiagram 1.10.0 or later")]
    public void MinTooHigh(string min, string app, string reason)
    {
        var result = Check(min, null, app);
        Assert.False(result.IsCompatible);
        Assert.Equal(reason, result.Reason);
    }

    [Theory]
    [InlineData("1.8.0", "1.9.0", "Works up to MermaidDiagram 1.8.0")]
    [InlineData("1.9.0", "1.9.1", "Works up to MermaidDiagram 1.9.0")]
    [InlineData("1.9.0", "2.0.0", "Works up to MermaidDiagram 1.9.0")]
    public void MaxTooLow(string max, string app, string reason)
    {
        var result = Check("1.0.0", max, app);
        Assert.False(result.IsCompatible);
        Assert.Equal(reason, result.Reason);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(100)]
    public void NewerManifestVersion(int version)
    {
        var result = Check("1.0.0", null, "1.9.0", version);
        Assert.False(result.IsCompatible);
        Assert.Equal($"Made for a newer MermaidDiagram (manifest version {version})", result.Reason);
    }

    [Fact]
    public void NewerManifestVersion_WinsOverRange() =>
        Assert.StartsWith("Made for a newer", Check("9.0.0", null, "1.9.0", 2).Reason);

    [Fact]
    public void PrereleaseApp_SatisfiesItsReleaseMinimum() =>
        Assert.True(Check("1.9.0", null, "1.9.0-beta.1").IsCompatible);

    [Fact]
    public void PrereleaseMinimum_IsSatisfiedByRelease() =>
        Assert.True(Check("1.9.0-beta.1", null, "1.9.0").IsCompatible);

    [Fact]
    public void PrereleaseApp_IsBelowReleaseMaximum() =>
        Assert.True(Check("1.0.0", "1.9.0", "1.9.0-rc.1").IsCompatible);

    [Fact]
    public void PrereleaseMaximum_RejectsRelease() =>
        Assert.False(Check("1.0.0", "1.9.0-rc.1", "1.9.0").IsCompatible);

    [Fact]
    public void ManifestOverload_UsesManifestFields()
    {
        var m = Minimal();
        m["minAppVersion"] = "1.9.0";
        m["maxAppVersion"] = "1.9.9";
        var manifest = ValidManifest(m);
        Assert.True(PluginCompatibility.IsCompatible(manifest, App190));
        Assert.False(PluginCompatibility.IsCompatible(manifest, new SemVersion(2, 0, 0)));
        Assert.False(PluginCompatibility.Check(manifest, new SemVersion(1, 8, 0)).IsCompatible);
    }

    [Fact]
    public void SupportedManifestVersion_IsOne() => Assert.Equal(1, PluginCompatibility.SupportedManifestVersion);
}
