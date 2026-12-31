using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// A Modern Diagram Studio template row (v1.7): plain, pre-formatted properties only, so the
/// DataTemplate in MainWindow.xaml binds plain paths (no converters, CS1503).
/// </summary>
public sealed class StudioTemplateItem
{
    public StudioTemplateItem(StudioTemplate template)
    {
        Template = template ?? throw new ArgumentNullException(nameof(template));
    }

    public StudioTemplate Template { get; }

    public string Id => Template.Id;

    public StudioDiagramKind Kind => Template.Kind;

    public string Title => Template.Title;

    /// <summary>"Architecture · architecture-beta".</summary>
    public string KindLabel => $"{V170Display.StudioKindLabel(Template.Kind)} · {ModernDiagramStudioService.GetHeaderKeyword(Template.Kind)}";

    public string Description => Template.Description;

    public string Code => Template.Code;

    public string AccessibleName => $"{Title}, {V170Display.StudioKindLabel(Template.Kind)} template. {Description}";
}

/// <summary>A tile of the Icons &amp; Badges grid: a glyph (Segoe Fluent code point or text), a label and the snippet it inserts.</summary>
public sealed class StudioIconItem
{
    public StudioIconItem(StudioIcon icon)
    {
        Icon = icon ?? throw new ArgumentNullException(nameof(icon));
    }

    public StudioIcon Icon { get; }

    public string Id => Icon.Id;

    public string Glyph => Icon.Glyph;

    public string Label => Icon.Label;

    public string Snippet => Icon.Snippet;

    /// <summary>The snippet's first line (tooltips and the secondary text of the tile).</summary>
    public string SnippetPreview
    {
        get
        {
            var text = Icon.Snippet ?? string.Empty;
            var newline = text.IndexOf('\n');
            return newline >= 0 ? text.Substring(0, newline).TrimEnd('\r') + " …" : text;
        }
    }

    public string CategoryLabel => StudioDisplay.IconCategoryLabel(Icon.Category);

    public string AccessibleName => $"{Label}: inserts {SnippetPreview}";
}

/// <summary>A Snippet Builder entry: one parameterised snippet of a diagram kind.</summary>
public sealed class StudioSnippetItem
{
    public StudioSnippetItem(StudioSnippetDefinition definition)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
    }

    public StudioSnippetDefinition Definition { get; }

    public string Id => Definition.Id;

    public StudioDiagramKind Kind => Definition.Kind;

    public string Title => Definition.Title;

    public string KindLabel => V170Display.StudioKindLabel(Definition.Kind);

    public string Description => Definition.Description;

    /// <summary>"3 fields".</summary>
    public string FieldCountText => Definition.Parameters.Count == 1
        ? "1 field"
        : Definition.Parameters.Count.ToString(CultureInfo.InvariantCulture) + " fields";

    public string AccessibleName => $"{Title}, {KindLabel} snippet. {Description}";
}

/// <summary>A category pill of the Studio (All or one diagram kind).</summary>
public sealed class StudioCategoryItem
{
    public StudioCategoryItem(StudioDiagramKind? kind)
    {
        Kind = kind;
    }

    /// <summary>Null means All.</summary>
    public StudioDiagramKind? Kind { get; }

    public string Label => Kind is { } kind ? V170Display.StudioKindLabel(kind) : "All";

    public string AccessibleName => Kind is { } kind ? $"{V170Display.StudioKindLabel(kind)} diagrams" : "All diagram kinds";

    /// <summary>All, then every Studio kind in catalog order.</summary>
    public static IReadOnlyList<StudioCategoryItem> CreateAll() =>
        new[] { new StudioCategoryItem(null) }
            .Concat(ModernDiagramStudioService.Kinds.Select(k => new StudioCategoryItem(k)))
            .ToArray();
}

/// <summary>Pure display helpers for the Studio dialog (insert-mode text, category labels).</summary>
public static class StudioDisplay
{
    public const string IconPackNote = "Architecture diagrams use Mermaid's 5 built-in icons. Icon packs (logos:…) aren't bundled.";

    public static string IconCategoryLabel(StudioIconCategory category) => category switch
    {
        StudioIconCategory.ArchitectureIcons => "Architecture icons",
        StudioIconCategory.EdgeDirections => "Edge directions",
        StudioIconCategory.KanbanBadges => "Kanban badges",
        StudioIconCategory.BlockShapes => "Block shapes",
        StudioIconCategory.PacketPresets => "Packet presets",
        StudioIconCategory.SankeyRows => "Sankey rows",
        StudioIconCategory.TimelineParts => "Timeline parts",
        _ => category.ToString()
    };

    /// <summary>
    /// The sentence under the Studio that says what Insert into Editor will do: the planner's own
    /// description ("Inserts at line 42 inside a new ```mermaid fence", "Inserts into the kanban
    /// diagram at line 18"), its refusal, or, for a snippet that needs another diagram kind
    /// (<paramref name="insertedAsNewDiagram"/>), "This snippet needs a packet diagram; it will be
    /// inserted as a new diagram".
    /// </summary>
    public static string DescribeInsert(MermaidInsertionPlan? plan, StudioDiagramKind? snippetKind = null, bool insertedAsNewDiagram = false)
    {
        if (plan == null) return "Open a document to insert into the editor";
        if (!plan.Success)
        {
            var error = string.IsNullOrWhiteSpace(plan.Error) ? plan.Description : plan.Error;
            return string.IsNullOrWhiteSpace(error) ? "This can't be inserted here" : error;
        }

        if (insertedAsNewDiagram && snippetKind is { } kind)
        {
            var name = V170Display.StudioKindLabel(kind).ToLowerInvariant();
            return $"This snippet needs {Article(name)} {name} diagram; it will be inserted as a new diagram";
        }

        if (!string.IsNullOrWhiteSpace(plan.Description)) return plan.Description;
        var line = System.Math.Max(1, plan.Edit?.StartLine ?? plan.CaretLineAfter).ToString(CultureInfo.InvariantCulture);
        return $"Inserts at line {line}";
    }

    private static string Article(string word) =>
        word.Length > 0 && "aeiou".IndexOf(char.ToLowerInvariant(word[0])) >= 0 ? "an" : "a";
}
