using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Re-pointing a tab at a new file (Save As) and the duplicate-open lookup that depends on it.
/// </summary>
public class TabServiceFilePathTests
{
    private static readonly string Docs = Path.Combine(Path.GetTempPath(), "docs");

    [Fact]
    public void UpdateTabFilePath_RenamesTabAndMakesItFindable()
    {
        var service = new TabService();
        var tab = service.AddTab(string.Empty, "graph TD", ContentType.Mermaid);

        var path = Path.Combine(Docs, "diagram.mmd");
        service.UpdateTabFilePath(tab.Id, path);

        Assert.Equal("diagram.mmd", tab.FileName);
        Assert.Same(tab, service.FindTabByFilePath(path.ToUpperInvariant()));
    }

    [Fact]
    public void UpdateTabFilePath_PreservesContentAndDirtyState()
    {
        var service = new TabService();
        var tab = service.AddTab(Path.Combine(Docs, "a.md"), "# unsaved", ContentType.Markdown);
        service.MarkDirty(tab.Id, true);

        service.UpdateTabFilePath(tab.Id, Path.Combine(Docs, "b.md"));

        Assert.Equal("# unsaved", tab.EditorContent);
        Assert.True(tab.IsDirty);
        Assert.Null(service.FindTabByFilePath(Path.Combine(Docs, "a.md")));
    }

    [Fact]
    public void UpdateTabFilePath_UnknownTabOrNullPath_IsSafe()
    {
        var service = new TabService();
        var tab = service.AddTab(Path.Combine(Docs, "a.md"), string.Empty, ContentType.Markdown);

        service.UpdateTabFilePath(Guid.NewGuid(), Path.Combine(Docs, "x.md"));
        service.UpdateTabFilePath(tab.Id, null!);

        Assert.Equal(string.Empty, tab.FilePath);
        Assert.Equal("Untitled", tab.FileName);
    }

    [Fact]
    public void ReopeningOpenFile_FindsExistingTabWithUnsavedEdits()
    {
        // OpenFileInTabAsync relies on this lookup to switch to the open tab instead of
        // overwriting its unsaved editor content with the file on disk.
        var service = new TabService();
        var tab = service.AddTab(Path.Combine(Docs, "notes.md"), "# on disk", ContentType.Markdown);
        service.UpdateTabContent(tab.Id, "# edited, not saved");
        service.MarkDirty(tab.Id, true);

        var existing = service.FindTabByFilePath(Path.Combine(Docs, "NOTES.md"));

        Assert.Same(tab, existing);
        Assert.Equal("# edited, not saved", existing!.EditorContent);
        Assert.True(existing.IsDirty);
    }
}
