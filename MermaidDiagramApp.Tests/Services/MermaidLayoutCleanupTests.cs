using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class MermaidLayoutCleanupTests
{
    private static string N(string s) => MermaidLayoutCleanup.Normalize(s);

    [Fact]
    public void Flowchart_IndentsSplitsAndSpacesLinks()
    {
        var input = "graph TD\n  A[Start]-->B{Is valid?};B-->|yes|C[Done]\n\n\n  subgraph one\n  C-->D\n  end\n";
        Assert.Equal("graph TD\n    A[Start] --> B{Is valid?}\n    B -->|yes| C[Done]\n\n    subgraph one\n        C --> D\n    end\n", N(input));
    }

    [Theory]
    [InlineData("A-->B", "A --> B")]
    [InlineData("A   -->   B", "A --> B")]
    [InlineData("A---B", "A --- B")]
    [InlineData("A==>B", "A ==> B")]
    [InlineData("A-.->B", "A -.-> B")]
    [InlineData("A<-->B", "A <--> B")]
    [InlineData("A--->B", "A ---> B")]
    [InlineData("A-->|label|B", "A -->|label| B")]
    [InlineData("A & B-->C", "A & B --> C")]
    [InlineData("A-->B-->C", "A --> B --> C")]
    public void Links_GetOneSpaceEachSide(string statement, string expected)
    {
        Assert.Equal("flowchart LR\n    " + expected, N("flowchart LR\n" + statement));
    }

    [Theory]
    [InlineData("A[\"x-->y\"]-->B", "A[\"x-->y\"] --> B")]
    [InlineData("A[a --- b]-->B", "A[a --- b] --> B")]
    [InlineData("A-- text -->B", "A-- text -->B")]
    public void LinksInsideLabels_OrTextLinks_AreUntouched(string statement, string expected)
    {
        Assert.Equal("flowchart LR\n    " + expected, N("flowchart LR\n" + statement));
    }

    [Fact]
    public void Semicolons_InsideLabelsOrStyles_DoNotSplit()
    {
        var input = "flowchart TD\nA[\"a;b\"]-->B\nclassDef hot fill:#f96;stroke:#333\nstyle A fill:#f9f;color:#000";
        Assert.Equal("flowchart TD\n    A[\"a;b\"] --> B\n    classDef hot fill:#f96;stroke:#333\n    style A fill:#f9f;color:#000", N(input));
    }

    [Fact]
    public void TrailingSemicolon_IsDropped()
    {
        Assert.Equal("flowchart TD\n    A --> B", N("flowchart TD\nA-->B;"));
    }

    [Fact]
    public void Comments_AreKeptVerbatim()
    {
        var input = "flowchart TD\n      %%   odd   comment\nA-->B %% trailing\n";
        Assert.Equal("flowchart TD\n      %%   odd   comment\n    A-->B %% trailing\n", N(input));
    }

    [Fact]
    public void FrontMatter_AndInit_AreKept()
    {
        var input = "---\ntitle: Demo   \nconfig:\n  theme: dark\n---\n%%{init: {\"flowchart\": {\"curve\": \"basis\"}}}%%\nflowchart TD\nA-->B";
        Assert.Equal("---\ntitle: Demo\nconfig:\n  theme: dark\n---\n%%{init: {\"flowchart\": {\"curve\": \"basis\"}}}%%\nflowchart TD\n    A --> B", N(input));
    }

    [Fact]
    public void NestedSubgraphs_IndentPerLevel()
    {
        var input = "flowchart TD\nsubgraph outer\nsubgraph inner\nA\nend\nB\nend\n";
        Assert.Equal("flowchart TD\n    subgraph outer\n        subgraph inner\n            A\n        end\n        B\n    end\n", N(input));
    }

    [Fact]
    public void Sequence_Blocks_AndElse()
    {
        var input = "sequenceDiagram\nAlice->>Bob: hi\nloop every min\nBob->>Alice: ping\nalt ok\nAlice->>Bob: x\nelse bad\nAlice->>Bob: y\nend\nend\n";
        Assert.Equal("sequenceDiagram\n    Alice->>Bob: hi\n    loop every min\n        Bob->>Alice: ping\n        alt ok\n            Alice->>Bob: x\n        else bad\n            Alice->>Bob: y\n        end\n    end\n", N(input));
    }

    [Fact]
    public void Sequence_ArrowsAreNotRespaced()
    {
        Assert.Equal("sequenceDiagram\n    A->>B: x-->y", N("sequenceDiagram\nA->>B: x-->y"));
    }

    [Fact]
    public void ClassAndErBraces_Indent()
    {
        Assert.Equal("classDiagram\n    class Animal {\n        +int age\n    }\n    Animal <|-- Duck", N("classDiagram\nclass Animal {\n+int age\n}\nAnimal <|-- Duck"));
        Assert.Equal("erDiagram\n    CUSTOMER {\n        string name\n    }", N("erDiagram\n  CUSTOMER {\n      string name\n  }"));
    }

    [Fact]
    public void StateComposite_AndNotes_Indent()
    {
        var input = "stateDiagram-v2\nstate Busy {\n[*] --> Working\n}\nnote right of Busy\ntext\nend note";
        Assert.Equal("stateDiagram-v2\n    state Busy {\n        [*] --> Working\n    }\n    note right of Busy\n        text\n    end note", N(input));
    }

    [Theory]
    [InlineData("mindmap\n  root\n    child   \n      grandchild")]
    [InlineData("kanban\n  todo\n    t1")]
    [InlineData("gantt\n  title X\n    section A")]
    public void IndentSensitiveTypes_OnlyLoseTrailingWhitespace(string input)
    {
        var expected = string.Join("\n", input.Split('\n').Select(l => l.TrimEnd()));
        Assert.Equal(expected, N(input));
    }

    [Fact]
    public void BlankRuns_Collapse_AndEdgesAreTrimmed()
    {
        Assert.Equal("flowchart TD\n\n    A\n\n    B", N("\n\n\nflowchart TD\n\n\n\nA\n\n\nB\n\n\n"[..^3]));
    }

    [Fact]
    public void CrLf_IsPreserved()
    {
        Assert.Equal("flowchart TD\r\n    A --> B\r\n", N("flowchart TD\r\nA-->B   \r\n"));
    }

    [Fact]
    public void UnbalancedEnd_NeverGoesNegative()
    {
        Assert.Equal("flowchart TD\n    end\n    A", N("flowchart TD\nend\nA"));
    }

    [Fact]
    public void NullEmptyAndHuge_AreReturnedAsIs()
    {
        Assert.Equal(string.Empty, N(null!));
        Assert.Equal(string.Empty, N(string.Empty));
        var huge = "flowchart TD\n" + new string('A', MermaidLayoutCleanup.MaxChars);
        Assert.Same(huge, N(huge));
    }

    [Fact]
    public void AlreadyClean_IsUnchanged()
    {
        const string clean = "flowchart LR\n    A[One] --> B[Two]\n    subgraph g\n        B --> C\n    end";
        Assert.Equal(clean, N(clean));
    }

    [Property(MaxTest = 200)]
    public bool Property_Idempotent(int seed)
    {
        var random = new Random(seed);
        var pool = new[]
        {
            "flowchart TD", "graph LR", "sequenceDiagram", "classDiagram", "stateDiagram-v2", "erDiagram", "mindmap",
            "A-->B", "A-->|x|B;B---C", "subgraph s", "end", "  %% c  ", "", "   ", "loop x", "else", "class A {", "}", "A[\"q;r\"]",
            "A-- t -->B", "note right of A", "end note", "classDef c fill:#f;stroke:#0", "---", "title: x", "%%{init: {}}%%", "  deep\tline  ",
        };
        var lines = Enumerable.Range(0, random.Next(0, 20)).Select(_ => pool[random.Next(pool.Length)]);
        var text = string.Join(random.Next(2) == 0 ? "\n" : "\r\n", lines);
        var once = N(text);
        return N(once) == once;
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_NeverThrows(string? text) => N(text ?? string.Empty) != null;
}
