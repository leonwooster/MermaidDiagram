using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v1.5.0 sidebar views: Workspace.SidebarView accepts Files, Search, Diagrams and Outline.</summary>
public sealed class WorkspaceSettingsServiceV150Tests
{
    [Theory]
    [InlineData("Files", "Files")]
    [InlineData("Search", "Search")]
    [InlineData("Diagrams", "Diagrams")]
    [InlineData("Outline", "Outline")]
    [InlineData("search", "Search")]
    [InlineData(" DIAGRAMS ", "Diagrams")]
    [InlineData("files", "Files")]
    [InlineData("Git", "Outline")]
    [InlineData("", "Outline")]
    public void LoadSidebarView_NormalisesStoredValue(string stored, string expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(WorkspaceSettingsService.SidebarViewKey, stored);
        Assert.Equal(expected, new WorkspaceSettingsService(store, _ => true).LoadSidebarView());
    }

    [Fact]
    public void LoadSidebarView_MissingOrNonString_IsOutline()
    {
        Assert.Equal(WorkspaceSettingsService.OutlineView, new WorkspaceSettingsService(new InMemoryKeyValueStore()).LoadSidebarView());
        var store = new InMemoryKeyValueStore();
        store.Set(WorkspaceSettingsService.SidebarViewKey, 3.0);
        Assert.Equal(WorkspaceSettingsService.OutlineView, new WorkspaceSettingsService(store).LoadSidebarView());
    }

    [Theory]
    [InlineData("Search", "Search")]
    [InlineData("diagrams", "Diagrams")]
    [InlineData("Files", "Files")]
    [InlineData("nonsense", "Outline")]
    public void SaveSidebarView_WritesCanonicalName(string view, string expected)
    {
        var store = new InMemoryKeyValueStore();
        var service = new WorkspaceSettingsService(store);

        service.SaveSidebarView(view);

        Assert.True(store.TryGetValue(WorkspaceSettingsService.SidebarViewKey, out var value));
        Assert.Equal(expected, value);
        Assert.Equal(expected, service.LoadSidebarView());
    }

    [Fact]
    public void ViewConstants_AndOrder()
    {
        Assert.Equal("Search", WorkspaceSettingsService.SearchView);
        Assert.Equal("Diagrams", WorkspaceSettingsService.DiagramsView);
        Assert.Equal(new[] { "Files", "Search", "Diagrams", "Outline" }, WorkspaceSettingsService.SidebarViews);
    }

    [Fact]
    public void FilesView_StillComparesEqual_ForExistingCallers()
    {
        var store = new InMemoryKeyValueStore();
        var service = new WorkspaceSettingsService(store);
        service.SaveSidebarView("files");
        Assert.True(service.LoadSidebarView() == WorkspaceSettingsService.FilesView);
    }
}
