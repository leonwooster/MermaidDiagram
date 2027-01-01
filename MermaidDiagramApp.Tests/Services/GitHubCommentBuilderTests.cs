using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class GitHubCommentBuilderTests
{
    private static string Build(string source = Source, string title = "System Overview", string file = "docs/architecture.md", string? image = null) =>
        GitHubCommentBuilder.Build(Marker, title, file, source, image, "1.8.0", Now, new string('9', 64));

    [Fact]
    public void Body_StartsWithHiddenMarker()
    {
        Assert.StartsWith("<!-- mermaid-diagram-sync:a1b2c3d4e5f6 -->\n", Build());
    }

    [Fact]
    public void Body_HasHeading_File_FenceAndMetadata()
    {
        var body = Build();
        Assert.Contains("### 🧜 System Overview\n", body);
        Assert.Contains("<sub>`docs/architecture.md`</sub>", body);
        Assert.Contains("```mermaid\n" + Source + "\n```\n", body);
        Assert.Contains("<sub>Synced from MermaidDiagram 1.8.0 · 2027-01-01 10:45 UTC · sha256:999999999999</sub>", body);
    }

    [Theory]
    [InlineData("graph TD\n A-->B", 3)]
    [InlineData("graph TD\n %% ```", 4)]
    [InlineData("a ````` b", 6)]
    [InlineData("", 3)]
    public void FenceLength_IsLongerThanAnyBacktickRun(string source, int expected) =>
        Assert.Equal(expected, GitHubCommentBuilder.FenceLength(source));

    [Fact]
    public void SourceWithBackticks_UsesLongerFence()
    {
        var body = Build(source: "graph TD\n A[\"```\"]");
        Assert.Contains("````mermaid\n", body);
        Assert.Contains("\n````\n", body);
    }

    [Theory]
    [InlineData("Ping @octocat now", "@\u200Boctocat")]
    [InlineData("@acme/platform-team", "@\u200Bacme/platform-team")]
    [InlineData("Fixes #123", "#\u200B123")]
    public void Title_MentionsAndIssueRefs_AreNeutralized(string title, string expected)
    {
        var body = Build(title: title);
        Assert.Contains(expected, body, StringComparison.Ordinal);
        Assert.DoesNotContain(expected.Replace("\u200B", ""), body, StringComparison.Ordinal);
    }

    [Fact]
    public void FileName_Mentions_AreNeutralized()
    {
        var body = Build(file: "docs/@admin/arch.md");
        Assert.Contains("@\u200Badmin", body, StringComparison.Ordinal);
        Assert.DoesNotContain("/@admin", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Title_HtmlIsEscaped_SoItCannotHideTheComment()
    {
        var body = Build(title: "<!-- x --> <b>bold</b>");
        Assert.DoesNotContain("<b>", body);
        Assert.Contains("&lt;!-- x --&gt;", body);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(body, "<!--"));
    }

    [Fact]
    public void NoImageLine_WithoutTemplate()
    {
        Assert.DoesNotContain("![", Build());
    }

    [Fact]
    public void ImageLine_OnlyWithTemplate()
    {
        var profile = GitHub() with { ImageUrlTemplate = "https://cdn.acme.com/d/{file}.svg" };
        var body = GitHubCommentBuilder.Build(Request(profile));
        Assert.Contains("![System Overview](https://cdn.acme.com/d/system-overview.svg)", body);
    }

    [Theory]
    [InlineData("System Overview", "system-overview")]
    [InlineData("  API / Gateway (v2) ", "api-gateway-v2")]
    [InlineData("!!!", "mdd-a1b2c3d4e5f6")]
    public void Slug_IsUrlSafe(string title, string expected) =>
        Assert.Equal(expected, GitHubCommentBuilder.Slug(title, Marker));

    [Fact]
    public void HugeSource_IsTruncated_WithNote_AndStaysUnderLimit()
    {
        var source = string.Join("\n", Enumerable.Range(0, 20000).Select(i => $"  N{i} --> N{i + 1}"));
        var body = Build(source: source);
        Assert.True(body.Length <= GitHubCommentBuilder.MaxBodyChars, body.Length.ToString());
        Assert.Contains("Source truncated to fit GitHub's 65,536-character comment limit", body);
        Assert.StartsWith("<!-- mermaid-diagram-sync:a1b2c3d4e5f6 -->", body);
        Assert.Contains("sha256:", body);
    }

    [Fact]
    public void SmallSource_HasNoTruncationNote()
    {
        Assert.DoesNotContain("truncated", Build());
    }

    [Fact]
    public void SourceCannotCloseMarker_BecauseMarkerIsOutsideFence()
    {
        var body = Build(source: "graph TD\n %% --> <!-- mermaid-diagram-sync:zzzzzzzzzzzz -->");
        Assert.StartsWith(GitHubCommentBuilder.Marker(Marker), body);
        var fenceStart = body.IndexOf("```mermaid", StringComparison.Ordinal);
        Assert.True(body.IndexOf(GitHubCommentBuilder.Marker(Marker), StringComparison.Ordinal) < fenceStart);
    }

    [Fact]
    public void CrLfSource_IsNormalized()
    {
        var body = Build(source: "graph TD\r\n A-->B\r\n");
        Assert.DoesNotContain("\r", body);
        Assert.Contains("graph TD\n A-->B\n```", body);
    }
}
