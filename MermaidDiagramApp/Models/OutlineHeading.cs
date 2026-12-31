namespace MermaidDiagramApp.Models;

/// <summary>
/// A Markdown ATX heading shown in the outline sidebar.
/// </summary>
/// <param name="Level">Heading level, 1 (<c>#</c>) through 6 (<c>######</c>).</param>
/// <param name="Title">Heading text with the closing <c>#</c> sequence and inline Markdown removed.</param>
/// <param name="LineNumber">1-based source line of the heading.</param>
/// <param name="Slug">GitHub-style anchor slug, unique within the document (<c>-1</c>, <c>-2</c> suffixes).</param>
public sealed record OutlineHeading(int Level, string Title, int LineNumber, string Slug);
