using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.9 packaging scripts and docs (spec §6.4–§6.6, C17, C19, C29): build-msix.ps1 builds an unsigned
/// StoreUpload bundle and never leaves Partner Center values in the manifest, the asset generator has a
/// --check mode, the submission doc covers every required section, and bundled plugins ship with both editions.
/// </summary>
public class BuildScriptsTests
{
    private static string Read(string folder, string file) => File.ReadAllText(PackageManifestTests.FindRepoFile(folder, file));

    private static string BuildMsix => Read("scripts", "build-msix.ps1");

    [Theory]
    [InlineData("UapAppxPackageBuildMode=StoreUpload")]
    [InlineData("GenerateAppInstallerFile=false")]
    [InlineData("WindowsAppSDKSelfContained=$selfContained")]
    [InlineData("PublishTrimmed=false")]
    [InlineData("AppxPackageSigningEnabled=false")]
    [InlineData("AppxBundle=Never")]
    [InlineData("AppxSymbolPackageEnabled=true")]
    [InlineData("MermaidDiagramApp.csproj")]
    public void BuildMsix_PassesTheStoreBuildProperties(string literal)
    {
        Assert.Contains(literal, BuildMsix);
    }

    [Fact]
    public void BuildMsix_IsFrameworkDependentByDefault()
    {
        Assert.Matches(new Regex(@"\$selfContained = if \(\$SelfContained\) \{ 'true' \} else \{ 'false' \}"), BuildMsix);
    }

    [Fact]
    public void BuildMsix_RestoresTheManifestInFinally()
    {
        var script = BuildMsix;
        var finallyIndex = script.LastIndexOf("finally", StringComparison.Ordinal);

        Assert.Contains("Package.appxmanifest.bak", script);
        Assert.True(finallyIndex > 0);
        Assert.Contains("Restore-Manifest", script[finallyIndex..]);
        Assert.Contains("git", script);
        Assert.Contains("diff --quiet -- MermaidDiagramApp/Package.appxmanifest", script);
    }

    [Fact]
    public void BuildMsix_LocatesMakeAppx_FromTheSdkBuildToolsPackage_OrTheWindowsSdk()
    {
        var script = BuildMsix;

        Assert.Contains("makeappx.exe", script);
        Assert.Contains("microsoft.windows.sdk.buildtools", script);
        Assert.Contains(".nuget\\packages", script);
        Assert.Contains("NUGET_PACKAGES", script);
        Assert.Contains("Windows Kits\\10\\bin", script);
        Assert.Contains("vswhere", script);
    }

    [Fact]
    public void BuildMsix_BundlesAndProducesTheUploadFile()
    {
        var script = BuildMsix;

        Assert.Contains("& $makeappx bundle", script);
        Assert.Contains(".msixbundle", script);
        Assert.Contains(".msixupload", script);
        Assert.Contains(".appxsym", script);
        Assert.Contains("Get-FileHash -Algorithm SHA256", script);
    }

    [Fact]
    public void BuildMsix_RunsWack_AndFailsOnFail()
    {
        var script = BuildMsix;

        Assert.Contains("appcert.exe", script);
        Assert.Contains("-reportoutputpath", script);
        Assert.Contains("OVERALL_RESULT", script);
    }

    [Fact]
    public void BuildMsix_ChecksVersionConsistency_AndStoreAssets()
    {
        var script = BuildMsix;

        Assert.Contains("MyAppVersion", script);
        Assert.Contains("Identity.Version", script);
        Assert.Contains("generate-store-assets.mjs') --check", script);
    }

    [Fact]
    public void BuildMsix_NeverEchoesTheCertificatePassword()
    {
        var script = BuildMsix;

        Assert.Contains("[securestring]$CertificatePassword", script);
        Assert.DoesNotContain("Write-Host $plain", script);
        Assert.DoesNotContain("$plain\"", script);
    }

