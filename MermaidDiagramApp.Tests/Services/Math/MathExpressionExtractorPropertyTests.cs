using Xunit;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services.Math;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Tests.Services.Math;

/// <summary>
/// Property-based tests for <see cref="MathExpressionExtractor"/>.
///
/// These cover the five universal correctness properties defined in the
/// latex-math-rendering design document (Correctness Properties section).
/// Inputs are constructed inside each test from FsCheck-generated primitives so
/// that the math/code/escape context of every dollar sign is known, which keeps
/// the properties meaningful while avoiding ambiguous nested delimiters.
/// </summary>
public class MathExpressionExtractorPropertyTests
{
    private readonly MathExpressionExtractor _extractor = new();

    /// <summary>
    /// Feature: latex-math-rendering, Property 1: Code-fenced and escaped dollars are never math
    ///
    /// For any markdown, every '$' that appears inside a fenced code block, inside an
    /// inline code span, or immediately preceded by a backslash ('\$') must never be part
    /// of an emitted MathExpression span.
    /// Validates: Requirements 3.1, 3.2
    /// </summary>
    [Property(MaxTest = 100)]
    public void CodeFencedAndEscapedDollarsAreNeverMath(string? rawBody, string? rawSurrounding)
    {
        // Arrange: build a "would-be" inline expression, then place it only inside
        // protected contexts (escaped, inline code span, fenced code block).
        var body = SanitizeNoSpecials(rawBody);
        var surrounding = SanitizeNoSpecials(rawSurrounding);

        var inner = "$" + body + "$";              // would be inline math if unprotected
        var escaped = inner.Replace("$", "\\$");    // escaped dollars -> literal (Req 3.2)
        var codeSpan = "`" + inner + "`";            // inline code span -> literal (Req 3.1)
        var fenced = "```\n" + inner + "\n```\n";    // fenced code block -> literal (Req 3.1)

        // Each protected form sits on its own line so the fence opener is at a line start.
        var combined = surrounding + "\n" + escaped + "\n" + codeSpan + "\n" + fenced;

        // Act
        var expressions = _extractor.Extract(combined);

        // Assert: no '$' anywhere in the input is covered by any emitted expression span.
        for (int k = 0; k < combined.Length; k++)
        {
            if (combined[k] != '$')
            {
                continue;
            }

            foreach (var e in expressions)
            {
                bool covered = k >= e.Start && k < e.Start + e.Length;
                Assert.False(
                    covered,
                    $"Dollar at index {k} was covered by expression (Kind={e.Kind}, Start={e.Start}, Length={e.Length}) in input: {combined}");
            }
        }
    }

    /// <summary>
    /// Feature: latex-math-rendering, Property 2: Delimiter classification is correct
    ///
    /// '$$...$$' and '\[...\]' classify as Block; '$...$' and '\(...\)' classify as Inline.
    /// Validates: Requirements 1.1, 1.2, 2.1, 2.2, 3.4
    /// </summary>
    [Property(MaxTest = 100)]
    public void DelimiterClassificationIsCorrect(string? rawBody, int selector)
    {
        // Arrange: a simple letters-only body avoids stray delimiters and satisfies the
        // dollar open/close boundary rules (no leading/trailing whitespace, no digits).
        var body = SanitizeToLetters(rawBody);

        int pick = ((selector % 4) + 4) % 4;
        string input;
        MathKind expectedKind;
        switch (pick)
        {
            case 0:
                input = "$$" + body + "$$";
                expectedKind = MathKind.Block;
                break;
            case 1:
                input = "\\[" + body + "\\]";
                expectedKind = MathKind.Block;
                break;
            case 2:
                input = "$" + body + "$";
                expectedKind = MathKind.Inline;
                break;
            default:
                input = "\\(" + body + "\\)";
                expectedKind = MathKind.Inline;
                break;
        }

        // Act
        var expressions = _extractor.Extract(input);

        // Assert: exactly one expression, classified by its delimiter, with the inner LaTeX preserved.
        Assert.Single(expressions);
        Assert.Equal(expectedKind, expressions[0].Kind);
        Assert.Equal(body, expressions[0].Latex);
    }

