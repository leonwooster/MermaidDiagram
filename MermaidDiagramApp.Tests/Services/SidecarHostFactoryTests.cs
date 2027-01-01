using System;
using System.Linq;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services
{
    /// <summary>Store-edition gating of sidecars (C10, T23): packaged → <see cref="DisabledSidecarHost"/>, never a process.</summary>
    public class SidecarHostFactoryTests
    {
        private static SidecarHostOptions Options(FakeSidecarFileSystem? files = null) => new()
        {
            PluginDataRoot = FakeSidecar.DataRoot,
            AppVersion = "1.9.0",
            FileSystem = files ?? FakeSidecar.FileSystemWithEntry(),
            RequireExeExtension = false,
            SessionDefaults = FakeSidecar.FastOptions()
        };

        [Fact]
        public void Packaged_DistributionPolicy_GivesTheDisabledHost()
        {
            using var host = SidecarHostFactory.Create(new DistributionPolicy(IsPackaged: true), Options(), launcher: new FakeProcessLauncher());
            Assert.IsType<DisabledSidecarHost>(host);
            Assert.False(host.IsEnabled);
        }

        [Fact]
        public void Standalone_DistributionPolicy_GivesTheRealHost()
        {
            using var host = SidecarHostFactory.Create(new DistributionPolicy(IsPackaged: false), Options(), launcher: new FakeProcessLauncher());
            Assert.IsType<SidecarHost>(host);
            Assert.True(host.IsEnabled);
            Assert.Null(host.DisabledReason);
        }

        [Fact]
        public void TierPolicy_Overload_GatesTheSameWay()
        {
            using var store = SidecarHostFactory.Create(PluginTierPolicy.MicrosoftStore, Options());
            using var standalone = SidecarHostFactory.Create(PluginTierPolicy.Standalone, Options(), launcher: new FakeProcessLauncher());
            Assert.IsType<DisabledSidecarHost>(store);
            Assert.IsType<SidecarHost>(standalone);
        }

        [Fact]
        public void RawFlag_Overload_GatesTheSameWay()
        {
            Assert.IsType<DisabledSidecarHost>(SidecarHostFactory.Create(false, Options()));
            using var host = SidecarHostFactory.Create(true, Options(), launcher: new FakeProcessLauncher());
            Assert.IsType<SidecarHost>(host);
        }

        [Fact]
        public void NullPolicies_Throw()
        {
            Assert.Throws<ArgumentNullException>(() => SidecarHostFactory.Create((DistributionPolicy)null!, Options()));
            Assert.Throws<ArgumentNullException>(() => SidecarHostFactory.Create((PluginTierPolicy)null!, Options()));
        }

        [Fact]
        public void DisabledHost_ExplainsTheStoreEdition()
        {
            var host = new DisabledSidecarHost();
            Assert.Equal(PluginTierPolicy.SidecarBlockedNotice, host.DisabledReason);
            Assert.Equal(SidecarHostFactory.StoreEditionMessage, host.DisabledReason);
            Assert.Contains("Microsoft Store edition", host.DisabledReason);
            Assert.Equal("custom", new DisabledSidecarHost("custom").DisabledReason);
        }

        [Fact]
        public async Task DisabledHost_NeverLaunches_EvenForAnEnabledPlugin()
        {
            var launcher = new FakeProcessLauncher();
            using var host = SidecarHostFactory.Create(new DistributionPolicy(true), Options(), launcher: launcher);
            // plugins-state.json may say Enabled; the Store host still refuses (defence in depth)
            var result = await host.InvokeAsync(FakeSidecar.Descriptor(state: PluginState.Enabled), "importer/import", new { id = "imp" })
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(SidecarErrorCodes.Disabled, result.Error!.Code);
            Assert.Equal(PluginTierPolicy.SidecarBlockedNotice, result.Error.Message);
            Assert.Empty(launcher.Launches);
        }

        [Fact]
        public async Task DisabledHost_LifecycleCalls_AreHarmlessNoOps()
        {
            var host = new DisabledSidecarHost();
            host.Faulted += (_, _) => throw new InvalidOperationException("never raised");
            Assert.Empty(host.RunningPluginIds);
            Assert.Equal(SidecarSessionState.NotStarted, host.GetState(FakeSidecar.PluginId));
            await host.StopAsync(FakeSidecar.PluginId);
            host.Kill(FakeSidecar.PluginId);
            host.KillAll();
            host.ResetFaults(FakeSidecar.PluginId);
            Assert.Equal(0, await host.StopIdleAsync());
            host.Dispose();
        }

        [Fact]
        public async Task StandaloneHost_StillRefuses_ADescriptorBlockedByStorePolicy()
        {
            var launcher = new FakeProcessLauncher();
            using var host = SidecarHostFactory.Create(new DistributionPolicy(false), Options(), launcher: launcher);
            var result = await host.InvokeAsync(FakeSidecar.Descriptor(state: PluginState.BlockedByStorePolicy), "importer/import", new { id = "imp" })
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(SidecarErrorCodes.Disabled, result.Error!.Code);
            Assert.Empty(launcher.Launches);
        }

        [Fact]
        public async Task StandaloneHost_RunsAnEnabledSidecar()
        {
            var launcher = new FakeProcessLauncher { Configure = p => p.Responders["importer/import"] = _ => new { mermaid = "ok" } };
            using var host = SidecarHostFactory.Create(new DistributionPolicy(false), Options(), launcher: launcher);
            var result = await host.InvokeAsync(FakeSidecar.Descriptor(), "importer/import", new { id = "imp" }).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.Single(launcher.Launches);
        }

        [Fact]
        public void LaunchSpec_ForABlockedPlugin_IsRefusedToo()
        {
            Assert.False(SidecarLaunchSpec.TryCreate(FakeSidecar.Descriptor(state: PluginState.BlockedByStorePolicy), FakeSidecar.DataRoot, "1.9.0",
                FakeSidecar.FileSystemWithEntry(), out var spec, out var error, requireExeExtension: false));
            Assert.Null(spec);
            Assert.Equal(SidecarHostFactory.StoreEditionMessage, error);
        }

        [Fact]
        public void SystemLauncher_DefaultsToTheOneGigabyteJobLimit()
        {
            Assert.Equal(SidecarJobObject.DefaultProcessMemoryLimitBytes, new SystemProcessLauncher().JobMemoryLimitBytes);
            Assert.Equal(123L, new SystemProcessLauncher(123).JobMemoryLimitBytes);
        }
    }
}
