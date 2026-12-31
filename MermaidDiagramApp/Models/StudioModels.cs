using System;
using System.Collections.Generic;

namespace MermaidDiagramApp.Models
{
    /// <summary>The modern Mermaid diagram kinds offered by the Modern Diagram Studio.</summary>
    public enum StudioDiagramKind
    {
        Architecture,
        Kanban,
        Packet,
        Block,
        Sankey,
        Timeline
    }

    /// <summary>A ready-to-use diagram of the Studio template catalog. <paramref name="Code"/> uses LF line endings.</summary>
    public sealed record StudioTemplate(
        string Id,
        StudioDiagramKind Kind,
        string Title,
        string Description,
        IReadOnlyList<string> Keywords,
        string Code);

    /// <summary>Groups of the Studio "Icons &amp; Badges" catalog.</summary>
    public enum StudioIconCategory
    {
        ArchitectureIcons,
        EdgeDirections,
        KanbanBadges,
        BlockShapes,
        PacketPresets,
        SankeyRows,
        TimelineParts
    }

    /// <summary>
    /// One entry of the Studio icon and badge catalog. <paramref name="Glyph"/> is a Segoe Fluent
    /// Icons code point or short text; <paramref name="Snippet"/> is the Mermaid text inserted on click.
    /// </summary>
    public sealed record StudioIcon(
        string Id,
        StudioIconCategory Category,
        string Label,
        string Glyph,
        string Snippet,
        IReadOnlyList<StudioDiagramKind> Kinds);

    /// <summary>The editor generated for a snippet parameter.</summary>
    public enum StudioParameterKind
    {
        Text,
        Identifier,
        Choice,
        Integer,
        Number,
        Icon
    }

    /// <summary>One input of a Snippet Builder snippet.</summary>
    public sealed record StudioSnippetParameter(
        string Name,
        string Label,
        StudioParameterKind Kind,
        string? Default,
        IReadOnlyList<string>? Choices = null,
        bool Required = true,
        int MaxLength = 200,
        int? Min = null,
        int? Max = null);

    /// <summary>A Snippet Builder snippet: a form whose values build one or more diagram body lines.</summary>
    public sealed record StudioSnippetDefinition(
        string Id,
        StudioDiagramKind Kind,
        string Title,
        string Description,
        IReadOnlyList<StudioSnippetParameter> Parameters);

    /// <summary>
    /// Result of <c>ModernDiagramStudioService.BuildSnippet</c>. On failure <paramref name="Code"/> is
    /// empty, <paramref name="Error"/> is the message and <paramref name="Field"/> names the parameter in error.
    /// </summary>
    public sealed record StudioSnippetResult(bool Success, string Code, string? Error, string? Field);
}
