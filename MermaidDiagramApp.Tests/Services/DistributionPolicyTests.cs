using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Store policy gates (spec §6.2, C8/C9/C10) and the Mermaid.js resolver's <c>allowUserData</c>
/// overload that the Store edition uses to ignore <c>Data\Mermaid</c>.
/// </summary>
public sealed class DistributionPolicyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-dist-" + Guid.NewGuid().ToString("N"));

    public DistributionPolicyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Standalone_AllowsEverything()
    {
        var policy = new DistributionPolicy(false);

        Assert.Equal(AppEdition.Standalone, policy.Edition);
        Assert.True(policy.AllowsInAppAppUpdates);
        Assert.True(policy.AllowsMermaidRuntimeUpdates);
        Assert.True(policy.AllowsSidecarPlugins);
        Assert.True(policy.AllowsWebPlugins);
        Assert.True(policy.AllowsUserWebPlugins);
    }

    [Fact]
    public void Packaged_IsStoreEdition_AndGatesUpdatersAndSidecars()
    {
        var policy = new DistributionPolicy(true);

        Assert.Equal(AppEdition.MicrosoftStore, policy.Edition);
        Assert.False(policy.AllowsInAppAppUpdates);
        Assert.False(policy.AllowsMermaidRuntimeUpdates);
        Assert.False(policy.AllowsSidecarPlugins);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WebPlugins_AlwaysAllowed(bool packaged)
    {
        Assert.True(new DistributionPolicy(packaged).AllowsWebPlugins);
        Assert.True(new DistributionPolicy(packaged).AllowsUserWebPlugins);
    }

    [Fact]
    public void UserWebPlugins_IsAReadySwitch()
    {
        var policy = new DistributionPolicy(true) { AllowsUserWebPlugins = false };

        Assert.False(policy.AllowsUserWebPlugins);
        Assert.True(policy.AllowsWebPlugins);
    }

    [Theory]
    [InlineData(false, "Standalone edition")]
    [InlineData(true, "Microsoft Store edition")]
    public void EditionLabel(bool packaged, string label)
    {
        Assert.Equal(label, new DistributionPolicy(packaged).EditionLabel);
    }

    [Fact]
    public void Statics_MatchConstructedPolicies()
    {
        Assert.Equal(new DistributionPolicy(false), DistributionPolicy.Standalone);
        Assert.Equal(new DistributionPolicy(true), DistributionPolicy.MicrosoftStore);
    }

    [Fact]
    public void Current_FollowsAppEnvironment_AndIsStandaloneInTests()
    {
        Assert.Equal(AppEnvironment.IsPackaged, DistributionPolicy.Current.IsPackaged);
        Assert.False(DistributionPolicy.Current.IsPackaged);
        Assert.True(DistributionPolicy.Current.AllowsInAppAppUpdates);
    }

    [Fact]
    public void StoreUpdatesUri_IsTheStoreDeepLink()
    {
        Assert.Equal("ms-windows-store://downloadsandupdates", DistributionPolicy.StoreUpdatesUri);
    }

    [Fact]
    public void RecordEquality_IncludesUserWebPluginSwitch()
    {
        Assert.NotEqual(new DistributionPolicy(true), new DistributionPolicy(true) { AllowsUserWebPlugins = false });
    }

    // ---------- Mermaid.js resolver (C9) ----------

    private string MakeMermaidFolder(string name, string? version, int bytes = 4096)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, MermaidVersionResolver.ScriptFileName), new string('x', bytes));
        if (version != null) File.WriteAllText(Path.Combine(dir, MermaidVersionResolver.VersionFileName), version);
        return dir;
    }

    [Fact]
    public void Resolver_AllowUserDataFalse_IgnoresNewerDownload()
    {
        var user = MakeMermaidFolder("Mermaid", "99.0.0");
        var bundled = MakeMermaidFolder("Assets", "13.0.0");

        var location = MermaidVersionResolver.Resolve(user, bundled, allowUserData: false);

        Assert.Equal(MermaidScriptSource.Bundled, location.Source);
        Assert.Equal("13.0.0", location.Version);
        Assert.Equal(Path.Combine(bundled, MermaidVersionResolver.ScriptFileName), location.ScriptPath);
    }

    [Fact]
    public void Resolver_AllowUserDataTrue_MatchesExistingOverload()
    {
        var user = MakeMermaidFolder("Mermaid", "99.0.0");
        var bundled = MakeMermaidFolder("Assets", "13.0.0");

        Assert.Equal(MermaidVersionResolver.Resolve(user, bundled), MermaidVersionResolver.Resolve(user, bundled, allowUserData: true));
        Assert.True(MermaidVersionResolver.Resolve(user, bundled, allowUserData: true).IsUserData);
    }

    [Fact]
    public void ResolveBundled_ReadsBundledVersion()
    {
        var bundled = MakeMermaidFolder("Assets", "13.0.0");

        var location = MermaidVersionResolver.ResolveBundled(bundled);

        Assert.False(location.IsUserData);
        Assert.Equal("13.0.0", location.Version);
    }

    [Fact]
    public void UpdateService_AllowUserDataFalse_ReturnsBundled_EvenWithNewerDownload()
    {
        var user = MakeMermaidFolder("Mermaid", "99.0.0");
        var bundled = MakeMermaidFolder("Assets", "13.0.0");
        var service = new MermaidUpdateService(new NullTestLogger(), new HttpClient(), () => null, () => user, () => bundled, () => DateTimeOffset.UtcNow);

        Assert.True(service.ResolveMermaidScript().IsUserData);
        Assert.True(service.ResolveMermaidScript(allowUserData: true).IsUserData);
        var store = service.ResolveMermaidScript(allowUserData: false);
        Assert.False(store.IsUserData);
        Assert.Equal(bundled, store.Directory);
    }

    [Fact]
    public void UpdateService_ThroughInterface_UsesOverride()
    {
        var user = MakeMermaidFolder("Mermaid", "99.0.0");
        var bundled = MakeMermaidFolder("Assets", "13.0.0");
        IMermaidUpdateService service = new MermaidUpdateService(new NullTestLogger(), new HttpClient(), () => null, () => user, () => bundled, () => DateTimeOffset.UtcNow);

        Assert.Equal(bundled, service.ResolveMermaidScript(allowUserData: DistributionPolicy.MicrosoftStore.AllowsMermaidRuntimeUpdates).Directory);
        Assert.Equal(user, service.ResolveMermaidScript(allowUserData: DistributionPolicy.Standalone.AllowsMermaidRuntimeUpdates).Directory);
    }

    [Fact]
    public void UpdateService_AllowUserDataFalse_BundledFactoryThrows_StillReturnsBundledShape()
    {
        var service = new MermaidUpdateService(new NullTestLogger(), new HttpClient(), () => null, () => _root,
            () => throw new IOException("no assets"), () => DateTimeOffset.UtcNow);

        var location = service.ResolveMermaidScript(allowUserData: false);

        Assert.Equal(MermaidScriptSource.Bundled, location.Source);
    }

    private sealed class NullTestLogger : MermaidDiagramApp.Services.Logging.ILogger
    {
        public void Log(MermaidDiagramApp.Services.Logging.LogLevel level, string message, Exception? exception = null, IReadOnlyDictionary<string, object?>? state = null) { }
    }
}
