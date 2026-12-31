using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// One row of the sidebar Diagrams view (<see cref="MermaidDiagramIndexService"/>): a neutral
/// type badge, the diagram title and its <c>relative/path.md:line</c> location.
/// </summary>
public sealed class DiagramIndexItem
{
    public DiagramIndexItem(DiagramIndexEntry entry)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
    }

    public DiagramIndexEntry Entry { get; }

    /// <summary>Lower-case diagram type ("flowchart", "sequence", …).</summary>
    public string TypeBadge => Entry.Type;

    public string Title => Entry.Title;

    /// <summary>"docs/arch.md:14".</summary>
    public string Location => Entry.Location;

    /// <summary>The nearest heading when it differs from the title (shown in the tooltip), else empty.</summary>
    public string HeadingDetail =>
        !string.IsNullOrWhiteSpace(Entry.Heading) && !string.Equals(Entry.Heading, Entry.Title, StringComparison.Ordinal)
            ? Entry.Heading!
            : string.Empty;

    public string ToolTip => string.IsNullOrEmpty(HeadingDetail)
        ? $"{Title}\n{Entry.FullPath}:{Entry.Line}"
        : $"{Title}\n{HeadingDetail}\n{Entry.FullPath}:{Entry.Line}";

    public string AccessibleName => $"{Entry.Type} diagram, {Title}, {Location}";
}

/// <summary>An entry of the Diagrams view type filter: "All types (42)" or "flowchart (12)".</summary>
public sealed class DiagramTypeFilterItem
{
    public DiagramTypeFilterItem(string? type, int count)
    {
        Type = type;
        Count = count;
    }

    /// <summary>The diagram type, or null for "All types".</summary>
    public string? Type { get; }

    public int Count { get; }

    public string DisplayName => Type == null
        ? string.Create(CultureInfo.InvariantCulture, $"All types ({Count})")
        : string.Create(CultureInfo.InvariantCulture, $"{Type} ({Count})");

    public override string ToString() => DisplayName;

    /// <summary>"All types (N)" followed by one entry per type present, most frequent first.</summary>
    public static IReadOnlyList<DiagramTypeFilterItem> Build(IReadOnlyList<DiagramIndexEntry> entries)
    {
        var list = new List<DiagramTypeFilterItem> { new(null, entries?.Count ?? 0) };
        if (entries == null) return list;
        list.AddRange(MermaidDiagramIndexService.CountByType(entries).Select(c => new DiagramTypeFilterItem(c.Type, c.Count)));
        return list;
    }
}

/// <summary>Status text of the Diagrams view.</summary>
public static class DiagramIndexSummary
{
    public const string Indexing = "Indexing…";
    public const string NoDiagrams = "No diagrams found";

    public static string Describe(int diagramCount, int fileCount, int shownCount)
    {
        if (diagramCount == 0) return NoDiagrams;
        var text = string.Create(CultureInfo.InvariantCulture,
            $"{diagramCount} {(diagramCount == 1 ? "diagram" : "diagrams")} in {fileCount} {(fileCount == 1 ? "file" : "files")}");
        return shownCount < diagramCount
            ? string.Create(CultureInfo.InvariantCulture, $"{shownCount} of {text}")
            : text;
    }
}
