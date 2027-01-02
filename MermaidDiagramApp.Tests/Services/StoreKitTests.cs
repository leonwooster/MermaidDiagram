using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.1 Microsoft Store submission kit (spec §6.5, C29): the store/ files exist, respect Partner Center limits, and stay
/// consistent with docs/PRIVACY.md, docs/MICROSOFT-STORE-SUBMISSION.md and Package.appxmanifest.
/// </summary>
public class StoreKitTests
{
    private const string RunFullTrustJustification =
        "Desktop app built with the Windows App SDK (WinUI 3). Needs full trust to host WebView2, open and save user-chosen documents anywhere on disk, run the user's git executable for diagram history, and host optional LAN co-editing.";

    private static string Store(string file) => File.ReadAllText(PackageManifestTests.FindRepoFile("store", file));
    private static string Listing => Store("STORE_LISTING.md");
    private static string PrivacyMd => Store("PRIVACY_POLICY.md");
    private static string PrivacyHtml => Store("privacy-policy.html");
    private static string Checklist => Store("PARTNER_CENTER_CHECKLIST.md");
    private static string Shots => File.ReadAllText(PackageManifestTests.FindRepoFile(Path.Combine("store", "screenshots"), "README.md"));

    /// <summary>The text under "## heading" up to the next "## ".</summary>
    private static string Section(string markdown, string heading)
    {
        var m = Regex.Match(markdown, "^## " + Regex.Escape(heading) + "\\r?$(?<body>.*?)(?=^## |\\z)", RegexOptions.Multiline | RegexOptions.Singleline);
        Assert.True(m.Success, "missing section: " + heading);
        return m.Groups["body"].Value.Trim();
    }

    [Theory]
    [InlineData("STORE_LISTING.md")]
    [InlineData("PRIVACY_POLICY.md")]
    [InlineData("privacy-policy.html")]
    [InlineData("PARTNER_CENTER_CHECKLIST.md")]
    public void StoreFiles_Exist(string file) => Assert.False(string.IsNullOrWhiteSpace(Store(file)));

    [Theory]
    [InlineData("architecture.md")]
    [InlineData("payments.mmd")]
    [InlineData("checkout.md")]
    [InlineData(".mermaidlint.json")]
    [InlineData("make-history.ps1")]
    public void Scenes_Exist(string file) => Assert.True(File.Exists(PackageManifestTests.FindRepoFile(Path.Combine("store", "screenshots", "scenes"), file)));

    [Fact]
    public void Scenes_HaveTheWikiLinkAndABrokenLink()
    {
        var checkout = File.ReadAllText(PackageManifestTests.FindRepoFile(Path.Combine("store", "screenshots", "scenes"), "checkout.md"));
        Assert.Contains("[[payments#checkout-flow", checkout);
        Assert.Contains("(refunds.md)", checkout);
        Assert.Contains("%% @id checkout-flow", File.ReadAllText(PackageManifestTests.FindRepoFile(Path.Combine("store", "screenshots", "scenes"), "payments.mmd")));
        var history = File.ReadAllText(PackageManifestTests.FindRepoFile(Path.Combine("store", "screenshots", "scenes"), "make-history.ps1"));
        Assert.DoesNotContain("git push", history);
        Assert.DoesNotContain("remote add", history);
    }

    [Fact]
    public void Listing_ShortDescription_IsAtMost100Characters()
    {
        var text = Section(Listing, "Short description");
        Assert.InRange(text.Length, 20, 100);
        Assert.DoesNotContain("\n", text);
    }

