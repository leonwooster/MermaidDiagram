using System.Text.RegularExpressions;
using System.Xml.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.9 Microsoft Store (MSIX) manifest (spec §6.3, C16–C19): desktop-only, honest capabilities, the three
/// file-type associations, the CLI execution alias, real display names and every image reference backed by
/// generated scale/targetsize variants.
/// </summary>
public class PackageManifestTests
{
    private static readonly XNamespace Foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    private static readonly XNamespace Uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
    private static readonly XNamespace Uap5 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/5";
    private static readonly XNamespace Rescap = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";

    private static string ManifestPath => FindRepoFile("MermaidDiagramApp", "Package.appxmanifest");
    private static string ManifestText => File.ReadAllText(ManifestPath);
    private static XDocument Manifest => XDocument.Load(ManifestPath);
    private static XElement Application => Manifest.Root!.Element(Foundation + "Applications")!.Element(Foundation + "Application")!;

    [Fact]
    public void Manifest_IsWellFormedXml_WithThePackageRoot()
    {
        var doc = Manifest;

        Assert.Equal(Foundation + "Package", doc.Root!.Name);
        Assert.Contains("uap5", doc.Root.Attribute("IgnorableNamespaces")!.Value.Split(' '));
    }

    [Fact]
    public void IdentityVersion_MatchesTheProjectVersion_WithRevisionZero()
    {
        var identity = Manifest.Root!.Element(Foundation + "Identity")!;
        var project = XDocument.Load(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        var projectVersion = project.Descendants("Version").First().Value.Trim();

        Assert.Equal(projectVersion + ".0", identity.Attribute("Version")!.Value);
    }

    [Fact]
    public void Identity_KeepsTheCommittedDevIdentity_PartnerCenterValuesArePatchedAtBuildTime()
    {
        // C17: build-msix.ps1 -IdentityName/-Publisher patches these only for the duration of a Store build.
        var identity = Manifest.Root!.Element(Foundation + "Identity")!;

        Assert.Equal("7b97c586-59ba-4e5a-81e5-2650612782d6", identity.Attribute("Name")!.Value);
        Assert.Equal("CN=leonw", identity.Attribute("Publisher")!.Value);
        Assert.Equal("leonw", Manifest.Root!.Element(Foundation + "Properties")!.Element(Foundation + "PublisherDisplayName")!.Value);
    }

    [Fact]
    public void TargetsWindowsDesktopOnly()
    {
        var families = Manifest.Root!.Element(Foundation + "Dependencies")!.Elements(Foundation + "TargetDeviceFamily").ToList();

        var desktop = Assert.Single(families);
        Assert.Equal("Windows.Desktop", desktop.Attribute("Name")!.Value);
        Assert.Equal("10.0.17763.0", desktop.Attribute("MinVersion")!.Value);
        Assert.Equal("10.0.26100.0", desktop.Attribute("MaxVersionTested")!.Value);
    }

    [Fact]
    public void HasNoPhoneIdentity_TemplateLeftovers()
    {
        Assert.DoesNotContain("PhoneIdentity", ManifestText);
        Assert.DoesNotContain("schemas.microsoft.com/appx/2014/phone/manifest", ManifestText);
        Assert.DoesNotContain("Windows.Universal", ManifestText);
    }

    [Fact]
    public void Capabilities_AreExactlyInternetClient_PrivateNetwork_AndRunFullTrust()
    {
        var capabilities = Manifest.Root!.Element(Foundation + "Capabilities")!.Elements()
            .Select(e => $"{(e.Name.Namespace == Rescap ? "rescap:" : string.Empty)}{e.Attribute("Name")!.Value}")
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { "internetClient", "privateNetworkClientServer", "rescap:runFullTrust" }, capabilities);
    }

    [Fact]
    public void DisplayNames_AreTheProductName_NotTheProjectName()
    {
        var properties = Manifest.Root!.Element(Foundation + "Properties")!;
        var visual = Application.Element(Uap + "VisualElements")!;

        Assert.Equal("Mermaid Diagram", properties.Element(Foundation + "DisplayName")!.Value);
        Assert.Equal("Mermaid Diagram", visual.Attribute("DisplayName")!.Value);
        Assert.DoesNotContain("MermaidDiagramApp", visual.Attribute("Description")!.Value);
        Assert.True(visual.Attribute("Description")!.Value.Length > 30, "the Store needs a real description");
        Assert.Equal("Mermaid Diagram", visual.Element(Uap + "DefaultTile")!.Attribute("ShortName")!.Value);
    }

    [Fact]
    public void Application_UsesTheSingleProjectTokens()
    {
        Assert.Equal("App", Application.Attribute("Id")!.Value);
        Assert.Equal("$targetnametoken$.exe", Application.Attribute("Executable")!.Value);
        Assert.Equal("$targetentrypoint$", Application.Attribute("EntryPoint")!.Value);
    }

