using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.MarketplaceTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Staged package vs catalog entry (spec §7.2 pipeline, §8.1): id, version, tier, permissions ⊆ entry.</summary>
public sealed class MarketplaceInstallVerifierTests
{
    private const string Id = "org.example.c4-export";

    private static PluginInstallPreparation Prep(string id = Id, string version = "1.2.0", PluginTier tier = PluginTier.Web, string[]? permissions = null, bool success = true, string? error = null, bool withManifest = true)
    {
        var candidate = new PluginDescriptor(Path.Combine("staging", "x"), PluginSource.User,
            withManifest ? Manifest(id, version, tier, permissions ?? new[] { "document.read", "files.export" }) : null,
            Array.Empty<PluginDiagnostic>(), "hash", PluginState.NeedsReview, null);
        return new PluginInstallPreparation(success, Path.Combine("staging", "x"), candidate, null, Array.Empty<string>(), Array.Empty<PluginDiagnostic>(), error);
    }

    [Fact]
    public void MatchingPackage_Verifies()
    {
        Assert.True(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(), out var error));
        Assert.Null(error);
    }

    [Fact]
    public void SubsetOfPermissions_Verifies()
    {
        Assert.True(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(permissions: new[] { "files.export" }), out _));
    }

    [Fact]
    public void NoPermissions_Verifies()
    {
        Assert.True(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(permissions: Array.Empty<string>()), out _));
    }

    [Theory]
    [InlineData("org.example.other")]
    [InlineData("ORG.EXAMPLE.C4-EXPORT")]
    [InlineData("org.example.c4-export2")]
    [InlineData("com.mermaiddiagram.drawio-interop")]
    public void DifferentId_IsRefused(string id)
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(id: id), out var error));
        Assert.Contains(id, error);
        Assert.Contains(Id, error);
    }

    [Theory]
    [InlineData("1.2.1")]
    [InlineData("1.1.0")]
    [InlineData("2.0.0")]
    [InlineData("1.2.0-beta.1")]
    public void DifferentVersion_IsRefused(string version)
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(version: "1.2.0"), Prep(version: version), out var error));
        Assert.Contains("version", error);
        Assert.Contains("1.2.0", error);
    }

    [Fact]
    public void PreReleaseVersions_MustMatchExactly()
    {
        Assert.True(MarketplaceInstallVerifier.TryVerify(Entry(version: "1.2.0-beta.2"), Prep(version: "1.2.0-beta.2"), out _));
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(version: "1.2.0-beta.2"), Prep(version: "1.2.0-beta.3"), out _));
    }

    [Theory]
    [InlineData("document.write")]
    [InlineData("clipboard.write")]
    [InlineData("host.drawio")]
    [InlineData("network.mediated")]
    public void ExtraPermission_IsRefused_AndNamed(string extra)
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(permissions: new[] { "document.read", extra }), out var error));
        Assert.Contains(extra, error);
        Assert.DoesNotContain("document.read", error);
    }

    [Fact]
    public void TierMismatch_IsRefused()
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(tier: PluginTier.Sidecar), out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void FailedPreparation_PassesItsError()
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(success: false, error: "Zip entry escapes the folder"), out var error));
        Assert.Equal("Zip entry escapes the folder", error);
    }

    [Fact]
    public void FailedPreparation_WithoutError_HasAGenericMessage()
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(success: false), out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void MissingManifest_IsRefused()
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(withManifest: false), out var error));
        Assert.Contains("plugin.json", error);
    }

    [Fact]
    public void MissingCandidate_IsRefused()
    {
        var prep = new PluginInstallPreparation(true, null, null, null, Array.Empty<string>(), Array.Empty<PluginDiagnostic>(), null);
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(), prep, out _));
    }

    [Fact]
    public void NullInputs_AreRefused_NeverThrow()
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(null!, Prep(), out var e1));
        Assert.NotNull(e1);
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(), null!, out var e2));
        Assert.NotNull(e2);
    }

    [Fact]
    public void BundledEntry_IsRefused()
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry("com.mermaiddiagram.cloud-icons", bundled: true), Prep("com.mermaiddiagram.cloud-icons"), out var error));
        Assert.Contains("ships with", error);
    }

    [Fact]
    public void UpgradePreparation_StillChecksTheCandidate()
    {
        var existing = Installed(Id, "1.0.0");
        var candidate = Prep().Candidate;
        var prep = new PluginInstallPreparation(true, "s", candidate, existing, new[] { "files.export" }, Array.Empty<PluginDiagnostic>(), null);
        Assert.True(prep.IsUpgrade);
        Assert.True(MarketplaceInstallVerifier.TryVerify(Entry(), prep, out _));
    }

    [Fact]
    public void UndeclaredPermissions_Helper()
    {
        var entry = Entry(permissions: new[] { "document.read" });
        Assert.Equal(new[] { "files.export", "ui.notify" }, MarketplaceInstallVerifier.UndeclaredPermissions(entry, new[] { "files.export", "document.read", "ui.notify", "files.export" }));
        Assert.Empty(MarketplaceInstallVerifier.UndeclaredPermissions(entry, null));
        Assert.Empty(MarketplaceInstallVerifier.UndeclaredPermissions(entry, new[] { "document.read" }));
    }

    [Fact]
    public void PermissionMatch_IsOrdinal()
    {
        Assert.False(MarketplaceInstallVerifier.TryVerify(Entry(), Prep(permissions: new[] { "Document.Read" }), out _));
    }
}
