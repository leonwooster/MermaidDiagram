using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>PrDiagramDiffService.ParseNameStatus: git diff --name-status -z output.</summary>
public class PrDiffNameStatusParserTests
{
    [Fact]
    public void NullOrEmpty_GivesNothing()
    {
        Assert.Empty(PrDiagramDiffService.ParseNameStatus(null));
        Assert.Empty(PrDiagramDiffService.ParseNameStatus(""));
    }

    [Theory]
    [InlineData("A", PrFileStatus.Added)]
    [InlineData("M", PrFileStatus.Modified)]
    [InlineData("D", PrFileStatus.Deleted)]
    [InlineData("T", PrFileStatus.Modified)]
    public void SinglePathCodes_Map(string code, PrFileStatus expected)
    {
        var entry = Assert.Single(PrDiagramDiffService.ParseNameStatus(code + "\0docs/a.md\0"));
        Assert.Equal(expected, entry.Status);
        Assert.Equal("docs/a.md", entry.Path);
        Assert.Null(entry.OldPath);
    }

    [Fact]
    public void Rename_HasOldAndNewPath()
    {
        var entry = Assert.Single(PrDiagramDiffService.ParseNameStatus("R100\0old/a.md\0new/b.md\0"));
        Assert.Equal(PrFileStatus.Renamed, entry.Status);
        Assert.Equal("new/b.md", entry.Path);
        Assert.Equal("old/a.md", entry.OldPath);
    }

    [Fact]
    public void PartialRename_ScoreIsIgnored()
    {
        var entry = Assert.Single(PrDiagramDiffService.ParseNameStatus("R087\0a.mmd\0b.mmd\0"));
        Assert.Equal(PrFileStatus.Renamed, entry.Status);
        Assert.Equal("b.mmd", entry.Path);
    }

    [Fact]
    public void Copy_IsAddedWithSource()
    {
        var entry = Assert.Single(PrDiagramDiffService.ParseNameStatus("C075\0a.md\0copy.md\0"));
        Assert.Equal(PrFileStatus.Added, entry.Status);
        Assert.Equal("copy.md", entry.Path);
        Assert.Equal("a.md", entry.OldPath);
    }

    [Fact]
    public void MixedEntries_KeepOrder()
    {
        var entries = PrDiagramDiffService.ParseNameStatus("M\0a.md\0A\0b.mmd\0R100\0c.md\0d.md\0D\0e.md\0");
        Assert.Equal(new[] { "a.md", "b.mmd", "d.md", "e.md" }, entries.Select(e => e.Path));
        Assert.Equal(new[] { PrFileStatus.Modified, PrFileStatus.Added, PrFileStatus.Renamed, PrFileStatus.Deleted }, entries.Select(e => e.Status));
    }

    [Fact]
    public void PathsWithSpacesTabsAndUnicode_AreKeptVerbatim()
    {
        var entries = PrDiagramDiffService.ParseNameStatus("M\0my docs/ärch\tflow.md\0A\0-dash.md\0");
        Assert.Equal("my docs/ärch\tflow.md", entries[0].Path);
        Assert.Equal("-dash.md", entries[1].Path);
    }

    [Fact]
    public void UnknownCodes_AreSkippedWithTheirPath()
    {
        var entries = PrDiagramDiffService.ParseNameStatus("U\0conflict.md\0X\0weird.md\0M\0ok.md\0");
        var entry = Assert.Single(entries);
        Assert.Equal("ok.md", entry.Path);
    }

    [Fact]
    public void TruncatedOutput_DoesNotThrow()
    {
        Assert.Empty(PrDiagramDiffService.ParseNameStatus("M"));
        Assert.Empty(PrDiagramDiffService.ParseNameStatus("R100\0only-old.md"));
        var entries = PrDiagramDiffService.ParseNameStatus("M\0a.md\0R100\0b.md");
        Assert.Single(entries);
    }

    [Fact]
    public void NoTrailingNul_StillParses()
    {
        var entry = Assert.Single(PrDiagramDiffService.ParseNameStatus("M\0a.md"));
        Assert.Equal("a.md", entry.Path);
    }

    [Fact]
    public void LowercaseCodes_AreAccepted()
    {
        var entry = Assert.Single(PrDiagramDiffService.ParseNameStatus("m\0a.md\0"));
        Assert.Equal(PrFileStatus.Modified, entry.Status);
    }
}
