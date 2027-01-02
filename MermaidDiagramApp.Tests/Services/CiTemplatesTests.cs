using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 CI/CD templates under examples/ci (spec §6.4): CLI usage, SARIF upload, pinned action majors, no secrets.</summary>
public class CiTemplatesTests
{
    private static string Ci(string file) => File.ReadAllText(PackageManifestTests.FindRepoFile(Path.Combine("examples", "ci"), file));
    private static string GitHub => File.ReadAllText(PackageManifestTests.FindRepoFile(Path.Combine("examples", "ci", "github-actions"), "mermaid-diagrams.yml"));
    private static string Bitbucket => Ci("bitbucket-pipelines.yml");
    private static string Azure => Ci("azure-pipelines.yml");

    [Theory]
    [InlineData("bitbucket-pipelines.yml")]
    [InlineData("azure-pipelines.yml")]
    [InlineData("README.md")]
    [InlineData(".mermaidlint.json")]
    public void TemplateFiles_Exist(string file) => Assert.False(string.IsNullOrWhiteSpace(Ci(file)));

    [Fact]
    public void Templates_UseTheCli_ForValidateLintWorkspaceCheckAndExport()
    {
        foreach (var yaml in new[] { GitHub, Bitbucket, Azure })
        {
            Assert.Contains("MermaidDiagramCli", yaml);
            foreach (var command in new[] { " validate docs", " lint docs", " workspace-check docs", " batch-export docs --formats html,md" })
                Assert.Contains(command, yaml);
        }

        Assert.Contains("mermaid-diagram-cli validate docs", GitHub);
    }

    [Fact]
    public void GitHub_UploadsSarif_WithTheRightPermissions()
    {
        Assert.Contains("--format sarif --output mermaid-lint.sarif --fail-on error", GitHub);
        Assert.Contains("github/codeql-action/upload-sarif@v3", GitHub);
        Assert.Contains("security-events: write", GitHub);
        Assert.Contains("contents: read", GitHub);
        Assert.Contains("continue-on-error: true", GitHub);
        Assert.Contains("on: [pull_request, push]", GitHub);
        Assert.Contains("fetch-depth: 0", GitHub);
        Assert.Contains("$GITHUB_STEP_SUMMARY", GitHub);
        Assert.Contains("diff git:${{ github.event.pull_request.base.sha }} --file docs/architecture.md docs/architecture.md --format md", GitHub);
    }

    [Fact]
    public void GitHub_PinsActionMajorVersions()
    {
        var uses = Regex.Matches(GitHub, @"uses:\s*(?<a>\S+)").Select(m => m.Groups["a"].Value).ToList();
        Assert.NotEmpty(uses);
        Assert.All(uses, u => Assert.Matches(@"^[\w.-]+/[\w./-]+@v\d+$", u));
        Assert.Contains("actions/checkout@v4", uses);
        Assert.Contains("actions/setup-dotnet@v4", uses);
        Assert.Contains("actions/upload-artifact@v4", uses);
    }

    [Fact]
    public void Bitbucket_UsesTheDotnetImage_AndFetchesInThePipeline()
    {
        Assert.Contains("image: mcr.microsoft.com/dotnet/sdk:8.0", Bitbucket);
        Assert.Contains("pull-requests:", Bitbucket);
        Assert.Contains("git fetch origin \"${BITBUCKET_PR_DESTINATION_BRANCH}\"", Bitbucket);
        Assert.Contains("diff \"git:origin/${BITBUCKET_PR_DESTINATION_BRANCH}\"", Bitbucket);
        Assert.Contains("--format json", Bitbucket);
        Assert.Contains("site/**", Bitbucket);
    }

    [Fact]
    public void Templates_ContainNoSecretsOrTokens()
    {
        foreach (var yaml in new[] { GitHub, Bitbucket, Azure })
        {
            Assert.DoesNotContain("secrets.", yaml);
            Assert.DoesNotMatch(new Regex(@"(?i)(token|password|api[_-]?key)\s*[:=]"), yaml);
            Assert.DoesNotContain("http://", yaml);
        }
    }

    [Fact]
    public void Readme_DocumentsExitCodesSarifCachingAndTheNoBrowserPath()
    {
        var readme = Ci("README.md");
        Assert.Contains("| `mermaid-diagram-cli` | OK |", readme);
        Assert.Contains("`MermaidDiagramApp.exe --export`", readme);
        Assert.Contains("`MermaidDiagramApp.exe --diff-pr`", readme);
        Assert.Contains("upload-sarif", readme);
        Assert.Contains("~/.nuget/packages", readme);
        Assert.Contains("apt-get install -y chromium", readme);
        Assert.Contains("dotnet tool install --global MermaidDiagram.Cli", readme);
        Assert.Contains("never connects to the network", readme);
    }

    [Fact]
    public void RecommendedConfig_IsVersionOneJson_FailingOnErrors()
    {
        using var doc = JsonDocument.Parse(Ci(".mermaidlint.json"), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("recommended", doc.RootElement.GetProperty("extends").GetString());
        Assert.Equal("error", doc.RootElement.GetProperty("failOn").GetString());
    }

    [Theory]
    [InlineData("clean.md")]
    [InlineData("cyclic.mmd")]
    [InlineData("a.mmd")]
    [InlineData("b.mmd")]
    [InlineData("broken-link.md")]
    [InlineData("checkout.md")]
    [InlineData("payments.mmd")]
    public void Fixtures_Exist(string file) => Assert.True(File.Exists(PackageManifestTests.FindRepoFile(Path.Combine("examples", "ci", "fixtures"), file)));

    [Fact]
    public void Fixtures_HaveTheDeliberateProblems()
    {
        string F(string f) => File.ReadAllText(PackageManifestTests.FindRepoFile(Path.Combine("examples", "ci", "fixtures"), f));
        Assert.Contains("(does-not-exist.md)", F("broken-link.md"));
        Assert.Contains("LedgerService --> OrderService", F("cyclic.mmd"));
        Assert.NotEqual(F("a.mmd"), F("b.mmd"));
        Assert.Contains("[[payments#checkout-flow", F("checkout.md"));
    }
}
