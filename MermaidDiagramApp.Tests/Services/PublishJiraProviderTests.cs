using System.Net;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.1 Jira Cloud provider plumbing: validator, factory, metadata persistence, labels, policy, round-trip flag on existing clients.</summary>
public sealed class PublishJiraProviderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-jira-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static PublishTargetProfile Jira() => JiraPublishClientTests.Jira();

    [Fact]
    public void Validator_NormalizesAJiraProfile()
    {
        var result = PublishTargetValidator.ValidateProfile(Jira());
        Assert.True(result.IsValid, result.Error);
        Assert.Equal("https://example.atlassian.net", result.Normalized!.BaseUrl);
        Assert.Equal("ARCH-42", result.Normalized.IssueKey);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData("ARCH-42", true)]
    [InlineData(" ab_1-7 ", true)]
    [InlineData("A-1", false)]
    [InlineData("1ARCH-1", false)]
    [InlineData("ARCHITECTUR-1", false)]
    [InlineData("ARCH-", false)]
    [InlineData("ARCH-1234567890", false)]
    [InlineData("ARCH 42", false)]
    [InlineData(null, false)]
    public void IssueKeys(string? key, bool valid) => Assert.Equal(valid, PublishTargetValidator.TryNormalizeIssueKey(key, out _));

    [Theory]
    [InlineData("http://example.atlassian.net")]
    [InlineData("https://127.0.0.1")]
    [InlineData("https://10.0.0.5")]
    [InlineData("https://192.168.1.10")]
    [InlineData("https://8.8.8.8")]
    [InlineData("https://[2001:db8::1]")]
    [InlineData("https://localhost")]
    [InlineData("https://169.254.169.254")]
    [InlineData("https://user:pw@example.atlassian.net")]
    [InlineData("")]
    public void Validator_RefusesUnsafeBaseUrls(string url) =>
        Assert.False(PublishTargetValidator.ValidateProfile(Jira() with { BaseUrl = url }).IsValid);

    [Fact]
    public void Validator_WarnsForANonAtlassianHost_AndNeedsAnEmail()
    {
        var custom = PublishTargetValidator.ValidateProfile(Jira() with { BaseUrl = "https://jira.example" });
        Assert.True(custom.IsValid, custom.Error);
        Assert.Contains(custom.Warnings, w => w.Contains("jira.example", StringComparison.Ordinal));
        Assert.False(PublishTargetValidator.ValidateProfile(Jira() with { Email = null }).IsValid);
        Assert.False(PublishTargetValidator.ValidateProfile(Jira() with { JiraTarget = (JiraPublishTarget)9 }).IsValid);
    }

    [Fact]
    public void Factory_CreatesTheJiraClient()
    {
        var client = PublishProviderClientFactory.Create(PublishProviderKind.JiraCloud, new FakeHttpMessageHandler());
        Assert.IsType<JiraPublishClient>(client);
        Assert.Equal(PublishProviderKind.JiraCloud, client.Kind);
    }

    [Fact]
    public void Metadata_RoundTripsAJiraProfile_AndStillSkipsPlainJira()
    {
        var path = Path.Combine(_dir, PublishMetadataService.DefaultFileName);
        var service = new PublishMetadataService(path, () => Now);
        Assert.True(service.SaveProfile(Jira() with { JiraTarget = JiraPublishTarget.DescriptionSection }, out var error), error);
        var loaded = new PublishMetadataService(path, () => Now).GetProfile("p-jira01")!;
        Assert.Equal(PublishProviderKind.JiraCloud, loaded.Provider);
        Assert.Equal("ARCH-42", loaded.IssueKey);
        Assert.Equal(JiraPublishTarget.DescriptionSection, loaded.JiraTarget);
        Assert.True(loaded.RoundTripMetadata);
        var json = File.ReadAllText(path);
        Assert.Contains("\"provider\":\"JiraCloud\"", json.Replace(" ", string.Empty, StringComparison.Ordinal));

        File.WriteAllText(path, "{\"schemaVersion\":1,\"profiles\":[{\"id\":\"p-zzzzzz\",\"name\":\"x\",\"provider\":\"Jira\"}],\"files\":[]}");
        Assert.Empty(new PublishMetadataService(path, () => Now).Profiles);
    }

    [Fact]
    public void Metadata_DoesNotWriteV21FieldsForExistingProviders()
    {
        var path = Path.Combine(_dir, PublishMetadataService.DefaultFileName);
        var service = new PublishMetadataService(path, () => Now);
        Assert.True(service.SaveProfile(Notion(), out var error), error);
        var json = File.ReadAllText(path);
        Assert.DoesNotContain("issueKey", json);
        Assert.DoesNotContain("jiraTarget", json);
        Assert.DoesNotContain("roundTripMetadata", json);
    }

    [Fact]
    public void Labels_Registry_AndPolicy()
    {
        Assert.Equal("Jira Cloud", V180Display.ProviderLabel(PublishProviderKind.JiraCloud));
        Assert.Equal(PublishProviderKind.JiraCloud, Enum.GetValues<PublishProviderKind>().Last());
        Assert.IsType<JiraAdfRoundTripAdapter>(WikiAdapterRegistry.For(PublishProviderKind.JiraCloud));
        Assert.IsType<ConfluenceRoundTripAdapter>(WikiAdapterRegistry.For(PublishProviderKind.ConfluenceServer));
        Assert.IsType<NotionRoundTripAdapter>(WikiAdapterRegistry.For(PublishProviderKind.Notion));
        Assert.Null(WikiAdapterRegistry.For(PublishProviderKind.GitHubPullRequest));
        Assert.True(DistributionPolicy.Standalone.AllowsWikiRestSync);
        Assert.True(DistributionPolicy.MicrosoftStore.AllowsWikiRestSync);
        Assert.False(new PublishTargetProfile("p-abcdef", "x", PublishProviderKind.Notion).RoundTripMetadata);
    }

    [Fact]
    public async Task Notion_RoundTripFlag_PutsTheHeaderInTheCodeBlock()
    {
        var handler = new FakeHttpMessageHandler().RespondJson("{\"results\":[],\"has_more\":false}").RespondJson("{\"results\":[{\"id\":\"a\"},{\"id\":\"b\"}]}");
        var result = await new NotionPublishClient(handler).PublishAsync(Request(Notion() with { RoundTripMetadata = true }), null, NotionToken, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        var block = Assert.Single(new NotionRoundTripAdapter().Extract(handler.LastRequest.Body!));
        Assert.Equal("d-" + Marker, block.Header!.DiagramId);
        Assert.Equal(Source, block.Source);
        Assert.Equal(WikiDriftState.InSync, WikiDriftClassifier.Classify(block, Source).State);
    }

    [Fact]
    public async Task Confluence_RoundTripFlag_PutsTheHeaderInTheCodeMacro_EvenWithoutIncludeSource()
    {
        var handler = ConfluenceHappyPath();
        var profile = ConfluenceCloud() with { RoundTripMetadata = true, IncludeSource = false };
        var result = await new ConfluencePublishClient(PublishProviderKind.ConfluenceCloud, handler).PublishAsync(Request(profile), null, AtlassianToken, CancellationToken.None);
        Assert.True(result.Success, result.Message);
        var storage = handler.LastRequest.Json!.Value.GetProperty("body").GetProperty("storage").GetProperty("value").GetString()!;
        var block = Assert.Single(new ConfluenceRoundTripAdapter().Extract(storage));
        Assert.Equal(Source, block.Source);
        Assert.Contains("mermaid-diagram-sync-" + Marker + "-start", storage);
    }

    [Fact]
    public async Task ExplicitDiagramId_IsUsedInTheHeader()
    {
        var source = "flowchart LR\n  %% @id checkout-flow\n  A --> B";
        var handler = new FakeHttpMessageHandler().RespondJson("{\"results\":[],\"has_more\":false}").RespondJson("{\"results\":[{\"id\":\"a\"},{\"id\":\"b\"}]}");
        await new NotionPublishClient(handler).PublishAsync(Request(Notion() with { RoundTripMetadata = true }, source), null, NotionToken, CancellationToken.None);
        Assert.Equal("checkout-flow", Assert.Single(new NotionRoundTripAdapter().Extract(handler.LastRequest.Body!)).Header!.DiagramId);
    }
}
