using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.0 P2: one-click refresh of imported diagrams (fence-preserving single SourceEdit).</summary>
public class CodebaseRefreshServiceTests
{
    private static readonly string Root = InMemoryCodebaseFileSource.Root;

    private static CodebaseRefreshService Service(Dictionary<string, string> files, bool exists = true) =>
        new(new CodebaseMermaidGeneratorService(new InMemoryCodebaseFileSource(files)), _ => exists, _ => exists);

    private static async Task<string> GenerateBlockAsync(Dictionary<string, string> files, CodebaseDiagramMode mode = CodebaseDiagramMode.ClassDiagram)
    {
        var result = await new CodebaseMermaidGeneratorService(new InMemoryCodebaseFileSource(files))
            .GenerateAsync(new CodebaseGenerationOptions(Root) { Mode = mode, EmbedImportMetadata = true });
        Assert.True(result.Success, result.ErrorMessage);
        return result.MermaidSource.TrimEnd('\n');
    }

    private static string Markdown(string block, string fence = "```") =>
        "# Architecture\n\nSome prose.\n\n" + fence + "mermaid\n" + block + "\n" + fence.TrimStart() + "\n\nMore prose.\n";

    private static string Apply(string document, SourceEdit edit)
    {
        var lines = MarkdownFenceScanner.SplitLines(document);
        var joined = string.Join("\n", lines);
        var (start, length, text) = edit.GetReplacement(lines);
        return joined.Substring(0, start) + text + joined.Substring(start + length);
    }

    private static Dictionary<string, string> Fixture() => CodebaseMermaidGeneratorServiceTests.ClassFixture();

    private static Dictionary<string, string> Changed()
    {
        var files = Fixture();
        files["src/Domain/Invoice.cs"] = "namespace Shop.Domain;\npublic class Invoice { public Order Order { get; set; } }\n";
        return files;
    }

    // ------------------------------------------------------------------ markdown

