namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// Represents a single ordered piece of content within a mixed text-and-image paragraph.
/// Used to embed inline math images interleaved with text when generating Word documents.
/// </summary>
public abstract record ParagraphSegment;

/// <summary>
/// A run of literal text within a paragraph.
/// </summary>
/// <param name="Text">The text content to render.</param>
public sealed record TextSegment(string Text) : ParagraphSegment;

/// <summary>
/// An inline image (e.g., a rendered math expression) embedded within a paragraph.
/// </summary>
/// <param name="ImagePath">The path to the image file to embed inline.</param>
public sealed record InlineImageSegment(string ImagePath) : ParagraphSegment;