    [Fact]
    public void DefaultTile_DeclaresAllFourTileSizes_AndTheSplash()
    {
        var visual = Application.Element(Uap + "VisualElements")!;
        var tile = visual.Element(Uap + "DefaultTile")!;

        Assert.Equal(@"Assets\Square150x150Logo.png", visual.Attribute("Square150x150Logo")!.Value);
        Assert.Equal(@"Assets\Square44x44Logo.png", visual.Attribute("Square44x44Logo")!.Value);
        Assert.Equal(@"Assets\Wide310x150Logo.png", tile.Attribute("Wide310x150Logo")!.Value);
        Assert.Equal(@"Assets\LargeTile.png", tile.Attribute("Square310x310Logo")!.Value);
        Assert.Equal(@"Assets\SmallTile.png", tile.Attribute("Square71x71Logo")!.Value);
        Assert.Equal(@"Assets\SplashScreen.png", visual.Element(Uap + "SplashScreen")!.Attribute("Image")!.Value);
    }

    public static IEnumerable<object[]> FileTypeAssociations() => new[]
    {
        new object[] { "mermaid", ".mmd .mermaid" },
        new object[] { "markdown", ".md .markdown" },
        new object[] { "drawio", ".drawio" },
    };

    [Theory]
    [MemberData(nameof(FileTypeAssociations))]
    public void FileTypeAssociation_DeclaresExactlyItsExtensions_AndALogo(string name, string extensions)
    {
        var fta = Application.Descendants(Uap + "FileTypeAssociation").Single(e => e.Attribute("Name")!.Value == name);
        var types = fta.Descendants(Uap + "FileType").Select(e => e.Value).ToArray();

        Assert.Equal(extensions.Split(' '), types);
        Assert.False(string.IsNullOrWhiteSpace(fta.Element(Uap + "DisplayName")?.Value));
        Assert.StartsWith(@"Assets\FileIcons\", fta.Element(Uap + "Logo")!.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void FileTypeAssociations_AreExactlyTheThree_AndNeverClaimSvg()
    {
        // C16: .drawio.svg can't be an FTA and .svg must not be claimed.
        var names = Application.Descendants(Uap + "FileTypeAssociation").Select(e => e.Attribute("Name")!.Value).ToArray();
        var types = Application.Descendants(Uap + "FileType").Select(e => e.Value).ToArray();

        Assert.Equal(new[] { "mermaid", "markdown", "drawio" }, names);
        Assert.DoesNotContain(types, t => t.EndsWith(".svg", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(types.Length, types.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void FileTypeAssociations_AreAllOpenedByTheCommandLineParser()
    {
        var types = Application.Descendants(Uap + "FileType").Select(e => e.Value);

        Assert.All(types, t => Assert.Contains(t, CommandLineFileArguments.SupportedExtensions));
    }

    [Fact]
    public void ExecutionAlias_KeepsTheCommandLineUsable()
    {
        var alias = Application.Descendants(Uap5 + "ExecutionAlias").Single();

        Assert.Equal("mermaid-diagram.exe", alias.Attribute("Alias")!.Value);
        Assert.Equal("windows.appExecutionAlias", alias.Ancestors(Uap5 + "Extension").Single().Attribute("Category")!.Value);
    }

    public static IEnumerable<object[]> ImageReferences()
    {
        var doc = XDocument.Load(FindRepoFile("MermaidDiagramApp", "Package.appxmanifest"));
        var values = doc.Descendants().Attributes().Select(a => a.Value)
            .Concat(doc.Descendants().Where(e => !e.HasElements).Select(e => e.Value))
            .Where(v => v.StartsWith(@"Assets\", StringComparison.Ordinal) && v.EndsWith(".png", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal);
        return values.Select(v => new object[] { v });
    }

    [Theory]
    [MemberData(nameof(ImageReferences))]
    public void ImageReference_ResolvesToGeneratedVariants_NotAnUnqualifiedFile(string reference)
    {
        var projectDir = Path.GetDirectoryName(ManifestPath)!;
        var parts = reference.Split('\\');
        var folder = Path.Combine(new[] { projectDir }.Concat(parts[..^1]).ToArray());
        var stem = Path.GetFileNameWithoutExtension(parts[^1]);

        Assert.False(File.Exists(Path.Combine(folder, parts[^1])), $"unqualified {reference} next to its variants is a duplicate PRI candidate");
        var variants = Directory.GetFiles(folder, stem + ".*.png")
            .Select(Path.GetFileName)
            .Where(n => Regex.IsMatch(n!, @"^" + Regex.Escape(stem) + @"\.(scale-\d+|targetsize-\d+(_altform-(light)?unplated)?)\.png$"))
            .ToList();
        Assert.NotEmpty(variants);
        if (!reference.Contains(@"\FileIcons\", StringComparison.Ordinal))
        {
            foreach (var scale in new[] { 100, 125, 150, 200, 400 })
                Assert.Contains($"{stem}.scale-{scale}.png", variants);
        }
    }

    [Fact]
    public void ImageReferences_CoverEveryManifestImage()
    {
        var references = ImageReferences().Select(r => (string)r[0]).ToArray();

        Assert.Equal(10, references.Length);   // 7 logos/tiles/splash + 3 file-type logos
    }

    [Fact]
    public void Resources_AreGeneratedFromTheBuild()
    {
        var resource = Manifest.Root!.Element(Foundation + "Resources")!.Element(Foundation + "Resource")!;

        Assert.Equal("x-generate", resource.Attribute("Language")!.Value);
    }

    internal static string FindRepoFile(string folder, string fileName)
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, folder, fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new FileNotFoundException($"Could not locate {Path.Combine(folder, fileName)} above {Directory.GetCurrentDirectory()}");
    }
}
