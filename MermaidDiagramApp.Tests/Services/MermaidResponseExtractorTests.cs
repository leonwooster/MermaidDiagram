using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class MermaidResponseExtractorTests
{
    private static MermaidExtraction X(string? text) => MermaidResponseExtractor.Extract(text);

    [Fact]
    public void Fenced_Backticks()
    {
        var r = X("```mermaid\ngraph TD\n  A-->B\n```");
        Assert.True(r.Success);
        Assert.Equal("graph TD\n  A-->B", r.Code);
        Assert.False(r.Truncated);
        Assert.Empty(r.Warnings);
        Assert.Equal("", r.Prose);
    }

    [Fact]
    public void Fenced_Tildes()
    {
        Assert.Equal("sequenceDiagram\n  A->>B: hi", X("~~~mermaid\nsequenceDiagram\n  A->>B: hi\n~~~").Code);
    }

    [Fact]
    public void Fenced_Indented()
    {
        Assert.Equal("graph LR\n  A-->B", X("Here:\n\n   ```mermaid\n   graph LR\n     A-->B\n   ```\n").Code);
    }

    [Fact]
    public void Fenced_UppercaseInfo()
    {
        Assert.Equal("pie\n  \"a\" : 1", X("```MERMAID\npie\n  \"a\" : 1\n```").Code);
    }

    [Fact]
    public void Fenced_InfoWithAttributes()
    {
        Assert.Equal("graph TD\nA", X("```mermaid title=\"x\"\ngraph TD\nA\n```").Code);
    }

    [Fact]
    public void ProseBeforeAndAfter_GoesToProse()
    {
        var r = X("Here is the diagram:\n\n```mermaid\ngraph TD\n  A-->B\n```\n\n- Added B\n- Renamed A");
        Assert.Equal("graph TD\n  A-->B", r.Code);
        Assert.Equal("Here is the diagram:\n\n- Added B\n- Renamed A", r.Prose);
    }

    [Fact]
    public void TwoMermaidBlocks_TakesFirst_AndWarns()
    {
        var r = X("```mermaid\ngraph TD\nA-->B\n```\ntext\n```mermaid\ngraph TD\nC-->D\n```");
        Assert.Equal("graph TD\nA-->B", r.Code);
        Assert.Contains("The response had 2 diagrams; using the first", r.Warnings);
        Assert.DoesNotContain("C-->D", r.Prose);
        Assert.Equal("text", r.Prose);
    }

    [Fact]
    public void UnclosedFence_TakesToEnd_AndIsTruncated()
    {
        var r = X("Sure!\n```mermaid\ngraph TD\n  A-->B\n  B-->C");
        Assert.True(r.Success);
        Assert.True(r.Truncated);
        Assert.Equal("graph TD\n  A-->B\n  B-->C", r.Code);
        Assert.Equal("Sure!", r.Prose);
    }

    [Fact]
    public void UntaggedFence_WithKeyword_IsUsed()
    {
        Assert.Equal("erDiagram\n  A ||--o{ B : has", X("```\nerDiagram\n  A ||--o{ B : has\n```").Code);
    }

    [Fact]
    public void OtherLanguageFence_IsSkipped_ForKeywordFence()
    {
        var r = X("```json\n{\"a\":1}\n```\n```text\nclassDiagram\n  class A\n```");
        Assert.Equal("classDiagram\n  class A", r.Code);
    }

    [Fact]
    public void MermaidFence_PreferredOverEarlierKeywordFence()
    {
        Assert.Equal("graph LR\nX", X("```\ngraph TD\nA\n```\n```mermaid\ngraph LR\nX\n```").Code);
    }

    [Fact]
    public void NoFence_KeywordToEnd()
    {
        var r = X("Here you go\nflowchart LR\n  A --> B\n  B --> C");
        Assert.True(r.Success);
        Assert.Equal("flowchart LR\n  A --> B\n  B --> C", r.Code);
        Assert.Equal("Here you go", r.Prose);
    }

    [Fact]
    public void NoFence_TrailingProse_IsTrimmed()
    {
        var r = X("graph TD\n  A --> B\n  B --> C\n\nThis shows the flow\nHope it helps");
        Assert.Equal("graph TD\n  A --> B\n  B --> C", r.Code);
        Assert.Contains("Hope it helps", r.Prose);
    }

    [Fact]
    public void NoFence_TrailingCapitalizedSentences_WithColons_AreProse()
    {
        var r = X("graph TD\n  A --> B\nNote that this is simple: it has two nodes.\nThe arrow means (roughly) a call.");
        Assert.Equal("graph TD\n  A --> B", r.Code);
    }

    [Fact]
    public void NoFence_SingleTrailingSentenceWithColon_IsKept()
    {
        // only a run of >= 2 sentences counts as prose
        Assert.EndsWith("Alice->>Bob: Hello.", X("sequenceDiagram\nAlice->>Bob: Hello.").Code);
    }

    [Fact]
    public void NoFence_SequenceMessagesEndingWithPeriod_AreKept()
    {
        var code = X("sequenceDiagram\nAlice->>Bob: Hello there.\nBob-->>Alice: Fine thanks.").Code;
        Assert.Equal("sequenceDiagram\nAlice->>Bob: Hello there.\nBob-->>Alice: Fine thanks.", code);
    }

    [Fact]
    public void NoFence_TrailingSequenceNotes_AreKept()
    {
        var code = X("sequenceDiagram\nA->>B: hi\nNote right of B: Thinks.\nNote over A: Waits.").Code;
        Assert.EndsWith("Note over A: Waits.", code);
    }

    [Fact]
    public void ThinkBlock_IsRemoved()
    {
        var r = X("<think>\nMaybe graph TD? ```mermaid nope```\n</think>\n```mermaid\ngraph TD\nA-->B\n```");
        Assert.Equal("graph TD\nA-->B", r.Code);
        Assert.DoesNotContain("Maybe", r.Prose);
    }

    [Fact]
    public void ThinkingBlock_CaseInsensitive_IsRemoved()
    {
        Assert.Equal("pie\n\"a\" : 1", X("<THINKING>graph LR\nreasoning</Thinking>pie\n\"a\" : 1").Code);
    }

    [Fact]
    public void UnclosedLeadingThink_YieldsNothing()
    {
        Assert.False(X("<think>\nLet me think about graph TD\nA-->B and so on").Success);
    }

    [Fact]
    public void StrayLeadingCloseThink_DropsReasoning()
    {
        Assert.Equal("graph TD\nA-->B", X("reasoning about graph LR...\n</think>\n```mermaid\ngraph TD\nA-->B\n```").Code);
    }

    [Fact]
    public void InitDirective_AboveHeader_IsKept()
    {
        var r = X("Here:\n%%{init: {'theme':'dark'}}%%\ngraph TD\n  A-->B");
        Assert.Equal("%%{init: {'theme':'dark'}}%%\ngraph TD\n  A-->B", r.Code);
    }

    [Fact]
    public void FrontMatter_AboveHeader_IsKept()
    {
        var r = X("---\ntitle: Demo\n---\nflowchart TD\n  A-->B");
        Assert.Equal("---\ntitle: Demo\n---\nflowchart TD\n  A-->B", r.Code);
    }

    [Fact]
    public void InitInsideFence_IsKept()
    {
        Assert.StartsWith("%%{init", X("```mermaid\n%%{init: {}}%%\ngraph TD\nA\n```").Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\n ")]
    public void EmptyResponse_Fails(string? text)
    {
        var r = X(text);
        Assert.False(r.Success);
        Assert.Equal("", r.Code);
    }

    [Fact]
    public void OnlyProse_Fails_ButKeepsProse()
    {
        var r = X("I'm sorry, I can't draw that diagram.");
        Assert.False(r.Success);
        Assert.Equal("", r.Code);
        Assert.Equal("I'm sorry, I can't draw that diagram.", r.Prose);
    }

    [Fact]
    public void CrLf_IsNormalized()
    {
        Assert.Equal("graph TD\n  A-->B", X("```mermaid\r\ngraph TD\r\n  A-->B   \r\n```\r\n").Code);
    }

    [Fact]
    public void FourBacktickFence_ContainingThreeBacktickLine()
    {
        var r = X("````mermaid\ngraph TD\n  A[\"```\"]-->B\n```\n  B-->C\n````");
        Assert.Equal("graph TD\n  A[\"```\"]-->B\n```\n  B-->C", r.Code);
        Assert.False(r.Truncated);
    }

    [Fact]
    public void LeadingMermaidWord_IsStripped()
    {
        Assert.Equal("graph TD\nA-->B", X("```\nmermaid\ngraph TD\nA-->B\n```").Code);
        Assert.Equal("graph TD\nA-->B", X("mermaid\ngraph TD\nA-->B").Code);
    }

    [Fact]
    public void BlankLinesAround_Trimmed_InnerIndentKept_TrailingWhitespaceRemoved()
    {
        Assert.Equal("graph TD\n    A-->B\n\n    B-->C", X("```mermaid\n\n\ngraph TD  \n    A-->B\t\n\n    B-->C\n\n```").Code);
    }

    [Fact]
    public void Prose_IsCappedAt1500()
    {
        var r = X(new string('x', 3000) + "\n```mermaid\ngraph TD\nA\n```");
        Assert.True(r.Prose.Length <= MermaidResponseExtractor.MaxProseChars);
        Assert.EndsWith("…", r.Prose);
    }

    [Theory]
    [InlineData("graph TD", true)]
    [InlineData("flowchart LR", true)]
    [InlineData("sequenceDiagram", true)]
    [InlineData("stateDiagram-v2", true)]
    [InlineData("architecture-beta", true)]
    [InlineData("pie title Pets", true)]
    [InlineData("graphic design is fun", false)]
    [InlineData("The graph TD", false)]
    [InlineData("", false)]
    public void StartsWithDiagramKeyword(string line, bool expected)
    {
        Assert.Equal(expected, MermaidResponseExtractor.StartsWithDiagramKeyword(line));
    }

    [Fact]
    public void HugeInput_NeverThrows()
    {
        var text = string.Concat(Enumerable.Repeat("```mermaid\ngraph TD\n", 2000)) + new string('(', 100_000);
        var r = X(text);
        Assert.NotNull(r);
    }
}