    /// <summary>
    /// Feature: latex-math-rendering, Property 3: Extraction preserves non-math text
    ///
    /// Using each MathExpression's Start/Length, the delimited spans plus the gaps between
    /// them reconstruct the original input exactly (no characters lost or duplicated).
    /// Validates: Requirements 1.4, 4.2
    /// </summary>
    [Property(MaxTest = 100)]
    public void ExtractionPreservesNonMathText(string? a, string? b)
    {
        // Arbitrary string (may or may not contain delimiters).
        AssertRoundTrips(a ?? string.Empty);

        // String with embedded, known expressions interleaved with arbitrary text.
        var embedded = (a ?? string.Empty) + "$x$" + (b ?? string.Empty) + "$$E=mc^2$$" + "\\(z\\)";
        AssertRoundTrips(embedded);
    }

    /// <summary>
    /// Feature: latex-math-rendering, Property 4: Unmatched opening delimiter is not an expression
    ///
    /// An opening delimiter with no valid closer yields no expression (remains literal text).
    /// Validates: Requirements 3.3
    /// </summary>
    [Property(MaxTest = 100)]
    public void UnmatchedOpeningDelimiterIsNotAnExpression(string? rawBody, int selector)
    {
        // Letters-only body guarantees there is no '$', '\', ')' or ']' to ever close the opener.
        var body = SanitizeToLetters(rawBody);

        int pick = ((selector % 4) + 4) % 4;
        string input = pick switch
        {
            0 => "$$" + body,   // unmatched block-dollar opener
            1 => "\\[" + body,  // unmatched \[ opener
            2 => "$" + body,    // unmatched inline-dollar opener
            _ => "\\(" + body,  // unmatched \( opener
        };

        // Act
        var expressions = _extractor.Extract(input);

        // Assert: an opener with no closer is literal text, not an expression.
        Assert.Empty(expressions);
    }

    /// <summary>
    /// Feature: latex-math-rendering, Property 5: Delimiter-free input yields no expressions
    ///
    /// Input containing none of the four delimiter pairs returns an empty list.
    /// Validates: Requirements 9.1
    /// </summary>
    [Property(MaxTest = 100)]
    public void DelimiterFreeInputYieldsNoExpressions(string? raw)
    {
        // Removing every '$' and '\' makes all four delimiter pairs impossible:
        // '$...$' and '$$...$$' require '$'; '\(...\)' and '\[...\]' require '\'.
        var cleaned = new string((raw ?? string.Empty).Where(c => c != '$' && c != '\\').ToArray());

        // Act
        var expressions = _extractor.Extract(cleaned);

        // Assert
        Assert.Empty(expressions);
    }

    /// <summary>
    /// Reconstructs <paramref name="input"/> from the extractor's reported spans and the
    /// gaps between them, asserting the result equals the original input exactly.
    /// </summary>
    private void AssertRoundTrips(string input)
    {
        var expressions = _extractor.Extract(input);

        var sb = new StringBuilder();
        int pos = 0;
        foreach (var e in expressions)
        {
            Assert.True(
                e.Start >= pos,
                $"Expressions must be in ascending, non-overlapping source order (Start={e.Start}, pos={pos}).");
            Assert.True(
                e.Start + e.Length <= input.Length,
                $"Expression span must stay within bounds (Start={e.Start}, Length={e.Length}, InputLength={input.Length}).");

            sb.Append(input, pos, e.Start - pos);          // gap before the expression
            sb.Append(input, e.Start, e.Length);            // the delimited span itself
            pos = e.Start + e.Length;
        }

        sb.Append(input, pos, input.Length - pos);          // trailing gap

        Assert.Equal(input, sb.ToString());
    }

    /// <summary>Keeps only ASCII letters; falls back to "x" when nothing remains.</summary>
    private static string SanitizeToLetters(string? s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return "x";
        }

        var chars = s.Where(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')).ToArray();
        return chars.Length == 0 ? "x" : new string(chars);
    }

    /// <summary>
    /// Keeps only letters, digits, and spaces so the only special characters in a
    /// constructed input are the ones the test inserts deliberately. Falls back to "x".
    /// </summary>
    private static string SanitizeNoSpecials(string? s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return "x";
        }

        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (char.IsLetterOrDigit(c) || c == ' ')
            {
                sb.Append(c);
            }
        }

        return sb.Length == 0 ? "x" : sb.ToString();
    }
}
