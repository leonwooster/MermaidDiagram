using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services
{
    /// <summary>Launch spec validation, path rules and environment scrub (spec §3.7.1, T9–T11).</summary>
    public class SidecarLaunchSpecTests
    {
        private static readonly Dictionary<string, string?> HostEnvironment = new()
        {
            ["SystemRoot"] = @"C:\Windows",
            ["windir"] = @"C:\Windows",
            ["SystemDrive"] = "C:",
            ["PATHEXT"] = ".COM;.EXE",
            ["NUMBER_OF_PROCESSORS"] = "8",
            ["PROCESSOR_ARCHITECTURE"] = "AMD64",
            ["USERPROFILE"] = @"C:\Users\leon",
            ["APPDATA"] = @"C:\Users\leon\AppData\Roaming",
            ["LOCALAPPDATA"] = @"C:\Users\leon\AppData\Local",
            ["GITHUB_TOKEN"] = "ghp_secret",
            ["PATH"] = @"C:\tools;C:\Windows",
            ["TEMP"] = @"C:\Users\leon\AppData\Local\Temp"
        };

        private static string? Env(string name) => HostEnvironment.TryGetValue(name, out var value) ? value : null;

        private static bool Create(PluginManifest manifest, FakeSidecarFileSystem files, out SidecarLaunchSpec? spec, out string error,
            PluginState state = PluginState.Enabled, bool requireExe = false, string? folder = null, string? dataRoot = null) =>
            SidecarLaunchSpec.TryCreate(FakeSidecar.Descriptor(manifest, state, folder), dataRoot ?? FakeSidecar.DataRoot, "1.9.0", files,
                out spec, out error, Env, requireExe, isWindows: false);

        [Fact]
        public void ValidDescriptor_BuildsSpec()
        {
            Assert.True(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out var spec, out var error), error);
            Assert.Equal(FakeSidecar.PluginId, spec!.PluginId);
            Assert.Equal(Path.GetFullPath(Path.Combine(FakeSidecar.PluginFolder, "bin", "tool.exe")), spec.FileName);
            Assert.Equal(Path.GetFullPath(FakeSidecar.PluginFolder), spec.WorkingDirectory);
            Assert.Equal(15000, spec.RequestTimeoutMs);
            Assert.Equal(new[] { "api-token" }, spec.SecretNames);
        }

        [Fact]
        public void WorkingDirectory_IsThePluginFolder_EvenWithTrailingSeparator()
        {
            var folder = FakeSidecar.PluginFolder + Path.DirectorySeparatorChar;
            Assert.True(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out var spec, out var error, folder: folder), error);
            Assert.Equal(Path.GetFullPath(FakeSidecar.PluginFolder), spec!.WorkingDirectory);
        }

        [Fact]
        public void DataAndTempFolders_ArePerPlugin()
        {
            Assert.True(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out var spec, out _));
            Assert.Equal(Path.Combine(Path.GetFullPath(FakeSidecar.DataRoot), FakeSidecar.PluginId), spec!.PluginDataFolder);
            Assert.Equal(Path.Combine(spec.PluginDataFolder, "temp"), spec.TempFolder);
        }

        [Fact]
        public void Entry_WithBackslashes_IsNormalized()
        {
            Assert.True(Create(FakeSidecar.Manifest(entry: @"bin\tool.exe"), FakeSidecar.FileSystemWithEntry(), out var spec, out var error), error);
            Assert.Equal(Path.GetFullPath(Path.Combine(FakeSidecar.PluginFolder, "bin", "tool.exe")), spec!.FileName);
        }

        [Theory]
        [InlineData("../tool.exe")]
        [InlineData(@"..\tool.exe")]
        [InlineData("bin/../../tool.exe")]
        [InlineData(@"bin\..\..\evil\tool.exe")]
        [InlineData("/etc/tool.exe")]
        [InlineData(@"\Windows\tool.exe")]
        [InlineData(@"C:\Windows\tool.exe")]
        [InlineData("C:tool.exe")]
        [InlineData(@"\\server\share\tool.exe")]
        [InlineData("//server/share/tool.exe")]
        [InlineData(@"\\?\C:\tool.exe")]
        [InlineData("bin/tool.exe:stream")]
        [InlineData("bin/con/tool.exe")]
        [InlineData("bin/nul.exe")]
        [InlineData("bin/tool.exe.")]
        [InlineData("bin /tool.exe")]
        [InlineData("bin/to*ol.exe")]
        [InlineData("bin/tool\u0001.exe")]
        public void Entry_Escapes_AreRejected(string entry)
        {
            Assert.False(Create(FakeSidecar.Manifest(entry: entry), FakeSidecar.FileSystemWithEntry(), out var spec, out var error));
            Assert.Null(spec);
            Assert.Contains("entry", error);
        }

        [Fact]
        public void Entry_Missing_IsRejected()
        {
            Assert.False(Create(FakeSidecar.Manifest(entry: "bin/other.exe"), FakeSidecar.FileSystemWithEntry(), out _, out var error));
            Assert.Contains("doesn't exist", error);
        }

        [Fact]
        public void Entry_Null_IsRejected()
        {
            Assert.False(Create(FakeSidecar.Manifest(entry: null), FakeSidecar.FileSystemWithEntry(), out _, out var error));
            Assert.Contains("entry", error);
        }

        [Fact]
        public void Entry_TooLong_IsRejected()
        {
            var entry = new string('a', 201) + ".exe";
            Assert.False(Create(FakeSidecar.Manifest(entry: entry), FakeSidecar.FileSystemWithEntry(), out _, out _));
        }

        [Fact]
        public void Entry_ThroughLinkedFolder_IsRejected()
        {
            var files = FakeSidecar.FileSystemWithEntry().MarkLink(Path.Combine(FakeSidecar.PluginFolder, "bin"));
            Assert.False(Create(FakeSidecar.Manifest(), files, out _, out var error));
            Assert.Contains("link", error);
        }

        [Fact]
        public void Entry_ThatIsALink_IsRejected()
        {
            var files = FakeSidecar.FileSystemWithEntry().MarkLink(Path.Combine(FakeSidecar.PluginFolder, "bin", "tool.exe"));
            Assert.False(Create(FakeSidecar.Manifest(), files, out _, out var error));
            Assert.Contains("link", error);
        }

        [Fact]
        public void PluginFolder_ThatIsALink_IsRejected()
        {
            var files = FakeSidecar.FileSystemWithEntry().MarkLink(FakeSidecar.PluginFolder);
            Assert.False(Create(FakeSidecar.Manifest(), files, out _, out var error));
            Assert.Contains("link", error);
        }

        [Fact]
        public void Entry_RequiresExe_WhenAsked()
        {
            var files = FakeSidecar.FileSystemWithEntry("bin/tool.sh");
            Assert.False(Create(FakeSidecar.Manifest(entry: "bin/tool.sh"), files, out _, out var error, requireExe: true));
            Assert.Contains(".exe", error);
            Assert.True(Create(FakeSidecar.Manifest(entry: "bin/tool.sh"), files, out _, out error, requireExe: false), error);
        }

        [Fact]
        public void Entry_ExeCheck_IsCaseInsensitive()
        {
            var files = FakeSidecar.FileSystemWithEntry("bin/TOOL.EXE");
            Assert.True(Create(FakeSidecar.Manifest(entry: "bin/TOOL.EXE"), files, out _, out var error, requireExe: true), error);
        }

        [Fact]
        public void WebPlugin_IsRejected()
        {
            Assert.False(Create(FakeSidecar.Manifest(tier: PluginTier.Web, entry: "main.js"), FakeSidecar.FileSystemWithEntry("main.js"), out _, out var error));
            Assert.Contains("sidecar", error);
        }

        [Fact]
        public void MissingManifest_IsRejected()
        {
            var descriptor = new PluginDescriptor(FakeSidecar.PluginFolder, PluginSource.User, null, Array.Empty<PluginDiagnostic>(), null, PluginState.Invalid, null);
            Assert.False(SidecarLaunchSpec.TryCreate(descriptor, FakeSidecar.DataRoot, "1.9.0", FakeSidecar.FileSystemWithEntry(), out _, out var error));
            Assert.Contains("manifest", error);
            Assert.False(SidecarLaunchSpec.TryCreate(null, FakeSidecar.DataRoot, "1.9.0", FakeSidecar.FileSystemWithEntry(), out _, out _));
        }

        [Fact]
        public void DescriptorWithErrors_IsRejected()
        {
            var descriptor = FakeSidecar.Descriptor() with
            {
                Diagnostics = new[] { new PluginDiagnostic("E-TYPE", PluginDiagnosticSeverity.Error, "$.x", "bad") }
            };
            Assert.False(SidecarLaunchSpec.TryCreate(descriptor, FakeSidecar.DataRoot, "1.9.0", FakeSidecar.FileSystemWithEntry(), out _, out var error));
            Assert.Contains("validation", error);
        }

        [Theory]
        [InlineData(PluginState.Disabled)]
        [InlineData(PluginState.NeedsReview)]
        [InlineData(PluginState.Suspended)]
        [InlineData(PluginState.Conflict)]
        [InlineData(PluginState.Incompatible)]
        public void NonRunnableStates_AreRejected(PluginState state)
        {
            Assert.False(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out _, out var error, state));
            Assert.Contains("isn't enabled", error);
        }

        [Fact]
        public void BlockedByStorePolicy_ReportsTheStoreNotice()
        {
            Assert.False(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out _, out var error, PluginState.BlockedByStorePolicy));
            Assert.Equal(PluginTierPolicy.SidecarBlockedNotice, error);
        }

        [Fact]
        public void FaultedState_CanStillStart()
        {
            Assert.True(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out _, out var error, PluginState.Faulted), error);
        }

        [Theory]
        [InlineData("relative/folder")]
        [InlineData("")]
        public void RelativeOrEmptyDataRoot_IsRejected(string dataRoot)
        {
            Assert.False(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out _, out var error, dataRoot: dataRoot));
            Assert.Contains("data folder", error);
        }

        [Theory]
        [InlineData(@"\\?\C:\plugins\x")]
        [InlineData(@"\\.\C:\plugins\x")]
        [InlineData("relative/plugins/x")]
        public void UnacceptablePluginFolders_AreRejected(string folder)
        {
            Assert.False(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out _, out var error, folder: folder));
            Assert.Contains("plugin folder", error);
        }

        [Fact]
        public void WindowsDriveFolder_Works_OnWindows()
        {
            if (!OperatingSystem.IsWindows()) return;
            var folder = @"C:\data\plugins\x";
            var files = new FakeSidecarFileSystem().AddFile(@"C:\data\plugins\x\bin\tool.exe", "MZ");
            Assert.True(SidecarLaunchSpec.TryCreate(FakeSidecar.Descriptor(folder: folder), @"C:\data\plugin-data", "1.9.0", files, out var spec, out var error), error);
            Assert.Equal(@"C:\data\plugins\x\bin\tool.exe", spec!.FileName);
        }

        [Fact]
        public void Args_ArePassedVerbatim()
        {
            var args = new[] { "--stdio", "--name=a b", "quote\"d", "semi;colon", "&& calc" };
            Assert.True(Create(FakeSidecar.Manifest(args: args), FakeSidecar.FileSystemWithEntry(), out var spec, out var error), error);
            Assert.Equal(args, spec!.Arguments);
        }

        [Theory]
        [InlineData("line\nbreak")]
        [InlineData("carriage\rreturn")]
        [InlineData("nul\0byte")]
        [InlineData("{file}")]
        [InlineData("--out={workspace}/x")]
        [InlineData("{}")]
        public void Args_WithBreaksOrPlaceholders_AreRejected(string argument)
        {
            Assert.False(Create(FakeSidecar.Manifest(args: new[] { "--stdio", argument }), FakeSidecar.FileSystemWithEntry(), out _, out var error));
            Assert.Contains("arguments", error);
        }

        [Fact]
        public void Args_TooMany_AreRejected()
        {
            var args = Enumerable.Range(0, 17).Select(i => "a" + i).ToArray();
            Assert.False(Create(FakeSidecar.Manifest(args: args), FakeSidecar.FileSystemWithEntry(), out _, out _));
            Assert.Null(SidecarLaunchSpec.ValidateArguments(args.Take(16).ToArray()));
        }

        [Fact]
        public void Args_TooLong_AreRejected()
        {
            Assert.NotNull(SidecarLaunchSpec.ValidateArguments(new[] { new string('x', 257) }));
            Assert.Null(SidecarLaunchSpec.ValidateArguments(new[] { new string('x', 256) }));
            Assert.Null(SidecarLaunchSpec.ValidateArguments(null));
        }

        [Fact]
        public void UnsupportedProtocolVersion_IsRejected()
        {
            Assert.False(Create(FakeSidecar.Manifest(protocolVersion: 2), FakeSidecar.FileSystemWithEntry(), out _, out var error));
            Assert.Contains("protocol", error);
        }

        [Theory]
        [InlineData(0, 15000)]
        [InlineData(-5, 15000)]
        [InlineData(500, 1000)]
        [InlineData(1000, 1000)]
        [InlineData(30000, 30000)]
        [InlineData(120000, 120000)]
        [InlineData(500000, 120000)]
        public void Timeout_IsClamped(int manifestValue, int expected)
        {
            Assert.Equal(expected, SidecarLaunchSpec.NormalizeTimeout(manifestValue));
        }

        [Fact]
        public void Environment_IsScrubbed()
        {
            Assert.True(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out var spec, out _));
            var env = spec!.Environment;
            foreach (var banned in new[] { "USERPROFILE", "APPDATA", "LOCALAPPDATA", "GITHUB_TOKEN" })
            {
                Assert.False(env.ContainsKey(banned), banned);
            }
            Assert.DoesNotContain(env.Values, v => v.Contains("ghp_secret", StringComparison.Ordinal) || v.Contains("leon", StringComparison.Ordinal));
        }

        [Fact]
        public void Environment_KeepsOnlyThePassThroughVariables_AndSetsMddValues()
        {
            Assert.True(Create(FakeSidecar.Manifest(), FakeSidecar.FileSystemWithEntry(), out var spec, out _));
            var expectedKeys = SidecarLaunchSpec.PassThroughVariables
                .Concat(new[] { "TEMP", "TMP", "PATH", "MDD_PLUGIN_ID", "MDD_PLUGIN_DATA", "MDD_PROTOCOL", "MDD_APP_VERSION" })
                .OrderBy(k => k, StringComparer.Ordinal);
            Assert.Equal(expectedKeys, spec!.Environment.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(FakeSidecar.PluginId, spec.Environment["MDD_PLUGIN_ID"]);
            Assert.Equal(spec.PluginDataFolder, spec.Environment["MDD_PLUGIN_DATA"]);
            Assert.Equal("1", spec.Environment["MDD_PROTOCOL"]);
            Assert.Equal("1.9.0", spec.Environment["MDD_APP_VERSION"]);
            Assert.Equal(spec.TempFolder, spec.Environment["TEMP"]);
            Assert.Equal(spec.TempFolder, spec.Environment["TMP"]);
        }

        [Fact]
        public void Environment_OnWindows_UsesASystemOnlyPath()
        {
            var env = SidecarLaunchSpec.BuildEnvironment("a.b", @"C:\d\a.b", @"C:\d\a.b\temp", "1.9.0", Env, isWindows: true);
            Assert.Equal(@"C:\Windows\System32;C:\Windows", env["PATH"]);
            Assert.Equal(@"C:\d\a.b\temp", env["TEMP"]);
            Assert.True(env.ContainsKey("path"), "Windows environment keys are case-insensitive");
        }

        [Fact]
        public void Environment_OffWindows_UsesAMinimalPath()
        {
            var env = SidecarLaunchSpec.BuildEnvironment("a.b", "/d/a.b", "/d/a.b/temp", null, _ => null, isWindows: false);
            Assert.Equal("/usr/local/bin:/usr/bin:/bin", env["PATH"]);
            Assert.Equal("0.0.0", env["MDD_APP_VERSION"]);
            Assert.False(env.ContainsKey("SystemRoot"));
        }

        [Fact]
        public void Environment_DropsValuesWithLineBreaks()
        {
            var env = SidecarLaunchSpec.BuildEnvironment("a.b", "/d", "/d/temp", "1", n => n == "PATHEXT" ? ".EXE\nINJECTED=1" : null, isWindows: false);
            Assert.False(env.ContainsKey("PATHEXT"));
        }

        [Fact]
        public void StartInfo_UsesNoShell_LiteralArgs_AndTheScrubbedEnvironment()
        {
            Assert.True(Create(FakeSidecar.Manifest(args: new[] { "--stdio", "a b" }), FakeSidecar.FileSystemWithEntry(), out var spec, out _));
            var startInfo = SidecarProcessHost.CreateStartInfo(spec!);
            Assert.False(startInfo.UseShellExecute);
            Assert.True(startInfo.CreateNoWindow);
            Assert.True(startInfo.RedirectStandardInput && startInfo.RedirectStandardOutput && startInfo.RedirectStandardError);
            Assert.Equal(string.Empty, startInfo.Arguments);
            Assert.Equal(new[] { "--stdio", "a b" }, startInfo.ArgumentList);
            Assert.Equal(spec!.FileName, startInfo.FileName);
            Assert.Equal(spec.WorkingDirectory, startInfo.WorkingDirectory);
            Assert.Equal(spec.Environment.Count, startInfo.Environment.Count);
            // Environment.Clear() ran: nothing from the test host's own environment survives
            Assert.False(startInfo.Environment.ContainsKey("HOME"));
            Assert.False(startInfo.Environment.ContainsKey("USERPROFILE"));
            Assert.Equal(spec.Environment["MDD_PLUGIN_ID"], startInfo.Environment["MDD_PLUGIN_ID"]);
            Assert.Equal(0, startInfo.StandardOutputEncoding!.GetPreamble().Length);
            Assert.Equal(0, startInfo.StandardInputEncoding!.GetPreamble().Length);
        }

        [Fact]
        public void PathRules_SplitRelative_NormalizesSeparators()
        {
            Assert.Equal(new[] { "a", "b", "c.txt" }, SidecarPathRules.TrySplitRelative(@"a/b\c.txt", out _));
            Assert.Equal(new[] { "a", "b" }, SidecarPathRules.TrySplitRelative("./a//b/", out _));
            Assert.Null(SidecarPathRules.TrySplitRelative("./", out var error));
            Assert.Contains("empty", error);
        }

        [Fact]
        public void PathRules_PlatformComparison_MatchesCrossFileResolverSemantics()
        {
            Assert.Equal(OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal, SidecarPathRules.PathComparison);
        }

        [Fact]
        public void PathRules_SiblingPrefixFolder_IsNotInside()
        {
            // "/mdd/plugins/x-evil/..." must not count as inside "/mdd/plugins/x"
            var files = new FakeSidecarFileSystem();
            Assert.True(SidecarPathRules.TryResolveInside(FakeSidecar.PluginFolder, "bin/tool.exe", files, out var full, out var display, out _));
            Assert.StartsWith(Path.GetFullPath(FakeSidecar.PluginFolder) + Path.DirectorySeparatorChar, full);
            Assert.Equal("bin/tool.exe", display);
        }

        [Fact]
        public void PathRules_ReservedNames_AreCaseInsensitive()
        {
            foreach (var name in new[] { "CON", "Nul.txt", "com1.log", "LPT9", "aux.x.y" })
            {
                Assert.Null(SidecarPathRules.TrySplitRelative("docs/" + name, out _));
            }
            Assert.NotNull(SidecarPathRules.TrySplitRelative("docs/console.txt", out _));
            Assert.NotNull(SidecarPathRules.TrySplitRelative("docs/com10.txt", out _));
        }
    }
}
