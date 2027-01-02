using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.1 engine isolation (spec §1.1–§1.4, C1, C2): every <c>Services/Engine/**</c> file and every CLI core file is
/// pure net8.0 (no WinRT, no native interop, no app-state singletons, no network, System.Math only), and the CLI
/// project, manifest and solution entry have the pinned shape.
/// </summary>
public class V210EngineIsolationTests
{
    private static string RepoRoot => Path.GetDirectoryName(Path.GetDirectoryName(PackageManifestTests.FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"))!)!;
    private static string AppDir => Path.Combine(RepoRoot, "MermaidDiagramApp");
    private static string EngineDir => Path.Combine(AppDir, "Services", "Engine");
    private static string CliDir => Path.GetDirectoryName(PackageManifestTests.FindRepoFile("MermaidDiagramCli", "MermaidDiagramCli.csproj"))!;

    /// <summary>Engine sources, skipping any local scratch folder whose name starts with '_' (never merged).</summary>
    public static IReadOnlyList<string> EngineFiles() =>
        Directory.GetFiles(EngineDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(EngineDir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s.StartsWith("_", StringComparison.Ordinal)))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

    private static readonly Regex CompileInclude = new("<Compile\\s+Include=\"(?<path>[^\"]+)\"", RegexOptions.Compiled);

    public static IReadOnlyList<string> CoreFiles()
    {
        var props = File.ReadAllText(Path.Combine(CliDir, "CoreFiles.props"));
        return CompileInclude.Matches(props).Select(m => m.Groups["path"].Value).ToList();
    }

    private static string CoreFullPath(string include) => Path.GetFullPath(Path.Combine(CliDir, include.Replace('\\', Path.DirectorySeparatorChar)));

    /// <summary>Source without comments and string literals, so documentation may mention forbidden APIs.</summary>
    private static string Code(string path)
    {
        var text = File.ReadAllText(path);
        text = Regex.Replace(text, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"//[^\n]*", " ");
        text = Regex.Replace(text, "@\"(?:[^\"]|\"\")*\"", "\"\"");
        text = Regex.Replace(text, "\"(?:[^\"\\\\\\n]|\\\\.)*\"", "\"\"");
        return text;
    }

    private static IEnumerable<string> Scanned() => EngineFiles().Concat(CoreFiles().Select(CoreFullPath));

    private static void AssertNone(IEnumerable<string> files, string pattern, string what)
    {
        var regex = new Regex(pattern);
        var hits = files.Where(f => regex.IsMatch(Code(f))).Select(f => Path.GetRelativePath(RepoRoot, f)).ToList();
        Assert.True(hits.Count == 0, $"{what} in: {string.Join(", ", hits)}");
    }

    [Fact]
    public void EngineFolder_HasFiles_InTheFlatServicesNamespace()
    {
        var files = EngineFiles();
        Assert.NotEmpty(files);
        foreach (var f in files) Assert.Contains("namespace MermaidDiagramApp.Services", File.ReadAllText(f));
    }

    [Fact]
    public void Engine_AndCoreFiles_HaveNoWinRt() =>
        AssertNone(Scanned(), @"\b(Windows\.(Storage|ApplicationModel|UI|Graphics|System|Security\.Credentials)|Microsoft\.UI|Microsoft\.Web\.WebView2|WinRT)\b", "WinRT/WebView2");

    [Fact]
    public void Engine_AndCoreFiles_HaveNoNativeInteropOrAppState() =>
        AssertNone(Scanned(), @"\b(DllImport|LibraryImport|AppEnvironment|AppStoragePaths\.Current|DistributionPolicy\.Current|PortableKeyValueStore)\b", "native interop / app state");

    [Fact]
    public void Engine_HasNoNetwork() =>
        AssertNone(EngineFiles(), @"\b(HttpClient|HttpMessageHandler|WebRequest|WebClient|Socket|TcpClient|UdpClient|ClientWebSocket)\b|\bDns\.", "network API");

    [Fact]
    public void Engine_UsesSystemMathOnly() => AssertNone(EngineFiles(), @"(?<![\w.])Math\.", "bare Math.");

    [Fact]
    public void Engine_StartsProcessesOnlyInTheHeadlessRenderer()
    {
        var allowed = Path.Combine(EngineDir, "Cli", "HeadlessBrowserRenderer.cs");
        AssertNone(EngineFiles().Where(f => !string.Equals(f, allowed, StringComparison.Ordinal)), @"\bProcessStartInfo\b|\bProcess\.Start\b|\bnew\s+Process\b", "process launch");
        Assert.Contains("ArgumentList", File.ReadAllText(allowed));
        Assert.Contains("UseShellExecute = false", File.ReadAllText(allowed));
        Assert.Contains("entireProcessTree: true", File.ReadAllText(allowed));
    }

    [Fact]
    public void HeadlessRenderer_BlocksDns() =>
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND", File.ReadAllText(Path.Combine(EngineDir, "Cli", "HeadlessBrowserRenderer.cs")));

    [Fact]
    public void CoreFiles_AllExist_AndAreUnique()
    {
        var files = CoreFiles();
        Assert.True(files.Count >= 60, $"only {files.Count} core files");
        Assert.Equal(files.Count, files.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var f in files)
        {
            Assert.StartsWith("..\\MermaidDiagramApp\\", f);
            Assert.True(File.Exists(CoreFullPath(f)), "missing core file " + f);
        }
    }

    [Theory]
    [InlineData("BatchExportService.cs")]
    [InlineData("AppUpdateService.cs")]
    [InlineData("MermaidThemeConfigBuilder.cs")]
    [InlineData("AppThemeService.cs")]
    [InlineData("ThemePresetService.cs")]
    [InlineData("AppStoragePaths.cs")]
    [InlineData("AppEnvironment.cs")]
    [InlineData("DistributionPolicy.cs")]
    [InlineData("PortableKeyValueStore.cs")]
    [InlineData("PublishHttpClientBase.cs")]
    [InlineData("SessionService.cs")]
    [InlineData("TabState.cs")]
    public void CoreFiles_NeverLinkTheAppStateGraph(string fileName) =>
        Assert.DoesNotContain(CoreFiles(), f => f.EndsWith("\\" + fileName, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void CoreFiles_NeverLinkExportSecretsPublishClientsOrLogging()
    {
        foreach (var f in CoreFiles())
        {
            Assert.DoesNotContain("\\Services\\Export\\", f);
            Assert.DoesNotContain("SecretStore", f);
            Assert.DoesNotContain("Dpapi", f);
            Assert.False(f.EndsWith("PublishClient.cs", StringComparison.Ordinal), f);
            if (f.Contains("\\Logging\\", StringComparison.Ordinal)) Assert.EndsWith("\\Logging\\LogSanitizer.cs", f);
            Assert.DoesNotContain("\\Engine\\", f); // engine files come from the glob
        }
    }

    [Fact]
    public void CoreFiles_IncludeTheEdgeCutAdditions()
    {
        var files = CoreFiles();
        foreach (var name in new[] { "MermaidDiagramIndexService.cs", "PrDiffReportBuilder.cs", "PrDiffHighlightBuilder.cs", "PrDiffCliOutput.cs" })
            Assert.Contains(files, f => f.EndsWith("\\Services\\" + name, StringComparison.Ordinal));
    }

    private static XDocument CliProject => XDocument.Load(Path.Combine(CliDir, "MermaidDiagramCli.csproj"));

    private static string Prop(XDocument doc, string name) => doc.Descendants(name).First().Value.Trim();

    [Fact]
    public void CliProject_HasThePinnedShape()
    {
        var p = CliProject;
        Assert.Equal("Exe", Prop(p, "OutputType"));
        Assert.Equal("net8.0", Prop(p, "TargetFramework"));
        Assert.Equal("mermaid-diagram-cli", Prop(p, "AssemblyName"));
        Assert.Equal("AnyCPU", Prop(p, "PlatformTarget"));
        Assert.Equal("disable", Prop(p, "ImplicitUsings"));
        Assert.Equal("false", Prop(p, "EnableDefaultCompileItems"));
        Assert.Equal("enable", Prop(p, "Nullable"));
        Assert.Equal("true", Prop(p, "PackAsTool"));
        Assert.Equal("mermaid-diagram-cli", Prop(p, "ToolCommandName"));
        Assert.Equal("MermaidDiagram.Cli", Prop(p, "PackageId"));
        var includes = p.Descendants("Compile").Select(c => (string?)c.Attribute("Include")).ToList();
        Assert.Contains("Program.cs", includes);
        Assert.Contains("..\\MermaidDiagramApp\\Services\\Engine\\**\\*.cs", includes);
        Assert.Contains(p.Descendants("Import"), i => (string?)i.Attribute("Project") == "CoreFiles.props");
    }

    [Fact]
    public void CliProject_VersionMatchesTheApp()
    {
        var app = XDocument.Load(Path.Combine(AppDir, "MermaidDiagramApp.csproj"));
        var version = Prop(app, "Version");
        var cli = CliProject;
        Assert.Equal(version, Prop(cli, "Version"));
        Assert.Equal(version + ".0", Prop(cli, "AssemblyVersion"));
        Assert.Equal(version + ".0", Prop(cli, "FileVersion"));
    }

    [Fact]
    public void CliProject_OnlyReferencesMarkdig_AndShipsTheAssets()
    {
        var p = CliProject;
        var packages = p.Descendants("PackageReference").Select(r => (string?)r.Attribute("Include")).ToList();
        Assert.Equal(new[] { "Markdig" }, packages);
        Assert.Empty(p.Descendants("ProjectReference"));
        var nones = p.Descendants("None").Select(n => (string?)n.Attribute("Include")).ToList();
        foreach (var asset in new[] { "mermaid.min.js", "mermaid-version.txt", "mermaidlint.schema.json" })
        {
            Assert.Contains("..\\MermaidDiagramApp\\Assets\\" + asset, nones);
            Assert.True(File.Exists(Path.Combine(AppDir, "Assets", asset)), "missing asset " + asset);
        }
    }

    [Fact]
    public void Program_IsAThinShimOverCliApplication()
    {
        var program = File.ReadAllText(Path.Combine(CliDir, "Program.cs"));
        Assert.Contains("CliApplication.RunAsync(args, Console.Out, Console.Error, CliEnvironment.CreateDefault(AppContext.BaseDirectory), cts.Token)", program);
        Assert.Contains("Console.CancelKeyPress", program);
        Assert.True(program.Split('\n').Length <= 25, "Program.cs should stay a shim; put logic in Services/Engine/Cli");
        Assert.Single(Directory.GetFiles(CliDir, "*.cs", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public void AppAndTests_DoNotReferenceTheCli()
    {
        Assert.DoesNotContain("MermaidDiagramCli", File.ReadAllText(Path.Combine(AppDir, "MermaidDiagramApp.csproj")));
        var tests = Path.Combine(RepoRoot, "MermaidDiagramApp.Tests", "MermaidDiagramApp.Tests.csproj");
        if (File.Exists(tests)) Assert.DoesNotContain("MermaidDiagramCli", File.ReadAllText(tests));
    }

    [Fact]
    public void Solution_ContainsTheCli_MappedToAnyCpu_WithoutDeploy()
    {
        var sln = File.ReadAllText(Path.Combine(AppDir, "MermaidDiagramApp.sln"));
        var m = Regex.Match(sln, "Project\\(\"\\{[0-9A-F-]+\\}\"\\) = \"MermaidDiagramCli\", \"\\.\\.\\\\MermaidDiagramCli\\\\MermaidDiagramCli\\.csproj\", \"(?<guid>\\{[0-9A-Fa-f-]+\\})\"");
        Assert.True(m.Success, "MermaidDiagramCli project entry missing from the solution");
        var guid = m.Groups["guid"].Value;
        var lines = sln.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith(guid + ".", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(16, lines.Count);
        Assert.All(lines, l => Assert.EndsWith("|Any CPU", l.TrimEnd('\r')));
        Assert.DoesNotContain(lines, l => l.Contains("Deploy.0", StringComparison.Ordinal));
        foreach (var config in new[] { "Debug", "Release" })
        foreach (var platform in new[] { "ARM64", "x64", "x86", "Any CPU" })
        {
            Assert.Contains(lines, l => l.StartsWith($"{guid}.{config}|{platform}.ActiveCfg = {config}|Any CPU", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(lines, l => l.StartsWith($"{guid}.{config}|{platform}.Build.0 = {config}|Any CPU", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void CliLogic_LivesInTheAppTree()
    {
        foreach (var name in new[] { "CliApplication.cs", "CliArguments.cs", "CliExitCodes.cs", "SarifWriter.cs", "CliTextFormatter.cs",
                     "HeadlessBrowserLocator.cs", "HeadlessBrowserRenderer.cs", "CliFileSystem.cs" })
            Assert.True(File.Exists(Path.Combine(EngineDir, "Cli", name)), name);
        foreach (var name in new[] { "ValidateCommand.cs", "LintCommand.cs", "DiffCommand.cs", "WorkspaceCheckCommand.cs", "BatchExportCommand.cs", "VersionCommand.cs" })
            Assert.True(File.Exists(Path.Combine(EngineDir, "Cli", "CliCommands", name)), name);
    }
}
