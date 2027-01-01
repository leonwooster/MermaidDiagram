using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PluginTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Discovery, ordering, overrides and state resolution (spec §3.4, T3, T4, T23).</summary>
public class PluginDiscoveryServiceTests
{
    private const string Hash1 = "1111111111111111111111111111111111111111111111111111111111111111";

    public static IEnumerable<object[]> Roots => new[]
    {
        new object[] { "/app/bundled-plugins", "/data/plugins" },
        new object[] { @"C:\app\bundled-plugins", @"C:\data\plugins" },
    };

    private static PluginDiscoveryRoots RootsFor(string bundled, string user) => new(bundled, user);

    private static IReadOnlyList<PluginDescriptor> Discover(InMemoryPluginFileSystem fs, string bundled, string user,
        PluginStateSnapshot? state = null, PluginTierPolicy? policy = null, SemVersion? app = null) =>
        new PluginDiscoveryService(fs).Discover(RootsFor(bundled, user), state ?? PluginStateSnapshot.Empty, policy ?? PluginTierPolicy.Standalone, app ?? App190);

    private static PluginStateSnapshot State(params (string Id, PluginStateRecord Record)[] records) =>
        new(records.ToDictionary(r => r.Id, r => r.Record, StringComparer.Ordinal));

    private static PluginStateRecord Record(bool enabled, string[] granted, string? hash = null, PluginSource source = PluginSource.User) =>
        new(enabled, source, granted, hash, null, DateTimeOffset.UnixEpoch, Array.Empty<PluginFaultRecord>());

