using System.Text;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Starter content for a child diagram created by "Create &amp; Link Sub-Diagram": front matter
/// <c>title:</c>, a <c>%% @parent href "Parent title"</c> pointer (used by "Up" when the child is
/// opened outside a trail, see <see cref="SubDiagramNavigationService.ParseParentPointer"/>) and a
/// small valid diagram. Line endings are <c>\n</c>; the text ends with a newline.
/// </summary>
internal static class SubDiagramTemplates
{
    /// <summary>The child file text for <paramref name="template"/>.</summary>
    public static string Build(SubDiagramTemplate template, string? title, string? parentHref, string? parentTitle)
    {
        var name = SingleLine(title);
        if (name.Length == 0) name = SubDiagramNavigationService.UntitledDiagram;

        var builder = new StringBuilder();
        builder.Append("---\n");
        builder.Append("title: ").Append(YamlScalar(name)).Append('\n');
        builder.Append("---\n");

        var href = SingleLine(parentHref).Replace("\"", "%22");
        if (href.Length > 0 && !href.Contains(' '))
        {
            builder.Append("%% @parent ").Append(href);
            var parent = SingleLine(parentTitle).Replace('"', '\'');
            if (parent.Length > 0) builder.Append(" \"").Append(parent).Append('"');
            builder.Append('\n');
        }

        switch (template)
        {
            case SubDiagramTemplate.Sequence:
                builder.Append("sequenceDiagram\n");
                builder.Append("  participant C as Client\n");
                builder.Append("  participant S as ").Append(PlainText(name, "Service")).Append('\n');
                builder.Append("  C->>S: Request\n");
                builder.Append("  S-->>C: Response\n");
                break;

            case SubDiagramTemplate.Architecture:
                builder.Append("architecture-beta\n");
                builder.Append("  group main(cloud)[").Append(PlainText(name, "System")).Append("]\n");
                builder.Append("  service api(server)[API] in main\n");
                builder.Append("  service db(database)[Database] in main\n");
                builder.Append("  api:R --> L:db\n");
                break;

            case SubDiagramTemplate.Blank:
                builder.Append("flowchart TB\n");
                break;

            default:
                builder.Append("flowchart TB\n");
                builder.Append("  start").Append(MermaidSourceEditService.EscapeLabel(name, "([", "])")).Append(" --> step1[First step]\n");
                break;
        }
        return builder.ToString();
    }

    /// <summary>Control characters and line breaks → spaces, trimmed.</summary>
    private static string SingleLine(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var builder = new StringBuilder(value.Length);
        foreach (var c in value) builder.Append(char.IsControl(c) ? ' ' : c);
        return builder.ToString().Trim();
    }

    /// <summary>Text safe in sequence aliases and architecture labels (no brackets, quotes, <c>;</c>, <c>#</c>, <c>:</c> or <c>%</c>).</summary>
    private static string PlainText(string value, string fallback)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            builder.Append(c is '[' or ']' or '(' or ')' or '{' or '}' or '"' or ';' or '#' or ':' or '%' or '<' or '>' or '`' ? ' ' : c);
        }
        var text = System.Text.RegularExpressions.Regex.Replace(builder.ToString(), @"\s{2,}", " ").Trim();
        return text.Length == 0 ? fallback : text;
    }

    /// <summary>A YAML scalar: plain when safe, otherwise double-quoted with <c>\</c> and <c>"</c> escaped.</summary>
    internal static string YamlScalar(string value)
    {
        var needsQuotes = value.Length == 0
            || value.IndexOfAny(new[] { ':', '#', '{', '}', '[', ']', ',', '&', '*', '!', '|', '>', '\'', '"', '%', '@', '`' }) >= 0
            || value[0] is '-' or '?' or ' '
            || value[^1] == ' ';
        if (!needsQuotes) return value;
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
