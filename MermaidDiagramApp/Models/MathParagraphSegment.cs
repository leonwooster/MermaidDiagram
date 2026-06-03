namespace MermaidDiagramApp.Models;

/// <summary>
/// Represents a segment in a paragraph that mixes text and inline math.
/// </summary>
public abstract record MathParagraphSegment;

/// <summary>
/// A plain text segment within a math-aware paragraph.
/// </summary>
public sealed record TextMathSegment(string Text) : MathParagraphSegment;

/// <summary>
/// An inline math segment containing OMML XML to be inserted as an OfficeMath element.
/// When OmmlXml is null, the LatexFallback should be emitted as italic text.
/// </summary>
public sealed record InlineMathSegment(string? OmmlXml, string LatexFallback) : MathParagraphSegment;
