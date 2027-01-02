using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The app version lives in three places (installer, csproj, MSIX manifest) plus the readme's
/// "What's new" and the update checker's fallback; they must agree, and the installer must keep
/// the user's Data folder on upgrade.
/// </summary>
public class VersionConsistencyTests
{
    private const string ExpectedVersion = "2.1.0";

    [Fact]
    public void Installer_MyAppVersion_Is_2_1_0()
    {
        Assert.Equal(ExpectedVersion, ReadInstallerVersion());
    }

    [Fact]
    public void Csproj_Version_AssemblyVersion_FileVersion_Match()
    {
        var project = XDocument.Load(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        string? Property(string name) => project.Descendants(name).Select(e => e.Value.Trim()).FirstOrDefault();

        Assert.Equal(ExpectedVersion, Property("Version"));
        Assert.Equal(ExpectedVersion + ".0", Property("AssemblyVersion"));
        Assert.Equal(ExpectedVersion + ".0", Property("FileVersion"));
    }

    [Fact]
    public void CliCsproj_Version_MatchesAppProject()
    {
        // v2.1.0: mermaid-diagram-cli ships in lockstep with the app (AppVersionInfo fallback included)
        var cli = XDocument.Load(FindRepoFile("MermaidDiagramCli", "MermaidDiagramCli.csproj"));
        string? Property(string name) => cli.Descendants(name).Select(e => e.Value.Trim()).FirstOrDefault();

        Assert.Equal(ExpectedVersion, Property("Version"));
        Assert.Equal(ExpectedVersion + ".0", Property("AssemblyVersion"));
        Assert.Equal(ExpectedVersion + ".0", Property("FileVersion"));
        Assert.Equal(ExpectedVersion, MermaidDiagramApp.Services.AppVersionInfo.FallbackVersion);
    }

    [Fact]
    public void Manifest_IdentityVersion_MatchesMajorMinorBuild()
    {
        var manifest = XDocument.Load(FindRepoFile("MermaidDiagramApp", "Package.appxmanifest"));
        var identity = manifest.Descendants().First(e => e.Name.LocalName == "Identity");
        var version = Version.Parse(identity.Attribute("Version")!.Value);

        Assert.Equal(ExpectedVersion, $"{version.Major}.{version.Minor}.{version.Build}");
    }

    [Fact]
    public void AllThreeSources_Agree()
    {
        var installer = ReadInstallerVersion();
        var project = XDocument.Load(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"))
            .Descendants("Version").First().Value.Trim();
        var manifestVersion = Version.Parse(XDocument.Load(FindRepoFile("MermaidDiagramApp", "Package.appxmanifest"))
            .Descendants().First(e => e.Name.LocalName == "Identity").Attribute("Version")!.Value);

        Assert.Equal(installer, project);
        Assert.Equal(installer, $"{manifestVersion.Major}.{manifestVersion.Minor}.{manifestVersion.Build}");
    }

    [Fact]
    public void Readme_HasWhatsNewForThisVersion()
    {
        var readme = File.ReadAllText(FindRepoFile(string.Empty, "readme.md"));

        Assert.Contains($"What's new in {ExpectedVersion}", readme);
    }

    [Fact]
    public void AppUpdateService_FallbackVersion_MatchesProjectVersion()
    {
        // Used for the GitHub User-Agent / "You're up to date" when the assembly version is unavailable
        Assert.Equal(ExpectedVersion, MermaidDiagramApp.Services.AppUpdateService.FallbackCurrentVersion);
        Assert.Equal($"MermaidDiagramApp/{ExpectedVersion}", MermaidDiagramApp.Services.AppUpdateService.GetUserAgent(ExpectedVersion));
    }

    [Fact]
    public void AboutDialog_ShowsMajorMinorBuild()
    {
        var source = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.Export.cs"));

        Assert.Contains("versionString = $\"Version {version.Major}.{version.Minor}.{version.Build}\";", source);
        Assert.Contains("versionString = $\"Version {asmVersion.Major}.{asmVersion.Minor}.{asmVersion.Build}\";", source);
    }

    [Fact]
    public void Installer_StillExcludesDataFolder_AndVersionedOutputName()
    {
        var iss = File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss"));

        Assert.Matches(new Regex(@"Source:\s*""\{#SourceDir\}\\\*"";.*Excludes:\s*""\\Data,\\Data\\\*"""), iss);
        Assert.Contains("OutputBaseFilename=MermaidDiagramApp-Setup-{#MyAppVersion}", iss);
        Assert.Contains("AppVersion={#MyAppVersion}", iss);
        Assert.Contains("VersionInfoVersion={#MyAppVersion}", iss);
        // Same AppId as earlier releases, so 1.9.0 upgrades in place (and keeps Data)
        Assert.Contains("AppId={{8F3D2A14-6C5E-4B9A-9E21-MERMAIDDIAGRAM01}", iss);
    }

    private static string ReadInstallerVersion()
    {
        var iss = File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss"));
        var match = Regex.Match(iss, @"^#define\s+MyAppVersion\s+""([^""]+)""", RegexOptions.Multiline);
        Assert.True(match.Success, "MyAppVersion not found in the installer script");
        return match.Groups[1].Value;
    }

    private static string FindRepoFile(string folder, string fileName)
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, folder, fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new FileNotFoundException($"Could not find {folder}/{fileName}");
    }
}
