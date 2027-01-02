using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public sealed class DiagramPairingTests
{
    private static string Fence(string code) => "```mermaid\n" + code + "\n```\n\n";

    private static IReadOnlyList<DiagramSourcePair> Pair(string before, string after) =>
        DiagramPairing.Pair(DiagramPairing.Extract(before, true), DiagramPairing.Extract(after, true));

    [Fact]
    public void Extract_ReadsIdTitleHeadingAndLines()
    {
        var doc = "# Top\n\n" + Fence("---\ntitle: Checkout\nid: checkout-flow\n---\ngraph TD\n  A") + "## Second\n\n" + Fence("graph LR\n  %% @id other\n  accTitle: Acc\n  B");
        var d = DiagramPairing.Extract(doc, true);
        Assert.Equal(2, d.Count);
        Assert.Equal(("checkout-flow", "Checkout", "Top"), (d[0].Id, d[0].Title, d[0].Heading));
        Assert.Equal(("other", "Acc", "Second"), (d[1].Id, d[1].Title, d[1].Heading));
        Assert.Equal(4, d[0].ContentStartLine);
        Assert.Equal("flowchart", d[0].Type);
        Assert.Equal("Checkout", d[0].DisplayTitle);
    }

    [Fact]
    public void PairsById_EvenWhenReordered()
    {
        var before = Fence("graph TD\n  %% @id a\n  X --> Y") + Fence("graph TD\n  %% @id b\n  P --> Q");
        var after = Fence("graph TD\n  %% @id b\n  M --> N") + Fence("graph TD\n  %% @id A\n  R --> S");
        var pairs = Pair(before, after);
        Assert.Equal(2, pairs.Count);
        Assert.All(pairs, p => Assert.Equal(DiagramPairingMethod.Id, p.Method));
        Assert.Equal((1, 0), (pairs[0].Before!.Index, pairs[0].After!.Index));
        Assert.Equal((0, 1), (pairs[1].Before!.Index, pairs[1].After!.Index)); // ids match case-insensitively
    }

    [Fact]
    public void PairsByTitle()
    {
        var before = Fence("---\ntitle: One\n---\ngraph TD\n  A") + Fence("---\ntitle: Two\n---\ngraph TD\n  B");
        var after = Fence("---\ntitle: Two\n---\ngraph TD\n  Z") + Fence("---\ntitle: One\n---\ngraph TD\n  Y");
        var pairs = Pair(before, after);
        Assert.All(pairs, p => Assert.Equal(DiagramPairingMethod.Title, p.Method));
        Assert.Equal("Two", pairs[0].Before!.Title);
    }

    [Fact]
    public void InsertedDiagram_DoesNotShiftPairs()
    {
        var a = "graph TD\n  A --> B\n  B --> C";
        var b = "sequenceDiagram\n  X->>Y: hi";
        var before = Fence(a) + Fence(b);
        var after = Fence("graph TD\n  New --> Thing") + Fence(a) + Fence(b);
        var pairs = Pair(before, after);
        Assert.Equal(3, pairs.Count);
        Assert.Null(pairs[0].Before);
        Assert.Equal(DiagramPairingMethod.Unpaired, pairs[0].Method);
        Assert.Equal((0, 1, DiagramPairingMethod.Content), (pairs[1].Before!.Index, pairs[1].After!.Index, pairs[1].Method));
        Assert.Equal((1, 2), (pairs[2].Before!.Index, pairs[2].After!.Index));

        // v1.6 index pairing would have compared diagram 0 with the inserted one
        var doc = StructuralDiffEngine.CompareDocuments(before, after, true);
        Assert.Equal(new[] { 0 }, doc.AddedDiagramIndexes);
        Assert.Equal(0, doc.Diagrams[1].Metrics.Added + doc.Diagrams[1].Metrics.Removed);
    }

    [Fact]
    public void RemovedDiagram_StaysInPlace()
    {
        var a = "graph TD\n  A --> B";
        var c = "graph TD\n  X --> Y --> Z";
        var before = Fence(a) + Fence("pie\n  \"x\" : 1") + Fence(c);
        var after = Fence(a) + Fence(c);
        var pairs = Pair(before, after);
        Assert.Equal(3, pairs.Count);
        Assert.Null(pairs[1].After);
        Assert.Equal(1, pairs[1].Before!.Index);
    }

    [Fact]
    public void IndexFallback_ForDissimilarDiagrams()
    {
        var pairs = Pair(Fence("graph TD\n  A --> B"), Fence("graph TD\n  X --> Y"));
        var only = Assert.Single(pairs);
        Assert.Equal(DiagramPairingMethod.Index, only.Method);
    }

    [Fact]
    public void DuplicateIds_FallThroughToOtherRules()
    {
        var before = Fence("graph TD\n  %% @id dup\n  A --> B") + Fence("graph TD\n  %% @id dup\n  C --> D");
        var after = Fence("graph TD\n  %% @id dup\n  C --> D") + Fence("graph TD\n  %% @id dup\n  A --> B");
        var pairs = Pair(before, after);
        Assert.All(pairs, p => Assert.Equal(DiagramPairingMethod.Content, p.Method));
        Assert.Equal((1, 0), (pairs[0].Before!.Index, pairs[0].After!.Index));
    }

    [Fact]
    public void Jaccard_Basics()
    {
        Assert.Equal(0.5, DiagramPairing.Jaccard(new HashSet<string> { "a", "b" }, new HashSet<string> { "b", "c", "a", "d" }));
        Assert.Equal(0, DiagramPairing.Jaccard(new HashSet<string>(), new HashSet<string>()));
    }
}