    [Fact]
    public void Listing_Description_IsAtMost10000Characters_WithTenFeatures()
    {
        var text = Section(Listing, "Description");
        Assert.True(text.Length <= 10_000);
        Assert.Equal(10, Regex.Matches(text, @"^\d+\. \*\*", RegexOptions.Multiline).Count);
        Assert.Contains("no telemetry", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Listing_HasAtMostSevenKeywords_IncludingMermaid()
    {
        var keywords = Regex.Matches(Section(Listing, "Search keywords"), @"^\d+\. (?<k>.+)$", RegexOptions.Multiline).Select(m => m.Groups["k"].Value.Trim()).ToList();
        Assert.InRange(keywords.Count, 1, 7);
        Assert.Contains("mermaid", keywords);
        Assert.All(keywords, k => Assert.True(k.Length <= 30));
    }

    [Fact]
    public void Listing_HasWhatsNewIn210_WithFiveBullets()
    {
        var bullets = Section(Listing, "What's new in 2.1.0").Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).ToList();
        Assert.Equal(5, bullets.Count);
    }

    [Fact]
    public void Listing_ProductFeatures_AreWithinPartnerCenterLimits()
    {
        var features = Section(Listing, "Product features").Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).ToList();
        Assert.InRange(features.Count, 1, 20);
        Assert.All(features, f => Assert.True(f.Length - 2 <= 200, f));
    }

    [Fact]
    public void Listing_CategoryPricingRequirementsAndContacts()
    {
        Assert.Contains("Developer tools", Section(Listing, "Category"));
        var pricing = Section(Listing, "Pricing and availability");
        Assert.Contains("Free", pricing);
        Assert.Contains("In-app purchases:** none", pricing);
        var requirements = Section(Listing, "System requirements");
        Assert.Contains("17763", requirements);
        Assert.Contains("WebView2", requirements);
        Assert.Contains("ARM64", requirements);
        Assert.Contains("https://github.com/leonwooster/MermaidDiagram/issues", Section(Listing, "Support and privacy"));
    }

    [Fact]
    public void Listing_ScreenshotCaptions_MatchTheShotList_AndFit200Characters()
    {
        var captions = Regex.Matches(Section(Listing, "Screenshot captions"), @"^\| (?<id>\d\d-[a-z0-9-]+) \| (?<caption>.+) \|\s*$", RegexOptions.Multiline).ToList();
        Assert.InRange(captions.Count, 4, 10);
        foreach (var c in captions)
        {
            Assert.True(c.Groups["caption"].Value.Length <= 200);
            Assert.Contains("`" + c.Groups["id"].Value + "`", Shots);
        }
    }

    [Fact]
    public void ScreenshotReadme_Lists4To10ShotsAt1920x1080_WithRules()
    {
        var rows = Regex.Matches(Shots, @"^\| \d+ \| `\d\d-[a-z0-9-]+` \|", RegexOptions.Multiline).Count;
        Assert.InRange(rows, 4, 10);
        Assert.Contains("1920×1080", Shots);
        Assert.Contains("example.atlassian.net", Shots);
        Assert.Contains("50 MB", Shots);
        Assert.Contains("capture-store-screenshots.ps1", Shots);
    }

