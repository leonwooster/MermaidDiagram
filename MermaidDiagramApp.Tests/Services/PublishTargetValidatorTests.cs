using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class PublishTargetValidatorTests
{
    private static string? BaseUrlError(string url, PublishProviderKind kind, out List<string> warnings, out string normalized)
    {
        warnings = new List<string>();
        return PublishTargetValidator.ValidateBaseUrl(url, kind, warnings, out normalized);
    }

    [Theory]
    [InlineData("https://127.0.0.1/wiki")]
    [InlineData("https://localhost/wiki")]
    [InlineData("https://sub.localhost/wiki")]
    [InlineData("https://[::1]/wiki")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://0.0.0.0/")]
    [InlineData("https://[::]/")]
    [InlineData("https://[::ffff:127.0.0.1]/")]
    [InlineData("https://[::ffff:169.254.169.254]/")]
    [InlineData("https://2130706433/")]
    [InlineData("https://0x7f000001/")]
    [InlineData("https://0177.0.0.1/")]
    [InlineData("https://127.1/")]
    [InlineData("https://[fe80::1]/")]
    [InlineData("https://224.0.0.1/")]
    [InlineData("https://[ff02::1]/")]
    [InlineData("https://255.255.255.255/")]
    [InlineData("https://metadata.google.internal/")]
    public void BlockedHosts_AreRejected_EvenWhereLanIsAllowed(string url)
    {
        Assert.NotNull(BaseUrlError(url, PublishProviderKind.ConfluenceServer, out _, out _));
        Assert.NotNull(BaseUrlError(url, PublishProviderKind.GitHubPullRequest, out _, out _));
    }

    [Theory]
    [InlineData("2130706433", true)]
    [InlineData("0x7f000001", true)]
    [InlineData("0177.0.0.1", true)]
    [InlineData("127.1", true)]
    [InlineData("127.0.0.256", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("cafe.example.com", false)]
    [InlineData("[::1]", false)]
    public void NonCanonicalNumericHost_Detection(string host, bool expected) =>
        Assert.Equal(expected, PublishTargetValidator.IsNonCanonicalNumericHost(host));

    [Theory]
    [InlineData("http://acme.atlassian.net/wiki")]
    [InlineData("https://user:pw@acme.atlassian.net/wiki")]
    [InlineData("https://dev@acme.atlassian.net/wiki")]
    [InlineData("https://acme.atlassian.net/wiki?x=1")]
    [InlineData("https://acme.atlassian.net/wiki#frag")]
    [InlineData("https://acme atlassian.net/wiki")]
    [InlineData("ftp://acme.atlassian.net/wiki")]
    [InlineData("acme.atlassian.net/wiki")]
    [InlineData("")]
    [InlineData("https://acme.atlassian.net/wi\tki")]
    public void MalformedUrls_AreRejected(string url) =>
        Assert.NotNull(BaseUrlError(url, PublishProviderKind.ConfluenceCloud, out _, out _));

    [Fact]
    public void TooLongUrl_IsRejected()
    {
        var url = "https://acme.atlassian.net/" + new string('a', 2100);
        Assert.Contains("too long", BaseUrlError(url, PublishProviderKind.ConfluenceCloud, out _, out _));
    }

    [Theory]
    [InlineData("https://10.0.0.5/confluence")]
    [InlineData("https://192.168.1.10/")]
    [InlineData("https://172.16.4.4/")]
    [InlineData("https://confluence.corp.local/")]
    [InlineData("https://[fd00::1]/")]
    public void PrivateLan_AllowedWithWarning_ForConfluenceServer(string url)
    {
        Assert.Null(BaseUrlError(url, PublishProviderKind.ConfluenceServer, out var warnings, out _));
        Assert.Contains(warnings, w => w.Contains("internal server"));
    }

    [Fact]
    public void PrivateLan_RejectedForConfluenceCloud() =>
        Assert.NotNull(BaseUrlError("https://10.0.0.5/wiki", PublishProviderKind.ConfluenceCloud, out _, out _));

    [Fact]
    public void ConfluenceCloud_NonAtlassianHost_Warns()
    {
        Assert.Null(BaseUrlError("https://wiki.example.com/wiki", PublishProviderKind.ConfluenceCloud, out var warnings, out _));
        Assert.Contains(warnings, w => w.Contains(".atlassian.net"));
    }

    [Fact]
    public void ConfluenceCloud_AtlassianHost_NoWarning_AndTrailingSlashTrimmed()
    {
        Assert.Null(BaseUrlError("https://acme.atlassian.net/wiki///", PublishProviderKind.ConfluenceCloud, out var warnings, out var normalized));
        Assert.Empty(warnings);
        Assert.Equal("https://acme.atlassian.net/wiki", normalized);
    }

    [Fact]
    public void GitHub_EmptyBase_DefaultsToApiGitHub()
    {
        Assert.Null(BaseUrlError("", PublishProviderKind.GitHubPullRequest, out var warnings, out var normalized));
        Assert.Equal("https://api.github.com", normalized);
        Assert.Empty(warnings);
    }

    [Fact]
    public void GitHub_Enterprise_Warns()
    {
        Assert.Null(BaseUrlError("https://ghe.acme.com/api/v3", PublishProviderKind.GitHubPullRequest, out var warnings, out var normalized));
        Assert.Equal("https://ghe.acme.com/api/v3", normalized);
        Assert.Contains(warnings, w => w.Contains("ghe.acme.com"));
    }

    [Fact]
    public void Notion_BaseIsFixed()
    {
        Assert.Null(BaseUrlError("https://evil.example.com", PublishProviderKind.Notion, out _, out var normalized));
        Assert.Equal("https://api.notion.com/v1", normalized);
    }

    [Theory]
    [InlineData("12345", "12345")]
    [InlineData(" 12345 ", "12345")]
    [InlineData("https://acme.atlassian.net/wiki/spaces/ENG/pages/12345/Architecture", "12345")]
    [InlineData("https://acme.atlassian.net/wiki/pages/67890", "67890")]
    [InlineData("https://confluence.acme.com/pages/viewpage.action?pageId=98765", "98765")]
    [InlineData("https://confluence.acme.com/pages/viewpage.action?spaceKey=X&pageId=4242&x=1", "4242")]
    public void ConfluencePageId_IsExtracted(string input, string expected)
    {
        Assert.True(PublishTargetValidator.TryExtractConfluencePageId(input, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("123456789012345678901")]
    [InlineData("https://acme.atlassian.net/wiki/spaces/ENG/overview")]
    [InlineData("12 34")]
    public void ConfluencePageId_Invalid(string input) =>
        Assert.False(PublishTargetValidator.TryExtractConfluencePageId(input, out _));

    [Theory]
    [InlineData("dev@acme.com", true)]
    [InlineData("a.b+c@sub.acme.co", true)]
    [InlineData("no-at-sign", false)]
    [InlineData("two@@acme.com", false)]
    [InlineData("sp ace@acme.com", false)]
    [InlineData("", false)]
    public void Email_Validation(string email, bool valid) =>
        Assert.Equal(valid, PublishTargetValidator.ValidateEmail(email) == null);

    [Theory]
    [InlineData("acme/api", true)]
    [InlineData("a/b.c_d-e", true)]
    [InlineData("Acme-Corp/Repo.Name", true)]
    [InlineData("acme", false)]
    [InlineData("acme/.", false)]
    [InlineData("acme/..", false)]
    [InlineData("acme/api.git", false)]
    [InlineData("-acme/api", false)]
    [InlineData("acme/api/extra", false)]
    [InlineData("acme/a b", false)]
    [InlineData("", false)]
    public void Repository_Validation(string repository, bool valid) =>
        Assert.Equal(valid, PublishTargetValidator.ValidateRepository(repository) == null);

    [Theory]
    [InlineData(1, true)]
    [InlineData(int.MaxValue, true)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    public void PullRequestNumber_Validation(int number, bool valid) =>
        Assert.Equal(valid, PublishTargetValidator.ValidatePullRequestNumber(number) == null);

    [Fact]
    public void PullRequestNumber_Null_IsInvalid() =>
        Assert.NotNull(PublishTargetValidator.ValidatePullRequestNumber(null));

    [Theory]
    [InlineData("https://cdn.acme.com/diagrams/{file}.svg", true)]
    [InlineData("https://cdn.acme.com/diagrams/img.svg", false)]
    [InlineData("http://cdn.acme.com/{file}.svg", false)]
    [InlineData("https://127.0.0.1/{file}.svg", false)]
    [InlineData("https://169.254.169.254/{file}", false)]
    public void ImageUrlTemplate_Validation(string template, bool valid) =>
        Assert.Equal(valid, PublishTargetValidator.ValidateImageUrlTemplate(template, new List<string>()) == null);

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("01234567-89ab-cdef-0123-456789abcdef")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("https://www.notion.so/acme/Architecture-0123456789abcdef0123456789abcdef")]
    [InlineData("https://www.notion.so/0123456789abcdef0123456789abcdef?v=1")]
    [InlineData("https://acme.notion.site/Page-Title-0123456789abcdef0123456789abcdef")]
    public void NotionPageId_IsCanonicalized(string input)
    {
        Assert.True(PublishTargetValidator.TryNormalizeNotionPageId(input, out var id));
        Assert.Equal(PublishTestData.NotionCanonical, id);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("https://evil.example.com/Page-0123456789abcdef0123456789abcdef")]
    [InlineData("not an id")]
    [InlineData("")]
    public void NotionPageId_Invalid(string input) =>
        Assert.False(PublishTargetValidator.TryNormalizeNotionPageId(input, out _));

    [Fact]
    public void MarkerIds_AreRandom_AndMatchPattern()
    {
        var ids = Enumerable.Range(0, 50).Select(_ => PublishTargetValidator.NewMarkerId()).ToList();
        Assert.All(ids, id => Assert.Matches("^[a-z0-9]{12}$", id));
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Theory]
    [InlineData("a1b2c3d4e5f6", true)]
    [InlineData("A1B2C3D4E5F6", false)]
    [InlineData("a1b2c3d4e5f", false)]
    [InlineData("a1b2c3d4e5f6-", false)]
    public void MarkerId_Validation(string id, bool valid) =>
        Assert.Equal(valid, PublishTargetValidator.IsValidMarkerId(id));

    [Fact]
    public void ProfileIds_MatchPattern()
    {
        Assert.Matches("^p-[a-z0-9]{6,12}$", PublishTargetValidator.NewProfileId());
        Assert.False(PublishTargetValidator.IsValidProfileId("p-AB"));
        Assert.False(PublishTargetValidator.IsValidProfileId("../x"));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Eng Wiki", true)]
    [InlineData("Tab\there", false)]
    public void Name_Validation(string name, bool valid) =>
        Assert.Equal(valid, PublishTargetValidator.ValidateName(name) == null);

    [Fact]
    public void Name_TooLong_AndDuplicate_AreRejected()
    {
        Assert.NotNull(PublishTargetValidator.ValidateName(new string('n', 61)));
        Assert.Null(PublishTargetValidator.ValidateName(new string('n', 60)));
        Assert.NotNull(PublishTargetValidator.ValidateName("eng wiki", new[] { "Eng Wiki" }));
    }

    [Fact]
    public void Source_SizeLimits()
    {
        Assert.Null(PublishTargetValidator.ValidateSource(new string('a', 190_000)));
        Assert.NotNull(PublishTargetValidator.ValidateSource(new string('a', 190_001)));
        Assert.NotNull(PublishTargetValidator.ValidateSource("  \n "));
    }

    [Fact]
    public void ValidateProfile_Confluence_NormalizesUrlAndPageId()
    {
        var profile = PublishTestData.ConfluenceCloud() with
        {
            BaseUrl = "https://acme.atlassian.net/wiki/",
            PageId = "https://acme.atlassian.net/wiki/spaces/ENG/pages/555/T",
            Name = "  Eng Wiki ",
        };
        var result = PublishTargetValidator.ValidateProfile(profile);
        Assert.True(result.IsValid, result.Error);
        Assert.Equal("https://acme.atlassian.net/wiki", result.Normalized!.BaseUrl);
        Assert.Equal("555", result.Normalized.PageId);
        Assert.Equal("Eng Wiki", result.Normalized.Name);
    }

    [Fact]
    public void ValidateProfile_ConfluenceCloud_RequiresEmail_ServerDoesNot()
    {
        Assert.False(PublishTargetValidator.ValidateProfile(PublishTestData.ConfluenceCloud() with { Email = null }).IsValid);
        Assert.True(PublishTargetValidator.ValidateProfile(PublishTestData.ConfluenceServer()).IsValid);
    }

    [Fact]
    public void ValidateProfile_GitHub_DefaultsBase()
    {
        var result = PublishTargetValidator.ValidateProfile(PublishTestData.GitHub());
        Assert.True(result.IsValid, result.Error);
        Assert.Equal("https://api.github.com", result.Normalized!.BaseUrl);
    }

    [Fact]
    public void ValidateProfile_Notion_CanonicalizesPageId()
    {
        var result = PublishTargetValidator.ValidateProfile(PublishTestData.Notion());
        Assert.True(result.IsValid, result.Error);
        Assert.Equal(PublishTestData.NotionCanonical, result.Normalized!.PageId);
    }

    [Fact]
    public void ValidateProfile_DuplicateNameAmongOthers_IsRejected()
    {
        var other = PublishTestData.GitHub("p-other1") with { Name = "ENG WIKI" };
        var result = PublishTargetValidator.ValidateProfile(PublishTestData.ConfluenceCloud(), new[] { other });
        Assert.False(result.IsValid);
        Assert.Contains("already", result.Error);
    }

    [Fact]
    public void ValidateProfile_Null_AndBadId_NeverThrow()
    {
        Assert.False(PublishTargetValidator.ValidateProfile(null).IsValid);
        Assert.False(PublishTargetValidator.ValidateProfile(PublishTestData.GitHub("bad id")).IsValid);
    }
}
