using System.Collections.Generic;

namespace MermaidDiagramApp.Services.Math;

/// <summary>
/// Identifies whether a <see cref="MathExpression"/> is rendered inline with
/// surrounding text or as a standalone, centered block.
/// </summary>
public enum MathKind
{
    /// <summary>
    /// Inline math, delimited by <c>$...$</c> or <c>\(...\)</c>, rendered on the
    /// same baseline as the surrounding text.
    /// </summary>
    Inline,

    /// <summary>
    /// Block (display) math, delimited by <c>$$...$$</c> or <c>\[...\]</c>,
    /// rendered as a standalone, horizontally centered block.
    /// </summary>
    Block
}

/// <summary>
/// Describes a single LaTeX math expression detected within Markdown source.
/// </summary>
/// <param name="Kind">Whether the expression is inline or a standalone block.</param>
/// <param name="Latex">The inner LaTeX notation with the delimiters stripped.</param>
/// <param name="Start">The index into the source string of the opening delimiter.</param>
/// <param name="Length">The total length of the expression including its delimiters.</param>
public sealed record MathExpression(
    MathKind Kind,
    string Latex,
    int Start,
    int Length);