    [Fact]
    public void AssetGenerator_HasCheckMode_AndNoNpmDependencies()
    {
        var script = Read("scripts", "generate-store-assets.mjs");

        Assert.Contains("--check", script);
        Assert.Contains("Page.captureScreenshot", script);
        Assert.Contains("setDefaultBackgroundColorOverride", script);
        Assert.DoesNotMatch(new Regex(@"from\s+'(?!node:)[^']+'"), script);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(PackageManifestTests.FindRepoFile("scripts", "generate-store-assets.mjs"))!, "package.json")));
    }

    [Theory]
    [InlineData("## Editions")]
    [InlineData("## One-time setup")]
    [InlineData("## Build")]
    [InlineData("## Local test before upload")]
    [InlineData("## WACK checklist")]
    [InlineData("## Partner Center submission checklist")]
    [InlineData("## Updating")]
    [InlineData("## Troubleshooting")]
    public void SubmissionDoc_HasEveryRequiredSection(string heading)
    {
        var doc = Read("docs", "MICROSOFT-STORE-SUBMISSION.md");

        Assert.Matches(new Regex("^" + Regex.Escape(heading) + "\\r?$", RegexOptions.Multiline), doc);
    }

    [Fact]
    public void SubmissionDoc_HasTheRunFullTrustJustification_Verbatim()
    {
        Assert.Contains(
            "Desktop app built with the Windows App SDK (WinUI 3). Needs full trust to host WebView2, open and save user-chosen documents anywhere on disk, run the user's git executable for diagram history, and host optional LAN co-editing.",
            Read("docs", "MICROSOFT-STORE-SUBMISSION.md"));
    }

    [Theory]
    [InlineData("Package compliance")]
    [InlineData("App manifest resources")]
    [InlineData("Branding")]
    [InlineData("Debug configuration")]
    [InlineData("File encoding")]
    [InlineData("Supported API test")]
    [InlineData("App launch / suspend performance")]
    [InlineData("Crashes and hangs")]
    [InlineData("High-DPI")]
    [InlineData("Blocked executables")]
    [InlineData("Platform version launch")]
    public void SubmissionDoc_ListsEveryWackTest(string test)
    {
        var doc = Read("docs", "MICROSOFT-STORE-SUBMISSION.md");
        var wack = doc[doc.IndexOf("## WACK checklist", StringComparison.Ordinal)..doc.IndexOf("## Partner Center submission checklist", StringComparison.Ordinal)];

        Assert.Contains(test, wack);
    }

    [Fact]
    public void PrivacyPolicy_Exists_AndStatesNoTelemetry()
    {
        var privacy = Read("docs", "PRIVACY.md");

        Assert.Contains("no telemetry", privacy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DPAPI", privacy);
        Assert.Contains("Microsoft Store edition", privacy);
    }

    [Fact]
    public void OldPublishingGuide_PointsToTheNewDoc()
    {
        var first = Read("docs", "WINDOWS_STORE_PUBLISHING.md").Split('\n')[0];

        Assert.Contains("Superseded by MICROSOFT-STORE-SUBMISSION.md (v1.9)", first);
    }

    [Fact]
    public void Installer_DeletesStaleBundledPlugins_AndStillExcludesData()
    {
        var iss = Read("installer", "MermaidDiagramApp.iss");
        var installDelete = iss[iss.IndexOf("[InstallDelete]", StringComparison.Ordinal)..iss.IndexOf("[Files]", StringComparison.Ordinal)];

        Assert.Contains("Type: filesandordirs; Name: \"{app}\\bundled-plugins\"", installDelete);
        Assert.DoesNotContain("Data", installDelete.Split('\n').Where(l => !l.TrimStart().StartsWith(';')).Aggregate("", (a, l) => a + l));
        Assert.Matches(new Regex(@"Source:\s*""\{#SourceDir\}\\\*"";.*Excludes:\s*""\\Data,\\Data\\\*"""), iss);
    }

    [Fact]
    public void Project_CopiesBundledPlugins_AndTheSchema_ToTheOutput()
    {
        var project = Read("MermaidDiagramApp", "MermaidDiagramApp.csproj");

        Assert.Matches(new Regex(@"<Content Include=""bundled-plugins\\\*\*"">\s*<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>"), project);
        Assert.Matches(new Regex(@"<Content Include=""Assets\\plugin-manifest\.schema\.json"">\s*<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>"), project);
    }

    [Fact]
    public void Project_PackagesTheGeneratedImages_NotTheRemovedOnes()
    {
        var project = Read("MermaidDiagramApp", "MermaidDiagramApp.csproj");

        Assert.Contains(@"<Content Include=""Assets\*.png"" />", project);
        Assert.Contains(@"<Content Include=""Assets\FileIcons\*.png"" />", project);
        Assert.DoesNotContain("LockScreenLogo", project);
        Assert.DoesNotContain(@"Assets\StoreLogo.png", project);
        Assert.Contains(@"<None Update=""Assets\Branding\*.svg"" CopyToOutputDirectory=""Never"" />", project);
    }

    [Fact]
    public void Project_KeepsTheCommittedPortableProperties()
    {
        // C19: Store-only overrides are passed on the msbuild command line; the csproj keeps F5/portable behaviour.
        var project = Read("MermaidDiagramApp", "MermaidDiagramApp.csproj");

        Assert.Contains("<EnableMsixTooling>true</EnableMsixTooling>", project);
        Assert.Contains("<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>", project);
        Assert.Contains("<ApplicationIcon>app.ico</ApplicationIcon>", project);
    }
}