    [Theory]
    [MemberData(nameof(Roots))]
    public void EmptyOrMissingRoots_YieldNothing(string bundled, string user)
    {
        Assert.Empty(Discover(new InMemoryPluginFileSystem(), bundled, user));
        Assert.Empty(new PluginDiscoveryService(new InMemoryPluginFileSystem()).Discover(new PluginDiscoveryRoots(null, null), PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App190));
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public void BundledDrawio_NoState_IsEnabled(string bundled, string user)
    {
        var fs = new InMemoryPluginFileSystem();
        var folder = Folder(bundled, "drawio-interop");
        fs.AddFile(folder + "/plugin.json", DrawioManifest).AddFile(folder + "/main.js", "x");
        var d = Assert.Single(Discover(fs, bundled, user));
        Assert.Equal(PluginState.Enabled, d.State);
        Assert.Equal(PluginSource.Bundled, d.Source);
        Assert.Equal("com.mermaiddiagram.drawio-interop", d.Key);
        Assert.Null(d.ContentHash); // bundled hashes are lazy
        Assert.Contains(d.Diagnostics, x => x.Code == "W-FOLDER-NAME");
        Assert.DoesNotContain(d.Diagnostics, x => x.IsError);
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public void UserPlugin_NoState_NeedsReview_WithHash(string bundled, string user)
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, user, "acme.sample", WithCommand(permissions: "storage"));
        var d = Assert.Single(Discover(fs, bundled, user));
        Assert.Equal(PluginState.NeedsReview, d.State);
        Assert.Equal(PluginSource.User, d.Source);
        Assert.True(PluginContentHasher.IsValidHash(d.ContentHash));
        Assert.Empty(d.Diagnostics);
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public void Order_BundledFirst_ThenUser_ByFolderNameCaseInsensitive(string bundled, string user)
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, user, "b.plugin", Minimal("b.plugin"));
        AddPlugin(fs, user, "A.plugin", Minimal("acme.a"));
        AddPlugin(fs, user, "c.plugin", Minimal("c.plugin"));
        fs.AddFile(Folder(bundled, "zz-bundled") + "/plugin.json", Json(Minimal("com.mermaiddiagram.zz")));
        var list = Discover(fs, bundled, user);
        Assert.Equal(new[] { "zz-bundled", "A.plugin", "b.plugin", "c.plugin" }, list.Select(d => d.FolderName));
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public void DotFolders_AreSkipped(string bundled, string user)
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, user, ".staging", Minimal("acme.staged"));
        AddPlugin(fs, user, ".trash", Minimal("acme.trashed"));
        AddPlugin(fs, user, "acme.sample", Minimal());
        var service = new PluginDiscoveryService(fs);
        var list = service.Discover(RootsFor(bundled, user), PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App190);
        Assert.Equal("acme.sample", Assert.Single(list).Key);
        Assert.Equal(2, service.LastSkipped.Count(s => s.Reason == "Housekeeping folder."));
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public void SkipsLinkedFolders(string bundled, string user)
    {
        var fs = new InMemoryPluginFileSystem();
        var linked = AddPlugin(fs, user, "acme.linked", Minimal("acme.linked"));
        fs.MarkReparsePoint(linked);
        AddPlugin(fs, user, "acme.sample", Minimal());
        var service = new PluginDiscoveryService(fs);
        var list = service.Discover(RootsFor(bundled, user), PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App190);
        Assert.Equal("acme.sample", Assert.Single(list).Key);
        Assert.Contains(service.LastSkipped, s => s.FolderPath == linked && s.Reason.Contains("Linked"));
    }

    [Fact]
    public void LinkedRoot_IsIgnored()
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, "/data/plugins", "acme.sample", Minimal());
        fs.MarkReparsePoint("/data/plugins");
        Assert.Empty(Discover(fs, "/app/bundled", "/data/plugins"));
    }

    [Fact]
    public void LinkedManifest_IsInvalid()
    {
        var fs = new InMemoryPluginFileSystem();
        var folder = AddPlugin(fs, "/data/plugins", "acme.sample", Minimal());
        fs.MarkReparsePoint(folder + "/plugin.json");
        var d = Assert.Single(Discover(fs, "/app/bundled", "/data/plugins"));
        Assert.Equal(PluginState.Invalid, d.State);
    }

    [Fact]
    public void FoldersWithoutManifest_AreSkippedSilently()
    {
        var fs = new InMemoryPluginFileSystem().AddFile("/data/plugins/readme-only/README.md", "hi").AddFolder("/data/plugins/empty");
        var service = new PluginDiscoveryService(fs);
        Assert.Empty(service.Discover(RootsFor("/app/b", "/data/plugins"), PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App190));
        Assert.Equal(2, service.LastSkipped.Count);
    }

    [Fact]
    public void NestedPluginFolders_AreNotDiscovered()
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, "/data/plugins/group", "acme.nested", Minimal("acme.nested"));
        Assert.Empty(Discover(fs, "/app/b", "/data/plugins"));
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public void BrokenManifest_IsListedAsInvalid_WithFolderKey(string bundled, string user)
    {
        var fs = new InMemoryPluginFileSystem().AddFile(Folder(user, "broken") + "/plugin.json", "{ nope");
        var d = Assert.Single(Discover(fs, bundled, user));
        Assert.Equal(PluginState.Invalid, d.State);
        Assert.Null(d.Manifest);
        Assert.Equal("folder:" + Folder(user, "broken"), d.Key);
        Assert.StartsWith("plugin.json isn't valid JSON", d.StateReason);
        Assert.False(d.IsValid);
    }

    [Fact]
    public void OversizedManifest_IsInvalid_WithoutReading()
    {
        var fs = new InMemoryPluginFileSystem().AddFileOfSize("/data/plugins/big/plugin.json", 64 * 1024 + 1);
        var d = Assert.Single(Discover(fs, "/app/b", "/data/plugins"));
        Assert.Equal("E-TOO-LARGE", d.Diagnostics[0].Code);
        Assert.Empty(fs.TextReads);
    }

    [Fact]
    public void TooManyFiles_IsInvalid()
    {
        var fs = new InMemoryPluginFileSystem();
        var folder = AddPlugin(fs, "/data/plugins", "acme.sample", Minimal());
        for (var i = 0; i < 5000; i++) fs.AddFile($"{folder}/assets/f{i}.txt", Array.Empty<byte>());
        var d = Assert.Single(Discover(fs, "/app/b", "/data/plugins"));
        Assert.Equal(PluginState.Invalid, d.State);
        Assert.Equal("E-TOO-LARGE", d.Diagnostics[0].Code);
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public void DuplicateIds_FirstWins_LaterIsConflict(string bundled, string user)
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, user, "a-first", Minimal("acme.dup"));
        AddPlugin(fs, user, "b-second", Minimal("acme.dup"));
        var list = Discover(fs, bundled, user);
        Assert.Equal(PluginState.NeedsReview, list[0].State);
        Assert.Equal(PluginState.Conflict, list[1].State);
        Assert.Equal("Another plugin (a-first) already uses this id.", list[1].StateReason);
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public void BundledWins_OverAUserPluginWithTheSameId(string bundled, string user)
    {
        var fs = new InMemoryPluginFileSystem();
        var bundledFolder = Folder(bundled, "drawio-interop");
        fs.AddFile(bundledFolder + "/plugin.json", DrawioManifest).AddFile(bundledFolder + "/main.js", "x");
        // A user copy of the same manifest can't even claim the reserved id.
        fs.AddFile(Folder(user, "evil") + "/plugin.json", DrawioManifest).AddFile(Folder(user, "evil") + "/main.js", "x");
        var list = Discover(fs, bundled, user);
        Assert.Equal(PluginState.Enabled, list[0].State);
        Assert.Equal(PluginState.Conflict, list[1].State);
        Assert.Contains("reserved", list[1].StateReason);
    }

    [Fact]
    public void InvalidPlugins_DoNotClaimIds()
    {
        var fs = new InMemoryPluginFileSystem();
        var bad = Minimal("acme.dup");
        bad["version"] = "nope";
        AddPlugin(fs, "/data/plugins", "a-bad", bad);
        AddPlugin(fs, "/data/plugins", "b-good", Minimal("acme.dup"));
        var list = Discover(fs, "/app/b", "/data/plugins");
        Assert.Equal(PluginState.Invalid, list[0].State);
        Assert.Equal(PluginState.NeedsReview, list[1].State);
    }

    [Fact]
    public void FolderNameMatchingId_HasNoWarning()
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, "/data/plugins", "acme.sample", Minimal());
        Assert.Empty(Assert.Single(Discover(fs, "/app/b", "/data/plugins")).Diagnostics);
    }

    [Fact]
    public void FolderNameMismatch_IsWarningOnly()
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, "/data/plugins", "hand-copied", Minimal());
        var d = Assert.Single(Discover(fs, "/app/b", "/data/plugins"));
        Assert.True(d.IsValid);
        Assert.Equal("W-FOLDER-NAME", Assert.Single(d.Diagnostics).Code);
    }

    [Fact]
    public void Incompatible_MinAppVersion()
    {
        var fs = new InMemoryPluginFileSystem();
        var m = Minimal();
        m["minAppVersion"] = "2.0.0";
        AddPlugin(fs, "/data/plugins", "acme.sample", m);
        var d = Assert.Single(Discover(fs, "/app/b", "/data/plugins"));
        Assert.Equal(PluginState.Incompatible, d.State);
        Assert.Equal("Requires MermaidDiagram 2.0.0 or later", d.StateReason);
        Assert.NotNull(d.Manifest);
    }

    [Fact]
    public void Incompatible_NewerManifestVersion_EvenWithUnknownShape()
    {
        var fs = new InMemoryPluginFileSystem().AddFile("/data/plugins/future/plugin.json",
            "{\"manifestVersion\":2,\"id\":\"acme.future\",\"entrypoints\":{\"web\":\"x.js\"}}");
        var d = Assert.Single(Discover(fs, "/app/b", "/data/plugins"));
        Assert.Equal(PluginState.Incompatible, d.State);
        Assert.Equal("Made for a newer MermaidDiagram (manifest version 2)", d.StateReason);
    }

    [Fact]
    public void Invalid_BeatsIncompatible()
    {
        var fs = new InMemoryPluginFileSystem();
        var m = Minimal();
        m["minAppVersion"] = "2.0.0";
        m["tier"] = "bogus";
        AddPlugin(fs, "/data/plugins", "acme.sample", m);
        Assert.Equal(PluginState.Invalid, Assert.Single(Discover(fs, "/app/b", "/data/plugins")).State);
    }

    [Fact]
    public void PackagedSidecar_IsBlockedByStorePolicy_ButListed()
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, "/data/plugins", "acme.native", Sidecar());
        var state = State(("acme.native", Record(true, Array.Empty<string>())));
        var d = Assert.Single(Discover(fs, "/app/b", "/data/plugins", state, PluginTierPolicy.MicrosoftStore));
        Assert.Equal(PluginState.BlockedByStorePolicy, d.State);
        Assert.Equal(PluginTierPolicy.SidecarBlockedNotice, d.StateReason);
    }

    [Fact]
    public void StandaloneSidecar_FollowsConsent()
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, "/data/plugins", "acme.native", Sidecar());
        var state = State(("acme.native", Record(true, Array.Empty<string>())));
        Assert.Equal(PluginState.Enabled, Assert.Single(Discover(fs, "/app/b", "/data/plugins", state)).State);
    }

    [Fact]
    public void PackagedWebPlugin_IsNotBlocked()
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, "/data/plugins", "acme.sample", Minimal());
        var state = State(("acme.sample", Record(true, Array.Empty<string>())));
        Assert.Equal(PluginState.Enabled, Assert.Single(Discover(fs, "/app/b", "/data/plugins", state, PluginTierPolicy.MicrosoftStore)).State);
    }

    [Fact]
    public void Incompatible_BeatsStorePolicy()
    {
        var fs = new InMemoryPluginFileSystem();
        var m = Sidecar();
        m["minAppVersion"] = "3.0.0";
        AddPlugin(fs, "/data/plugins", "acme.native", m);
        Assert.Equal(PluginState.Incompatible, Assert.Single(Discover(fs, "/app/b", "/data/plugins", policy: PluginTierPolicy.MicrosoftStore)).State);
    }

    [Theory]
    [InlineData(true, new[] { "storage" }, PluginState.Enabled)]
    [InlineData(false, new[] { "storage" }, PluginState.Disabled)]
    [InlineData(true, new string[0], PluginState.NeedsReview)]
    [InlineData(false, new string[0], PluginState.NeedsReview)]
    [InlineData(true, new[] { "storage", "ui.notify" }, PluginState.Enabled)]
    public void StateMatrix_UserPlugin(bool enabled, string[] granted, PluginState expected)
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, "/data/plugins", "acme.sample", WithCommand(permissions: "storage"));
        var state = State(("acme.sample", Record(enabled, granted)));
        Assert.Equal(expected, Assert.Single(Discover(fs, "/app/b", "/data/plugins", state)).State);
    }

    [Fact]
    public void BundledDisabledByUser_IsDisabled()
    {
        var fs = new InMemoryPluginFileSystem();
        fs.AddFile("/app/b/drawio-interop/plugin.json", DrawioManifest).AddFile("/app/b/drawio-interop/main.js", "x");
        var state = State(("com.mermaiddiagram.drawio-interop", Record(false, Array.Empty<string>(), source: PluginSource.Bundled)));
        Assert.Equal(PluginState.Disabled, Assert.Single(Discover(fs, "/app/b", "/data/plugins", state)).State);
    }

    [Fact]
    public void UpdateAddingPermission_GoesBackToReview()
    {
        var fs = new InMemoryPluginFileSystem();
        var folder = AddPlugin(fs, "/data/plugins", "acme.sample", WithCommand(permissions: "storage"));
        var first = Assert.Single(Discover(fs, "/app/b", "/data/plugins"));
        var state = State(("acme.sample", Record(true, new[] { "storage" }, first.ContentHash)));
        Assert.Equal(PluginState.Enabled, Assert.Single(Discover(fs, "/app/b", "/data/plugins", state)).State);

        fs.AddFile(folder + "/plugin.json", Json(WithCommand(permissions: new[] { "storage", "clipboard.write" })));
        var after = Assert.Single(Discover(fs, "/app/b", "/data/plugins", state));
        Assert.Equal(PluginState.NeedsReview, after.State);
        Assert.Equal("New: clipboard.write", after.StateReason);
        Assert.Equal(new[] { "clipboard.write" }, PluginDiscoveryService.AddedPermissions(after, state));
    }

    [Fact]
    public void ContentChange_WithoutNewPermissions_StaysEnabled_AndIsReportedForSilentHashUpdate()
    {
        var fs = new InMemoryPluginFileSystem();
        var folder = AddPlugin(fs, "/data/plugins", "acme.sample", WithCommand(permissions: "storage"));
        var state = State(("acme.sample", Record(true, new[] { "storage" }, Hash1)));
        fs.AddFile(folder + "/main.js", "changed");
        var list = Discover(fs, "/app/b", "/data/plugins", state);
        Assert.Equal(PluginState.Enabled, list[0].State);
        var update = Assert.Single(PluginDiscoveryService.SilentHashUpdates(list, state));
        Assert.Equal("acme.sample", update.Id);
        Assert.Equal(list[0].ContentHash, update.Hash);
    }

    [Fact]
    public void ComputeBundledHashes_Option()
    {
        var fs = new InMemoryPluginFileSystem();
        fs.AddFile("/app/b/drawio-interop/plugin.json", DrawioManifest).AddFile("/app/b/drawio-interop/main.js", "x");
        var d = Assert.Single(new PluginDiscoveryService(fs).Discover(RootsFor("/app/b", "/data/plugins"), PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App190, computeBundledHashes: true));
        Assert.True(PluginContentHasher.IsValidHash(d.ContentHash));
    }

    [Fact]
    public void DiscoverFolder_ValidatesOneFolder_WithHash()
    {
        var fs = new InMemoryPluginFileSystem();
        var folder = AddPlugin(fs, "/data/plugins/.staging/123", "acme.sample", Minimal());
        var d = new PluginDiscoveryService(fs).DiscoverFolder(folder, PluginSource.User, PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App190);
        Assert.Equal("acme.sample", d.Key);
        Assert.Equal(PluginState.NeedsReview, d.State);
        Assert.NotNull(d.ContentHash);
    }

    [Fact]
    public void ReservedIdInUserFolder_IsConflict()
    {
        var fs = new InMemoryPluginFileSystem();
        AddPlugin(fs, "/data/plugins", "spoof", Minimal("com.mermaiddiagram.spoof"));
        var d = Assert.Single(Discover(fs, "/app/b", "/data/plugins"));
        Assert.Equal(PluginState.Conflict, d.State);
        Assert.Equal("Ids starting with 'com.mermaiddiagram.' are reserved for built-in plugins.", d.StateReason);
    }

    [Fact]
    public void NoPluginCodeIsRead_DuringDiscoveryOfBundled()
    {
        var fs = new InMemoryPluginFileSystem();
        fs.AddFile("/app/b/drawio-interop/plugin.json", DrawioManifest).AddFile("/app/b/drawio-interop/main.js", "x");
        Discover(fs, "/app/b", "/data/plugins");
        Assert.Equal(0, fs.OpenReadCount);
        Assert.DoesNotContain(fs.TextReads, p => p.EndsWith("main.js", StringComparison.Ordinal));
    }

    [Fact]
    public void PhysicalFileSystem_EndToEnd()
    {
        var root = Path.Combine(Path.GetTempPath(), "mdd-v190-disc-" + Guid.NewGuid().ToString("N"));
        try
        {
            var user = Path.Combine(root, "plugins");
            var folder = Path.Combine(user, "acme.sample");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "plugin.json"), Json(WithCommand(permissions: "storage")));
            File.WriteAllText(Path.Combine(folder, "main.js"), "x");
            Directory.CreateDirectory(Path.Combine(user, ".staging", "abc"));
            var list = new PluginDiscoveryService().Discover(new PluginDiscoveryRoots(Path.Combine(root, "bundled"), user), PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App190);
            var d = Assert.Single(list);
            Assert.Equal(PluginState.NeedsReview, d.State);
            Assert.Empty(d.Diagnostics);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PhysicalFileSystem_SymlinkedPluginFolder_IsSkipped()
    {
        if (OperatingSystem.IsWindows()) return; // needs Developer Mode on Windows
        var root = Path.Combine(Path.GetTempPath(), "mdd-v190-disc-" + Guid.NewGuid().ToString("N"));
        try
        {
            var outside = Path.Combine(root, "outside");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "plugin.json"), Json(Minimal()));
            var user = Path.Combine(root, "plugins");
            Directory.CreateDirectory(user);
            Directory.CreateSymbolicLink(Path.Combine(user, "acme.sample"), outside);
            Assert.Empty(new PluginDiscoveryService().Discover(new PluginDiscoveryRoots(null, user), PluginStateSnapshot.Empty, PluginTierPolicy.Standalone, App190));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
