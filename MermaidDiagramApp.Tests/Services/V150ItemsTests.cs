using System.ComponentModel;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// The pure pieces behind the v1.5.0 UI: grouped Search rows (file headers + match rows), the
/// Diagrams view rows / type filter / summary, Split Compare picker entries, the Theme Studio preset
/// list rows and groups, and the converters (whose WinRT brush / template parts can't be created on
/// a test host, so only their pure logic and type shape are checked).
/// </summary>
public class V150ItemsTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "v150-items");

    private static string P(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

    private static WorkspaceSearchResult Result(string relative, int line, int column, int length, string excerpt, int count = 1) =>
        new(P(relative.Split('/')), relative, line, column, length, excerpt)
        {
            MatchCountOnLine = count,
            ExcerptMatchStart = column - 1,
            ExcerptMatchLength = length
        };

    // ---------- Search view rows ----------

    [Fact]
    public void WorkspaceSearchItem_SplitsExcerptAroundFirstMatch()
    {
        var item = new WorkspaceSearchItem(Result("docs/arch.md", 14, 9, 7, "The api Gateway calls", count: 2));

        Assert.Equal("The api ", item.Before);
        Assert.Equal("Gateway", item.Match);
        Assert.Equal(" calls", item.After);
        Assert.Equal("14", item.LineNumberText);
        Assert.Equal("docs/arch.md:14:9", item.Location);
        Assert.Contains("2 matches", item.AccessibleName);
    }

    [Fact]
    public void WorkspaceSearchFileItem_GroupsByFile_CountsOccurrences_AndCollapses()
    {
        var results = new[]
        {
            Result("docs/guides/arch.md", 3, 1, 3, "abc abc", count: 2),
            Result("docs/guides/arch.md", 9, 1, 3, "abc"),
            Result("README.md", 1, 1, 3, "abc")
        };

        var groups = WorkspaceSearchFileItem.Group(results);
        Assert.Equal(2, groups.Count);

        var arch = groups[0];
        Assert.Equal("arch.md", arch.Name);
        Assert.Equal("docs/guides", arch.Folder);
        Assert.Equal(3, arch.MatchCount);
        Assert.Equal("3", arch.CountText);
        Assert.Equal(2, arch.Matches.Count);
        Assert.True(arch.IsExpanded);
        Assert.Equal(WorkspaceSearchFileItem.ExpandedGlyph, arch.ChevronGlyph);
        Assert.Equal(string.Empty, groups[1].Folder);

        // Expanded: header + 2 rows + header + 1 row
        Assert.Equal(5, WorkspaceSearchFileItem.Flatten(groups).Count);

        var changed = new List<string?>();
        arch.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        arch.IsExpanded = false;
        Assert.Equal(WorkspaceSearchFileItem.CollapsedGlyph, arch.ChevronGlyph);
        Assert.Contains(nameof(WorkspaceSearchFileItem.ChevronGlyph), changed);
        Assert.Contains("collapsed", arch.AccessibleName);

        var rows = WorkspaceSearchFileItem.Flatten(groups);
        Assert.Equal(3, rows.Count);
        Assert.Same(arch, rows[0]);
        Assert.IsType<WorkspaceSearchFileItem>(rows[1]);
    }

    [Fact]
    public void WorkspaceSearchSummary_DescribesMatchesFilesAndNotes()
    {
        var results = new[] { Result("a.md", 1, 1, 1, "a") };
        var outcome = new WorkspaceSearchOutcome(results, 9, 1, 2, true) { TotalMatches = 37, TimedOutFiles = 1 };

        var text = WorkspaceSearchSummary.Describe(outcome);
        Assert.StartsWith("37 matches in 1 file", text);
        Assert.Contains("Showing first 1 matches", text);
        Assert.Contains("2 large files skipped", text);
        Assert.Contains("1 file timed out", text);

        Assert.Equal("No results", WorkspaceSearchSummary.Describe(new WorkspaceSearchOutcome(Array.Empty<WorkspaceSearchResult>(), 4, 0, 0, false)));
    }

    // ---------- Diagrams view rows ----------

    [Fact]
    public void DiagramIndexItem_ShowsBadgeTitleLocation_AndHeadingOnlyWhenDifferent()
    {
        var entry = new DiagramIndexEntry(P("docs", "arch.md"), "docs/arch.md", 14, 1, "flowchart", "Checkout flow", "Architecture");
        var item = new DiagramIndexItem(entry);

        Assert.Equal("flowchart", item.TypeBadge);
        Assert.Equal("Checkout flow", item.Title);
        Assert.Equal("docs/arch.md:14", item.Location);
        Assert.Equal("Architecture", item.HeadingDetail);
        Assert.Contains("Architecture", item.ToolTip);
        Assert.Equal("flowchart diagram, Checkout flow, docs/arch.md:14", item.AccessibleName);

        var same = new DiagramIndexItem(entry with { Heading = "Checkout flow" });
        Assert.Equal(string.Empty, same.HeadingDetail);
    }

    [Fact]
    public void DiagramTypeFilter_AllTypesFirst_ThenEachTypePresent()
    {
        var entries = new[]
        {
            new DiagramIndexEntry("a", "a.md", 1, 1, "flowchart", "A", null),
            new DiagramIndexEntry("a", "a.md", 9, 2, "flowchart", "B", null),
            new DiagramIndexEntry("b", "b.md", 3, 1, "sequence", "C", null)
        };

        var items = DiagramTypeFilterItem.Build(entries);
        Assert.Equal("All types (3)", items[0].DisplayName);
        Assert.Null(items[0].Type);
        Assert.Equal("flowchart (2)", items[1].DisplayName);
        Assert.Equal("sequence (1)", items[2].DisplayName);
        Assert.Equal(items[1].DisplayName, items[1].ToString());
    }

    [Fact]
    public void DiagramIndexSummary_CountsDiagramsAndFiles()
    {
        Assert.Equal("No diagrams found", DiagramIndexSummary.Describe(0, 0, 0));
        Assert.Equal("42 diagrams in 17 files", DiagramIndexSummary.Describe(42, 17, 42));
        Assert.Equal("1 diagram in 1 file", DiagramIndexSummary.Describe(1, 1, 1));
        Assert.StartsWith("5 of 42 diagrams", DiagramIndexSummary.Describe(42, 17, 5));
        Assert.Equal("Indexing…", DiagramIndexSummary.Indexing);
    }

    // ---------- Split Compare picker ----------

    [Fact]
    public void CompareTargetItem_DescribesTabsFilesBrowse_AndSeparator()
    {
        var id = Guid.NewGuid();
        var tab = new CompareTargetItem(new CompareTargetCandidate("arch.md", P("arch.md"), CompareTargetKind.Tab, id, P("arch.md")));
        Assert.Equal("arch.md", tab.DisplayName);
        Assert.Equal(P("arch.md"), tab.ToolTip);
        Assert.Equal(id, tab.TabId);
        Assert.Equal("Open tab arch.md", tab.AccessibleName);
        Assert.False(tab.IsSeparator);

        var file = new CompareTargetItem(new CompareTargetCandidate("ref.md", P("ref.md"), CompareTargetKind.File, null, P("ref.md")));
        Assert.Equal("Reference file ref.md", file.AccessibleName);

        var browse = new CompareTargetItem(new CompareTargetCandidate(SplitCompareController.BrowseDisplayName, string.Empty, CompareTargetKind.Browse));
        Assert.Equal("Open reference file…", browse.ToolTip);
        Assert.Equal(browse.DisplayName, browse.ToString());

        var separator = CompareTargetItem.Separator();
        Assert.True(separator.IsSeparator);
        Assert.Null(separator.TabId);
    }

    [Fact]
    public void ComparePicker_ListsOtherTabs_ThenBrowse()
    {
        var a = new TabState { FilePath = P("a.md") };
        var b = new TabState { FilePath = P("b.md") };
        var controller = new SplitCompareController();

        var items = controller.BuildTargetCandidates(new[] { a, b }, a.Id).Select(c => new CompareTargetItem(c)).ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal(b.Id, items[0].TabId);
        Assert.Equal(CompareTargetKind.Browse, items[^1].Kind);
    }

    // ---------- Theme Studio preset list ----------

    [Fact]
    public void ThemePresetItem_ShowsSwatchesDetailAndState()
    {
        var forest = ThemePresetService.BuiltIns.Single(p => p.Id == "builtin-forest-sketch");
        var item = new ThemePresetItem(forest, isActive: true, hasUnsavedChanges: true, appIsDark: false);

        Assert.Equal("Forest Sketch •", item.Name);
        Assert.Equal("Paired · Hand-drawn", item.Detail);
        Assert.Equal(5, item.SwatchHexes.Count);
        Assert.Equal(forest.Light.Primary.Hex, item.PrimaryHex);
        Assert.Equal(forest.Light.Background.Hex, item.BackgroundHex);
        Assert.All(item.SwatchHexes, hex => Assert.Matches("^#[0-9A-F]{6}$", hex));
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, item.ActiveVisibility);
        Assert.Contains("applied", item.AccessibleName);
        Assert.Contains("unsaved changes", item.AccessibleName);

        var dark = new ThemePresetItem(forest, isActive: false, appIsDark: true);
        Assert.Equal(forest.Dark.Primary.Hex, dark.PrimaryHex);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, dark.ActiveVisibility);

        var neon = ThemePresetService.BuiltIns.Single(p => p.Id == "builtin-midnight-neon");
        Assert.Equal("Dark only · Classic", ThemePresetItem.Describe(neon));
    }

    [Fact]
    public void ThemePresetGroup_BuiltInsFirst_CustomOnlyWhenPresent()
    {
        var builtIns = ThemePresetService.BuiltIns.Select(p => new ThemePresetItem(p, p.Id == ThemePresetService.DefaultPresetId)).ToList();
        var groups = ThemePresetGroup.Build(builtIns);
        Assert.Single(groups);
        Assert.Equal(ThemePresetGroup.BuiltInKey, groups[0].Key);
        Assert.Equal(ThemePresetService.BuiltIns.Count, groups[0].Count);

        var custom = new ThemePresetItem(ThemePresetService.DefaultPreset with { Id = "custom-team", Name = "Team Blue", IsBuiltIn = false }, false);
        var withCustom = ThemePresetGroup.Build(builtIns.Append(custom));
        Assert.Equal(2, withCustom.Count);
        Assert.Equal(ThemePresetGroup.CustomKey, withCustom[1].Key);
        Assert.Same(custom, withCustom[1].Single());
    }

    // ---------- Converters ----------

    [Fact]
    public void HexToBrushConverter_IsOneWayValueConverter_OverThemeColorParsing()
    {
        Assert.Contains(typeof(Microsoft.UI.Xaml.Data.IValueConverter), typeof(HexToBrushConverter).GetInterfaces());

        // The brush itself needs WinRT; the parse it relies on is pure
        Assert.True(ThemeColor.TryParse("#1F6FEB", out var color));
        Assert.Equal((byte)0x1F, color.R);
        Assert.True(ThemeColor.TryParse("#abc", out var shortHex));
        Assert.Equal("#AABBCC", shortHex.Hex);
        Assert.False(ThemeColor.TryParse("not-a-colour", out _));
        Assert.False(ThemeColor.TryParse(null, out _));
    }

    [Fact]
    public void WorkspaceSearchTemplateSelector_PicksFileOrMatchTemplate()
    {
        Assert.True(typeof(Microsoft.UI.Xaml.Controls.DataTemplateSelector).IsAssignableFrom(typeof(WorkspaceSearchTemplateSelector)));
        Assert.NotNull(typeof(WorkspaceSearchTemplateSelector).GetProperty(nameof(WorkspaceSearchTemplateSelector.FileTemplate)));
        Assert.NotNull(typeof(WorkspaceSearchTemplateSelector).GetProperty(nameof(WorkspaceSearchTemplateSelector.MatchTemplate)));
        Assert.True(typeof(INotifyPropertyChanged).IsAssignableFrom(typeof(WorkspaceSearchFileItem)));
    }
}
