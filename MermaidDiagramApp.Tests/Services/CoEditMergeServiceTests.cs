using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

public class CoEditMergeServiceTests
{
    private static CoEditMergeResult M(string b, string o, string t) => CoEditMergeService.ThreeWayMerge(b, o, t);

    [Fact]
    public void AllEqual_NoHunks()
    {
        var r = M("a\nb\n", "a\nb\n", "a\nb\n");
        Assert.Equal("a\nb\n", r.Text);
        Assert.False(r.Conflict);
        Assert.Equal(0, r.Hunks);
    }

    [Fact]
    public void OnlyTheirsChanged_TakesTheirs()
    {
        var r = M("a\nb\nc\n", "a\nb\nc\n", "a\nB\nc\n");
        Assert.Equal("a\nB\nc\n", r.Text);
        Assert.False(r.Conflict);
        Assert.Equal(1, r.Hunks);
    }

    [Fact]
    public void OnlyOursChanged_KeepsOurs()
    {
        var r = M("a\nb\nc\n", "a\nX\nc\n", "a\nb\nc\n");
        Assert.Equal("a\nX\nc\n", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void NonOverlappingEdits_BothApplied()
    {
        var r = M("1\n2\n3\n4\n5\n", "ONE\n2\n3\n4\n5\n", "1\n2\n3\n4\nFIVE\n");
        Assert.Equal("ONE\n2\n3\n4\nFIVE\n", r.Text);
        Assert.False(r.Conflict);
        Assert.Equal(2, r.Hunks);
    }

    [Fact]
    public void OverlappingEdits_TheirsWins_Conflict()
    {
        var r = M("1\n2\n3\n", "1\nOURS\n3\n", "1\nTHEIRS\n3\n");
        Assert.Equal("1\nTHEIRS\n3\n", r.Text);
        Assert.True(r.Conflict);
    }

    [Fact]
    public void OverlapOnlyAffectsThatHunk_OtherOursHunkKept()
    {
        var r = M("1\n2\n3\n4\n5\n", "1\nO2\n3\n4\nO5\n", "1\nT2\n3\n4\n5\n");
        Assert.Equal("1\nT2\n3\n4\nO5\n", r.Text);
        Assert.True(r.Conflict);
    }

    [Fact]
    public void IdenticalChanges_Deduplicated_NoConflict()
    {
        var r = M("a\nb\nc\n", "a\nSAME\nc\n", "a\nSAME\nc\n");
        Assert.Equal("a\nSAME\nc\n", r.Text);
        Assert.False(r.Conflict);
        Assert.Equal(1, r.Hunks);
    }

    [Fact]
    public void IdenticalInsertions_Deduplicated()
    {
        var r = M("a\nb\n", "a\nNEW\nb\n", "a\nNEW\nb\n");
        Assert.Equal("a\nNEW\nb\n", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void DifferentInsertionsAtSamePoint_Conflict_TheirsWins()
    {
        var r = M("a\nb\n", "a\nOURS\nb\n", "a\nTHEIRS\nb\n");
        Assert.Equal("a\nTHEIRS\nb\n", r.Text);
        Assert.True(r.Conflict);
    }

    [Fact]
    public void InsertionsAtDifferentPoints_BothKept()
    {
        var r = M("a\nb\nc\n", "O\na\nb\nc\n", "a\nb\nc\nT\n");
        Assert.Equal("O\na\nb\nc\nT\n", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void DeleteVsEditElsewhere_BothApplied()
    {
        var r = M("a\nb\nc\nd\n", "a\nc\nd\n", "a\nb\nc\nD\n");
        Assert.Equal("a\nc\nD\n", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void DeleteVsEditSameLine_TheirsWins()
    {
        var r = M("a\nb\nc\n", "a\nc\n", "a\nB2\nc\n");
        Assert.Equal("a\nB2\nc\n", r.Text);
        Assert.True(r.Conflict);
    }

    [Fact]
    public void BothDeleteSameLine_Deduplicated()
    {
        var r = M("a\nb\nc\n", "a\nc\n", "a\nc\n");
        Assert.Equal("a\nc\n", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void AdjacentEdits_NotConflicting()
    {
        var r = M("a\nb\nc\nd\n", "a\nB\nc\nd\n", "a\nb\nC\nd\n");
        Assert.Equal("a\nB\nC\nd\n", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void CrLf_OursDominant_Restored()
    {
        var r = M("a\r\nb\r\nc\r\n", "A\r\nb\r\nc\r\n", "a\nb\nC\n");
        Assert.Equal("A\r\nb\r\nC\r\n", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void Lf_OursDominant_TheirsCrLfNormalized()
    {
        var r = M("a\nb\n", "a\nb\n", "a\r\nB\r\n");
        Assert.Equal("a\nB\n", r.Text);
    }

    [Fact]
    public void LineEndingOnlyDifferences_AreNotChanges()
    {
        var r = M("a\nb\n", "a\r\nb\r\n", "a\nb\n");
        Assert.Equal("a\r\nb\r\n", r.Text);
        Assert.Equal(0, r.Hunks);
    }

    [Fact]
    public void NoLineEndingsInOurs_UsesTheirs()
    {
        Assert.Null(CoEditMergeService.DominantLineEnding("x"));
        var r = M("", "", "a\r\nb");
        Assert.Equal("a\r\nb", r.Text);
    }

    [Theory]
    [InlineData("a\r\nb\r\nc\n", "\r\n")]
    [InlineData("a\nb\nc\r\n", "\n")]
    [InlineData("a\rb\rc\n", "\r")]
    [InlineData("a\r\nb\n", "\n")]
    public void DominantLineEnding(string text, string expected)
    {
        Assert.Equal(expected, CoEditMergeService.DominantLineEnding(text));
    }

    [Fact]
    public void TrailingNewline_AddedByTheirs_Kept()
    {
        var r = M("a\nb", "A\nb", "a\nb\n");
        Assert.Equal("A\nb\n", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void EmptyBase_BothAddDifferent_Conflict()
    {
        var r = M("", "ours", "theirs");
        Assert.Equal("theirs", r.Text);
        Assert.True(r.Conflict);
    }

    [Fact]
    public void NullInputs_TreatedAsEmpty()
    {
        var r = CoEditMergeService.ThreeWayMerge(null, null, "x");
        Assert.Equal("x", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void MermaidDiagram_TwoEditorsDifferentNodes()
    {
        var b = "graph TD\n  A[Start] --> B[Process]\n  B --> C[End]\n  C --> D[Archive]\n";
        var o = "graph TD\n  A[Begin] --> B[Process]\n  B --> C[End]\n  C --> D[Archive]\n";
        var t = "graph TD\n  A[Start] --> B[Process]\n  B --> C[End]\n  C --> D[Archive]\n  D --> E[Report]\n";
        var r = M(b, o, t);
        Assert.Equal("graph TD\n  A[Begin] --> B[Process]\n  B --> C[End]\n  C --> D[Archive]\n  D --> E[Report]\n", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void LargeDocument_MergesWithoutThrowing()
    {
        var lines = Enumerable.Range(0, 5000).Select(i => "line " + i).ToList();
        var b = string.Join("\n", lines);
        var oursLines = lines.ToList(); oursLines[10] = "OURS";
        var theirsLines = lines.ToList(); theirsLines[4000] = "THEIRS";
        var r = M(b, string.Join("\n", oursLines), string.Join("\n", theirsLines));
        Assert.Contains("OURS", r.Text);
        Assert.Contains("THEIRS", r.Text);
        Assert.False(r.Conflict);
    }

    [Fact]
    public void MultipleOverlaps_ChainedCluster_TheirsWins()
    {
        var r = M("1\n2\n3\n4\n", "1\nA\nB\n4\n", "1\n2\nX\n4\n");
        Assert.Equal("1\n2\nX\n4\n", r.Text);
        Assert.True(r.Conflict);
    }
}