    [Theory]
    [InlineData("no telemetry")]
    [InlineData("DPAPI")]
    [InlineData("Microsoft Store edition")]
    [InlineData("Last updated: 2027-01-02 (version 2.1.0)")]
    [InlineData("diagram-versions")]
    [InlineData("The CLI never connects to the network")]
    [InlineData("bring your own key")]
    [InlineData("Jira")]
    public void Privacy_StatesTheKeyFacts_InMarkdownAndHtml(string phrase)
    {
        Assert.Contains(phrase, PrivacyMd, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(phrase, WebUtility.HtmlDecode(Regex.Replace(PrivacyHtml, "<[^>]+>", string.Empty)), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Summary")]
    [InlineData("Data stored locally")]
    [InlineData("Network connections")]
    [InlineData("Secrets")]
    [InlineData("No telemetry")]
    [InlineData("Children")]
    [InlineData("Your choices")]
    [InlineData("Changes")]
    [InlineData("Contact")]
    public void Privacy_HasEverySection(string heading)
    {
        Assert.Matches(new Regex("^## " + Regex.Escape(heading) + "\\r?$", RegexOptions.Multiline), PrivacyMd);
        Assert.Contains("<h2>" + heading + "</h2>", PrivacyHtml);
    }

    [Fact]
    public void Privacy_CoversEveryNetworkRowOfTheCanonicalPolicy()
    {
        var docs = File.ReadAllText(PackageManifestTests.FindRepoFile("docs", "PRIVACY.md"));
        var table = docs[docs.IndexOf("| Feature |", StringComparison.Ordinal)..];
        var features = table.Split('\n').Skip(2).TakeWhile(l => l.StartsWith("|", StringComparison.Ordinal))
            .Select(l => l.Split('|')[1].Trim())
            .Select(f => f.Split(" (")[0].Trim())
            .ToList();
        Assert.True(features.Count >= 6);
        var html = WebUtility.HtmlDecode(PrivacyHtml);
        foreach (var feature in features)
        {
            Assert.Contains(feature, PrivacyMd);
            Assert.Contains(feature, html);
        }
    }

    [Fact]
    public void Privacy_HasTheV21Rows()
    {
        foreach (var row in new[] { "Git history", "Local versions", "Wiki round-trip", "mermaid-diagram-cli" })
            Assert.Contains(row, PrivacyMd);
    }

    [Fact]
    public void PrivacyHtml_IsSelfContained_WithCsp_AndNoScripts()
    {
        var html = PrivacyHtml;
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<html lang=\"en\">", html);
        Assert.Contains("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">", html);
        Assert.Contains("name=\"viewport\"", html);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@import", html);
        Assert.DoesNotContain("http://", html);
        foreach (Match m in Regex.Matches(html, "https://[^\"<\\s]+"))
            Assert.StartsWith("https://github.com/leonwooster/MermaidDiagram/", m.Value);
        Assert.Contains("https://github.com/leonwooster/MermaidDiagram/issues", html);
    }

    [Fact]
    public void Checklist_RepeatsTheRunFullTrustJustification_Verbatim_AndMatchesTheSubmissionDoc()
    {
        Assert.Contains(RunFullTrustJustification, Checklist);
        Assert.Contains(RunFullTrustJustification, File.ReadAllText(PackageManifestTests.FindRepoFile("docs", "MICROSOFT-STORE-SUBMISSION.md")));
    }

    [Fact]
    public void Checklist_ListsExactlyTheManifestCapabilities()
    {
        var manifest = XDocument.Load(PackageManifestTests.FindRepoFile("MermaidDiagramApp", "Package.appxmanifest"));
        var capabilities = manifest.Descendants().Where(e => e.Name.LocalName == "Capability").Select(e => (string)e.Attribute("Name")!).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "internetClient", "privateNetworkClientServer", "runFullTrust" }, capabilities);
        var section = Section(Checklist, "4. Capability declarations");
        var listed = Regex.Matches(section, @"^\| `(?<cap>[A-Za-z]+)`", RegexOptions.Multiline).Select(m => m.Groups["cap"].Value).OrderBy(n => n).ToList();
        Assert.Equal(capabilities, listed);
        Assert.Contains("v2.1 adds no", section);
    }

    [Fact]
    public void Checklist_HasTheBuildCommands()
    {
        var section = Section(Checklist, "3. Build & verify commands");
        Assert.Contains(@".\scripts\build-msix.ps1 -IdentityName", section);
        Assert.Contains("-Publisher", section);
        Assert.Contains("-PublisherDisplayName", section);
        Assert.Contains("-Sideload -CertificatePath", section);
        Assert.Contains("-RunWack", section);
        Assert.Contains("Add-AppxPackage", section);
        Assert.Contains("Get-AppxPackage", section);
        Assert.Contains(@"node scripts\generate-store-assets.mjs --check", section);
        foreach (var t in new[] { "StoreAssetsTests", "BuildScriptsTests", "StoreKitTests", "VersionConsistencyTests" }) Assert.Contains(t, section);
    }

    [Fact]
    public void Checklist_HasIarcAnswers_AndCertificationNotes()
    {
        var iarc = Section(Checklist, "5. Age rating (IARC)");
        Assert.Contains("interact or exchange content", iarc);
        Assert.Contains("**Yes**", iarc);
        Assert.Contains("IARC 3+", iarc);
        Assert.Contains("location", iarc);
        var notes = Section(Checklist, "9. Certification notes");
        Assert.Contains("No account", notes);
        Assert.Contains("not included in this package", notes);
        Assert.Contains("Native (executable) plugins are disabled", notes);
    }

    [Theory]
    [InlineData("1. Account and name reservation")]
    [InlineData("2. Product identity → build parameters")]
    [InlineData("6. Properties")]
    [InlineData("7. Pricing and availability")]
    [InlineData("8. Store listing fields")]
    [InlineData("10. Packages upload")]
    [InlineData("11. After submission")]
    public void Checklist_HasEveryStep(string heading) => Assert.Matches(new Regex("^## " + Regex.Escape(heading) + "\\r?$", RegexOptions.Multiline), Checklist);

    [Fact]
    public void StoreKit_HasNoRealSecretsOrHosts()
    {
        foreach (var text in new[] { Listing, PrivacyMd, Checklist, Shots })
        {
            Assert.DoesNotMatch(new Regex(@"(?i)(api[_-]?key|token|password)\s*[:=]\s*\S{8,}"), text);
            foreach (Match m in Regex.Matches(text, @"https?://[^\s)`<>|]+"))
            {
                Assert.True(m.Value.StartsWith("https://github.com/leonwooster/MermaidDiagram", StringComparison.Ordinal), "unexpected URL " + m.Value);
            }
        }
    }

    private static string Script(string file) => File.ReadAllText(PackageManifestTests.FindRepoFile("scripts", file));

    [Fact]
    public void CaptureScript_SizesTheClientArea_AndNeverUploads()
    {
        var script = Script("capture-store-screenshots.ps1");
        foreach (var token in new[] { "SetWindowPos", "DwmGetWindowAttribute", "PrintWindow", "PW_RENDERFULLCONTENT", "System.Drawing.Bitmap", "$Width = 1920", "$Height = 1080", "-DelaySeconds", "-ExePath", "scenes" })
            Assert.Contains(token, script);
        foreach (var banned in new[] { "Invoke-WebRequest", "Invoke-RestMethod", "HttpClient", "curl ", "Upload" })
            Assert.DoesNotContain(banned, script);
    }

    [Fact]
    public void GenerateScreenshotsScript_UsesOnlyNodeBuiltins()
    {
        var script = Script("generate-store-screenshots.mjs");
        var imports = Regex.Matches(script, @"^import .* from '(?<m>[^']+)';", RegexOptions.Multiline).Select(m => m.Groups["m"].Value).ToList();
        Assert.NotEmpty(imports);
        Assert.All(imports, m => Assert.StartsWith("node:", m));
        Assert.DoesNotContain("require(", script);
        Assert.Contains("--check", script);
        Assert.Contains("1920", script);
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND", script);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(PackageManifestTests.FindRepoFile("scripts", "generate-store-screenshots.mjs"))!, "package.json")));
    }

    [Fact]
    public void BuildCliScript_PublishesPacksAndHashes_ButNeverSignsOrUploads()
    {
        var script = Script("build-cli.ps1");
        foreach (var token in new[] { "dotnet publish", "dotnet pack", "--self-contained false", "win-x64", "win-arm64", "linux-x64", "osx-arm64", "Get-FileHash -Algorithm SHA256", "-p:Platform=AnyCPU" })
            Assert.Contains(token, script);
        foreach (var banned in new[] { "signtool", "nuget push", "dotnet nuget push", "Invoke-WebRequest", "gh release" })
            Assert.DoesNotContain(banned, script, StringComparison.OrdinalIgnoreCase);
    }
}