    [Fact]
    public async Task Refresh_ChangedSource_ReplacesBodyOnly_FencesStay()
    {
        var document = Markdown(await GenerateBlockAsync(Fixture()));
        var result = await Service(Changed()).RefreshAsync(document, 0, true, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.False(result.Unchanged);
        var edit = Assert.IsType<SourceEdit>(result.Edit);
        Assert.Equal(6, edit.StartLine);
        Assert.DoesNotContain(edit.NewLines, l => l.StartsWith("```", StringComparison.Ordinal));
        Assert.DoesNotContain(edit.ExpectedOldLines, l => l.StartsWith("```", StringComparison.Ordinal));

        var applied = Apply(document, edit);
        var expected = Markdown(await GenerateBlockAsync(Changed()));
        Assert.Equal(expected, applied);
        Assert.StartsWith("Refreshed · +", result.Summary);
        Assert.True(result.AddedLines > 0);
    }

    [Fact]
    public async Task Refresh_EditExpectedOldLines_MatchTheDocument()
    {
        var document = Markdown(await GenerateBlockAsync(Fixture()));
        var result = await Service(Changed()).RefreshAsync(document, 0, true, null, CancellationToken.None);
        var lines = MarkdownFenceScanner.SplitLines(document);

        Assert.Equal(lines.Skip(result.Edit!.StartLine - 1).Take(result.Edit.RemoveLineCount), result.Edit.ExpectedOldLines);
    }

    [Fact]
    public async Task Refresh_NothingChanged_IsUpToDate_NoEdit()
    {
        var document = Markdown(await GenerateBlockAsync(Fixture()));
        var result = await Service(Fixture()).RefreshAsync(document, 0, true, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.True(result.Unchanged);
        Assert.Null(result.Edit);
        Assert.Equal("Already up to date", result.Summary);
        Assert.Equal(CodebaseRefreshService.UpToDateSummary, result.Summary);
    }

    [Fact]
    public async Task Refresh_OnlyHeaderCountChanged_IsUnchangedButRefreshesTheLine()
    {
        var document = Markdown(await GenerateBlockAsync(Fixture()));
        var files = Fixture();
        files["docs/notes.txt"] = "not a source";
        var result = await Service(files).RefreshAsync(document, 0, true, null, CancellationToken.None);

        Assert.True(result.Unchanged);
        var edit = Assert.IsType<SourceEdit>(result.Edit);
        Assert.Contains("(Class Diagram, 8 files)", edit.NewLines[0]);
        Assert.Equal((1, 1), (result.AddedLines, result.RemovedLines));
    }

    [Fact]
    public async Task Refresh_InputsHash_IsUpdated()
    {
        var document = Markdown(await GenerateBlockAsync(Fixture()));
        var result = await Service(Changed()).RefreshAsync(document, 0, true, null, CancellationToken.None);

        Assert.True(ImportMetadataService.TryParse(string.Join("\n", result.Edit!.NewLines), out var meta, out _));
        var fresh = await new CodebaseMermaidGeneratorService(new InMemoryCodebaseFileSource(Changed())).GenerateAsync(new CodebaseGenerationOptions(Root) { Mode = CodebaseDiagramMode.ClassDiagram });
        Assert.Equal(fresh.InputsHash, meta.InputsHash);
        Assert.Equal(meta, result.Metadata);
    }

    [Fact]
    public async Task Refresh_KeepsUserCommentLinesAtTheirPositions()
    {
        var block = await GenerateBlockAsync(Fixture());
        var lines = block.Split('\n').ToList();
        lines.Insert(1, "%% owner: platform team");
        lines.Insert(3, "%%{init: {'theme':'neutral'}}%%");
        lines.Insert(4, "%% keep me too");
        var document = Markdown(string.Join("\n", lines));

        var result = await Service(Changed()).RefreshAsync(document, 0, true, null, CancellationToken.None);
        var newLines = result.Edit!.NewLines;

        Assert.StartsWith("%% Generated by MermaidDiagram", newLines[0]);
        Assert.Equal("%% owner: platform team", newLines[1]);
        Assert.StartsWith("%% mermaid-import:", newLines[2]);
        Assert.Equal("%%{init: {'theme':'neutral'}}%%", newLines[3]);
        Assert.Equal("%% keep me too", newLines[4]);
        Assert.Equal("classDiagram", newLines[5]);
    }

    [Fact]
    public async Task Refresh_CommentsInsideTheBody_AreRegenerated()
    {
        var block = (await GenerateBlockAsync(Fixture())).Replace("classDiagram\n", "classDiagram\n  %% inside body\n", StringComparison.Ordinal);
        var result = await Service(Changed()).RefreshAsync(Markdown(block), 0, true, null, CancellationToken.None);
        Assert.DoesNotContain("  %% inside body", result.Edit!.NewLines);
    }

    [Fact]
    public async Task Refresh_KeepsSourceAsWritten()
    {
        var block = (await GenerateBlockAsync(Fixture())).Replace($"source=\"{Root}\"", "source=\"..\"", StringComparison.Ordinal);
        var documentPath = Path.Combine(Path.GetFullPath(Root), "docs", "arch.md");

        var result = await Service(Changed()).RefreshAsync(Markdown(block), 0, true, documentPath, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Contains(result.Edit!.NewLines, l => l.Contains("source=\"..\"", StringComparison.Ordinal));
        Assert.Contains(result.Edit.NewLines, l => l.Contains("[\"Invoice\"]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refresh_SecondDiagram_OnlyTouchesThatBlock()
    {
        var generated = await GenerateBlockAsync(Fixture());
        var document = "```mermaid\ngraph TD\n  A --> B\n```\n\n<!-- mermaid-drift: source=. mode=class -->\n```mermaid\n" + generated + "\n```\n";

        var result = await Service(Changed()).RefreshAsync(document, 1, true, null, CancellationToken.None);
        var applied = Apply(document, result.Edit!);

        Assert.StartsWith("```mermaid\ngraph TD\n  A --> B\n```\n\n<!-- mermaid-drift: source=. mode=class -->\n```mermaid\n%% Generated", applied);
        Assert.EndsWith("\n```\n", applied);
        Assert.Contains("[\"Invoice\"]", applied);
    }

    [Fact]
    public async Task Refresh_IndentedFence_KeepsIndentation()
    {
        var block = string.Join("\n", (await GenerateBlockAsync(Fixture())).Split('\n').Select(l => "  " + l));
        var document = "- item\n\n  ```mermaid\n" + block + "\n  ```\n";

        var result = await Service(Changed()).RefreshAsync(document, 0, true, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.All(result.Edit!.NewLines.Where(l => l.Length > 0), l => Assert.StartsWith("  ", l));
    }

    [Fact]
    public async Task Refresh_CrLfDocument_Works()
    {
        var document = Markdown(await GenerateBlockAsync(Fixture())).Replace("\n", "\r\n", StringComparison.Ordinal);
        var result = await Service(Changed()).RefreshAsync(document, 0, true, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.False(result.Unchanged);
        Assert.DoesNotContain(result.Edit!.NewLines, l => l.Contains('\r'));
    }

    // ------------------------------------------------------------------ plain .mmd

    [Fact]
    public async Task Refresh_PlainMmd_ReplacesTheWholeDiagram()
    {
        var document = await GenerateBlockAsync(Fixture()) + "\n";
        var result = await Service(Changed()).RefreshAsync(document, 0, false, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Equal(1, result.Edit!.StartLine);
        Assert.Equal(await GenerateBlockAsync(Changed()) + "\n", Apply(document, result.Edit));
    }

    [Fact]
    public async Task Refresh_PlainMmd_WithDriftMarkerOnTop_KeepsIt()
    {
        var document = "%% mermaid-drift: source=. mode=class\n" + await GenerateBlockAsync(Fixture()) + "\n";
        var result = await Service(Changed()).RefreshAsync(document, 0, false, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Equal("%% mermaid-drift: source=. mode=class", result.Edit!.NewLines[0]);
        Assert.StartsWith("%% Generated by MermaidDiagram", result.Edit.NewLines[1]);
    }

    [Fact]
    public async Task Refresh_ProjectDependenciesDiagram()
    {
        var files = CodebaseProjectParsersTests.SolutionFixture();
        var document = Markdown(await GenerateBlockAsync(files, CodebaseDiagramMode.ProjectDependencies));
        files["src/New/New.csproj"] = "<Project><ItemGroup><ProjectReference Include=\"..\\Shop.Web\\Shop.Web.csproj\" /></ItemGroup></Project>";

        var result = await Service(files).RefreshAsync(document, 0, true, null, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Contains(result.Edit!.NewLines, l => l.Contains("[\"New\"]", StringComparison.Ordinal));
        Assert.Contains("(Project Dependencies, 5 files)", result.Edit.NewLines[0]);
    }

    // ------------------------------------------------------------------ failures

    [Fact]
    public async Task Refresh_NoMetadata_Fails()
    {
        var result = await Service(Fixture()).RefreshAsync(Markdown("graph TD\n  A --> B"), 0, true, null, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Contains("no import metadata", result.Error);
        Assert.Null(result.Edit);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(5)]
    public async Task Refresh_BadIndex_Fails(int index)
    {
        var result = await Service(Fixture()).RefreshAsync(Markdown(await GenerateBlockAsync(Fixture())), index, true, null, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Equal("There is no diagram to refresh here.", result.Error);
    }

    [Fact]
    public async Task Refresh_RelativeSourceInUnsavedDocument_Fails()
    {
        var block = (await GenerateBlockAsync(Fixture())).Replace($"source=\"{Root}\"", "source=\"src\"", StringComparison.Ordinal);
        var result = await Service(Fixture()).RefreshAsync(Markdown(block), 0, true, null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Save the document first", result.Error);
        Assert.NotNull(result.Metadata);
    }

    [Fact]
    public async Task Refresh_MissingSource_Fails()
    {
        var result = await Service(Fixture(), exists: false).RefreshAsync(Markdown(await GenerateBlockAsync(Fixture())), 0, true, null, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Contains("no longer exists", result.Error);
    }

    [Fact]
    public async Task Refresh_NewerMetadataVersion_Fails()
    {
        var block = (await GenerateBlockAsync(Fixture())).Replace("mermaid-import: v=1", "mermaid-import: v=9", StringComparison.Ordinal);
        var result = await Service(Fixture()).RefreshAsync(Markdown(block), 0, true, null, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Contains("newer version", result.Error);
    }

    [Fact]
    public async Task Refresh_UncSource_IsRefused()
    {
        var block = (await GenerateBlockAsync(Fixture())).Replace($"source=\"{Root}\"", "source=\"//evil/share\"", StringComparison.Ordinal);
        var result = await Service(Fixture()).RefreshAsync(Markdown(block), 0, true, null, CancellationToken.None);
        Assert.False(result.Success);
        Assert.Contains("UNC", result.Error);
    }

    [Fact]
    public async Task Refresh_GenerationFailure_IsReported()
    {
        var block = await GenerateBlockAsync(Fixture());
        var result = await Service(new Dictionary<string, string> { ["readme.md"] = "x" }).RefreshAsync(Markdown(block), 0, true, null, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("No classes, interfaces, records or enums were found.", result.Error);
    }

    [Fact]
    public async Task Refresh_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var document = Markdown(await GenerateBlockAsync(Fixture()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(Fixture()).RefreshAsync(document, 0, true, null, cts.Token));
    }

    [Fact]
    public async Task Refresh_EmptyDocument_Fails()
    {
        var result = await Service(Fixture()).RefreshAsync(string.Empty, 0, false, null, CancellationToken.None);
        Assert.False(result.Success);
    }

    // ------------------------------------------------------------------ line counting

    [Theory]
    [InlineData("a,b,c", "a,b,c", 0, 0)]
    [InlineData("a,b,c", "a,x,c", 1, 1)]
    [InlineData("a,b", "a,b,c,d", 2, 0)]
    [InlineData("a,b,c", "c", 0, 2)]
    [InlineData("", "a", 1, 1)]
    public void CountLineChanges_IsALineDiff(string before, string after, int added, int removed)
    {
        Assert.Equal((added, removed), CodebaseRefreshService.CountLineChanges(before.Split(','), after.Split(',')));
    }

    [Property(MaxTest = 100)]
    public bool Fuzz_Refresh_NeverThrows(string text, bool markdown, int index)
    {
        var service = Service(Fixture());
        var document = markdown ? "```mermaid\n%% mermaid-import: " + (text ?? string.Empty) + "\nclassDiagram\n```\n" : text ?? string.Empty;
        var result = service.RefreshAsync(document, index % 3, markdown, null, CancellationToken.None).GetAwaiter().GetResult();
        return result.Success || result.Error != null;
    }
}
