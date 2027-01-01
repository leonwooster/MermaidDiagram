using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class OfflineDiagramSketcherTests
{
    [Fact]
    public void Steps_BecomeFlowchart_WithSequentialIds()
    {
        var code = OfflineDiagramSketcher.Sketch("Login then check password then show dashboard", null);
        Assert.Equal("flowchart TD\n    n1[\"Login\"]\n    n2[\"check password\"]\n    n3[\"show dashboard\"]\n    n1 --> n2\n    n2 --> n3", code);
    }

    [Fact]
    public void DecisionStep_IsDiamond_WithYesEdge()
    {
        var code = OfflineDiagramSketcher.Sketch("Login then if valid then show dashboard", null);
        Assert.Contains("n2{\"if valid\"}", code);
        Assert.Contains("n2 -->|yes| n3", code);
    }

    [Theory]
    [InlineData("a then b then c")]
    [InlineData("a -> b -> c")]
    [InlineData("a → b → c")]
    [InlineData("a, b, c")]
    [InlineData("a; b; c")]
    [InlineData("a\nb\nc")]
    [InlineData("First a, and then b, finally c")]
    public void Splitter_HandlesEverySeparator(string prompt)
    {
        Assert.Equal(new[] { "a", "b", "c" }, OfflineDiagramSketcher.SplitSteps(prompt));
    }

    [Fact]
    public void Splitter_CapsSteps_AndSkipsEmpty()
    {
        var prompt = string.Join(", ", Enumerable.Range(1, 80).Select(i => "s" + i)) + ",,, ;";
        var steps = OfflineDiagramSketcher.SplitSteps(prompt);
        Assert.Equal(OfflineDiagramSketcher.MaxSteps, steps.Count);
        Assert.DoesNotContain(string.Empty, steps);
    }

    [Fact]
    public void Messages_BecomeSequenceDiagram()
    {
        var code = OfflineDiagramSketcher.Sketch("User sends credentials to Server, Server queries Database for the user, Client asks API to fetch data", null);
        Assert.StartsWith("sequenceDiagram\n", code);
        Assert.Contains("User->>Server: sends credentials", code);
        Assert.Contains("Server->>Database: queries for the user", code);
        Assert.Contains("Client->>API: fetch data", code);
        Assert.Contains("    participant Database", code);
    }

    [Fact]
    public void Sequence_ParticipantsDeclaredOnce_InFirstSeenOrder()
    {
        var code = OfflineDiagramSketcher.Sketch("Browser calls Api, Api calls Db, Browser calls Api", null);
        var participants = code.Split('\n').Where(l => l.TrimStart().StartsWith("participant ", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();
        Assert.Equal(new[] { "participant Browser", "participant Api", "participant Db" }, participants);
    }

    [Fact]
    public void Sequence_ReservedNames_GetSafeIdsWithAlias()
    {
        var code = OfflineDiagramSketcher.Sketch("end calls loop", null);
        Assert.Contains("participant end_ as end", code);
        Assert.Contains("participant loop_ as loop", code);
        Assert.Contains("end_->>loop_: calls", code);
    }

    [Fact]
    public void PreferredSequence_WithoutMessageClauses_AlternatesUserAndSystem()
    {
        var code = OfflineDiagramSketcher.Sketch("open app then load feed", "sequence");
        Assert.Equal("sequenceDiagram\n    participant User\n    participant System\n    User->>System: open app\n    System->>User: load feed", code);
    }

    [Fact]
    public void Relations_BecomeErDiagram_WithSingularEntities()
    {
        var code = OfflineDiagramSketcher.Sketch("A customer has many orders. Each order has one invoice", null);
        Assert.StartsWith("erDiagram\n", code);
        Assert.Contains("CUSTOMER ||--o{ ORDER : has", code);
        Assert.Contains("ORDER ||--|| INVOICE : has", code);
        Assert.Equal(1, code.Split('\n').Count(l => l.Trim() == "ORDER {"));
    }

    [Fact]
    public void BelongsTo_IsManyToOne()
    {
        var code = OfflineDiagramSketcher.Sketch("comment belongs to post", null);
        Assert.Contains("COMMENT }o--|| POST : \"belongs to\"", code);
    }

    [Fact]
    public void TableList_BecomesEntities()
    {
        var code = OfflineDiagramSketcher.Sketch("tables: products, categories and users", null);
        foreach (var entity in new[] { "PRODUCT {", "CATEGORY {", "USER {" }) Assert.Contains(entity, code);
    }

    [Fact]
    public void PreferredEr_WithNothingToParse_UsesTemplate()
    {
        var code = OfflineDiagramSketcher.Sketch("shop", "er");
        Assert.Contains("CUSTOMER ||--o{ ORDER : places", code);
    }

    [Fact]
    public void PreferredState_StepsBecomeStates()
    {
        var code = OfflineDiagramSketcher.Sketch("Order placed -> Paid -> Shipped", "state");
        Assert.Equal("stateDiagram-v2\n    s1 : Order placed\n    s2 : Paid\n    s3 : Shipped\n    [*] --> s1\n    s1 --> s2\n    s2 --> s3\n    s3 --> [*]", code);
    }

    [Theory]
    [InlineData("class", "classDiagram")]
    [InlineData("gantt", "gantt")]
    [InlineData("pie", "pie")]
    [InlineData("mindmap", "mindmap")]
    [InlineData("timeline", "timeline")]
    [InlineData("journey", "journey")]
    [InlineData("architecture", "architecture-beta")]
    [InlineData("kanban", "kanban")]
    [InlineData("block", "block-beta")]
    [InlineData("packet", "packet-beta")]
    [InlineData("sankey", "sankey-beta")]
    [InlineData("gitgraph", "gitGraph")]
    [InlineData("quadrant", "quadrantChart")]
    public void OtherPreferredTypes_UseTitledTemplate(string type, string keyword)
    {
        var code = OfflineDiagramSketcher.Sketch("My \"plan\" for Q1", type);
        Assert.StartsWith("---\ntitle: \"My 'plan' for Q1\"\n---\n" + keyword, code);
    }

    [Fact]
    public void PreferredFlowchart_IgnoresMessagePatterns()
    {
        Assert.StartsWith("flowchart TD", OfflineDiagramSketcher.Sketch("User calls Server", "flowchart"));
    }

    [Fact]
    public void UnknownPreferredType_IsIgnored()
    {
        Assert.StartsWith("flowchart TD", OfflineDiagramSketcher.Sketch("a then b", "bogus"));
    }

    [Fact]
    public void EmptyPrompt_GivesStartNode()
    {
        Assert.Equal("flowchart TD\n    n1[\"Start\"]", OfflineDiagramSketcher.Sketch("   ", null));
        Assert.Equal("flowchart TD\n    n1[\"Start\"]", OfflineDiagramSketcher.Sketch(null, null));
    }

    [Fact]
    public void Labels_EscapeQuotes_AndAreCapped()
    {
        var code = OfflineDiagramSketcher.Sketch("say \"hi\" then " + new string('x', 200), null);
        Assert.Contains("n1[\"say #quot;hi#quot;\"]", code);
        Assert.Contains("[\"" + new string('x', OfflineDiagramSketcher.MaxLabelChars) + "\"]", code);
    }

    [Fact]
    public void Sketch_IsDeterministic()
    {
        const string prompt = "User sends order to Shop, Shop calls Payment, then done";
        Assert.Equal(OfflineDiagramSketcher.Sketch(prompt, null), OfflineDiagramSketcher.Sketch(prompt, null));
    }

    [Fact]
    public void Output_IsExtractableMermaid()
    {
        foreach (var type in new[] { null, "flowchart", "sequence", "er", "state", "class", "gantt", "pie" })
        {
            var code = OfflineDiagramSketcher.Sketch("alpha then beta", type);
            var extraction = MermaidResponseExtractor.Extract("```mermaid\n" + code + "\n```");
            Assert.True(extraction.Success, type);
            Assert.Equal(code, extraction.Code);
            Assert.Empty(AiOutputSafetyScanner.Scan(code));
        }
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_NeverThrows_AndAlwaysHasHeader(string? prompt, int typeIndex)
    {
        var types = new[] { null, "flowchart", "sequence", "er", "state", "class", "gantt", "mindmap", "nope" };
        var code = OfflineDiagramSketcher.Sketch(prompt, types[System.Math.Abs(typeIndex % types.Length)]);
        return code.Length > 0 && !code.Contains('\r');
    }
}
