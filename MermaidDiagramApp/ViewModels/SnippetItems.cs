using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>One row of the Insert Mermaid Template / Snippet (Ctrl+K) list.</summary>
public sealed class SnippetListItem
{
    public SnippetListItem(MermaidSnippet snippet)
    {
        Snippet = snippet ?? throw new ArgumentNullException(nameof(snippet));
    }

    public MermaidSnippet Snippet { get; }

    public string Title => Snippet.Title;

    public string Category => Snippet.Category;

    public string Description => string.IsNullOrWhiteSpace(Snippet.Description) ? FirstLine(Snippet.Content) : Snippet.Description;

    /// <summary>"Built-in" or "Custom".</summary>
    public string KindText => Snippet.IsBuiltIn ? "Built-in" : "Custom";

    public bool IsCustom => !Snippet.IsBuiltIn;

    public Visibility CustomVisibility => IsCustom ? Visibility.Visible : Visibility.Collapsed;

    public Visibility BuiltInVisibility => IsCustom ? Visibility.Collapsed : Visibility.Visible;

    public string AccessibleName => $"{Title}, {Category}, {KindText}";

    private static string FirstLine(string content) =>
        (content ?? string.Empty).Replace("\r\n", "\n").Split('\n').FirstOrDefault(line => line.Trim().Length > 0)?.Trim() ?? string.Empty;
}

/// <summary>Pure helpers behind the snippet picker's category filter.</summary>
public static class SnippetPickerLogic
{
    public const string AllCategories = "All";

    /// <summary>"All" followed by the distinct categories in library order (built-ins first).</summary>
    public static IReadOnlyList<string> GetCategories(IEnumerable<MermaidSnippet> snippets)
    {
        var categories = new List<string> { AllCategories };
        foreach (var category in (snippets ?? Enumerable.Empty<MermaidSnippet>()).Select(s => s.Category))
        {
            if (!string.IsNullOrWhiteSpace(category)
                && !categories.Contains(category, StringComparer.OrdinalIgnoreCase))
            {
                categories.Add(category);
            }
        }
        return categories;
    }

    /// <summary>Keeps snippets of <paramref name="category"/> (everything for null / "All").</summary>
    public static IReadOnlyList<MermaidSnippet> FilterByCategory(IEnumerable<MermaidSnippet> snippets, string? category)
    {
        var all = (snippets ?? Enumerable.Empty<MermaidSnippet>()).ToList();
        if (string.IsNullOrWhiteSpace(category) || string.Equals(category, AllCategories, StringComparison.OrdinalIgnoreCase))
        {
            return all;
        }
        return all.Where(s => string.Equals(s.Category, category, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>A default title from the diagram keyword ("My flowchart", …); "My snippet" otherwise.</summary>
    public static string SuggestTitle(string? content)
    {
        var keyword = (content ?? string.Empty).Replace("\r\n", "\n").Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0 && !line.StartsWith("%%", StringComparison.Ordinal) && line != "---")
            ?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;

        return keyword.ToLowerInvariant() switch
        {
            "graph" or "flowchart" => "My flowchart",
            "sequencediagram" => "My sequence diagram",
            "classdiagram" => "My class diagram",
            "statediagram" or "statediagram-v2" => "My state diagram",
            "erdiagram" => "My ER diagram",
            "gantt" => "My Gantt chart",
            "pie" => "My pie chart",
            "gitgraph" => "My git graph",
            "mindmap" => "My mind map",
            "journey" => "My user journey",
            "timeline" => "My timeline",
            _ => "My snippet"
        };
    }
}
