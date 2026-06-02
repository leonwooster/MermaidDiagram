using System.Collections.Generic;

namespace MermaidDiagramApp.Services.Math;

/// <summary>
/// Pure (WebView-free) scanner that detects LaTeX math expressions in raw
/// Markdown source.
/// </summary>
/// <remarks>
/// <para>
/// The scanner recognizes four delimiter pairs and classifies each match:
/// <list type="bullet">
///   <item><description><c>$$...$$</c> and <c>\[...\]</c> produce <see cref="MathKind.Block"/>.</description></item>
///   <item><description><c>$...$</c> and <c>\(...\)</c> produce <see cref="MathKind.Inline"/>.</description></item>
/// </list>
/// </para>
/// <para>
/// Dollar signs that appear inside fenced code blocks (<c>```</c>), inside
/// inline code spans (<c>`...`</c>), or escaped as <c>\$</c> are treated as
/// literal text and never as delimiters. An opening delimiter with no valid
/// closing delimiter is left as literal text and never emitted as an
/// expression. The reported <see cref="MathExpression.Start"/> and
/// <see cref="MathExpression.Length"/> always cover the full delimited span
/// (including the delimiters), while <see cref="MathExpression.Latex"/> holds
/// only the inner notation.
/// </para>
/// <para>
/// The scanner is order-sensitive: the longer <c>$$</c> delimiter is tested
/// before the single <c>$</c>, and code spans/fences are skipped before any
/// enclosed dollar is considered.
/// </para>
/// </remarks>
public sealed class MathExpressionExtractor : IMathExpressionExtractor
{
    /// <inheritdoc />
    public IReadOnlyList<MathExpression> Extract(string markdown)
    {
        var results = new List<MathExpression>();
        if (string.IsNullOrEmpty(markdown))
        {
            return results;
        }

        string s = markdown;
        int n = s.Length;
        int i = 0;

        while (i < n)
        {
            // Fenced code blocks are only recognized at the start of a line.
            if (IsAtLineStart(s, i))
            {
                int fenceEnd = SkipFencedBlock(s, i);
                if (fenceEnd > i)
                {
                    i = fenceEnd;
                    continue;
                }
            }

            char c = s[i];

            // Inline code spans: dollars within are literal.
            if (c == '`')
            {
                i = SkipInlineCode(s, i);
                continue;
            }

            // Backslash: escaped dollar, or the opener of \( and \[.
            if (c == '\\')
            {
                if (i + 1 >= n)
                {
                    i++;
                    continue;
                }

                char next = s[i + 1];
                if (next == '$')
                {
                    // Escaped dollar -> literal, never a delimiter.
                    i += 2;
                    continue;
                }

                if (next == '(')
                {
                    int closer = FindBackslashCloser(s, i + 2, ')');
                    if (closer >= 0)
                    {
                        AddExpression(results, MathKind.Inline, s, i, latexStart: i + 2, latexEnd: closer, fullEnd: closer + 2);
                        i = closer + 2;
                        continue;
                    }

                    // Unmatched \( opener -> literal.
                    i += 2;
                    continue;
                }

                if (next == '[')
                {
                    int closer = FindBackslashCloser(s, i + 2, ']');
                    if (closer >= 0)
                    {
                        AddExpression(results, MathKind.Block, s, i, latexStart: i + 2, latexEnd: closer, fullEnd: closer + 2);
                        i = closer + 2;
                        continue;
                    }

                    // Unmatched \[ opener -> literal.
                    i += 2;
                    continue;
                }

                // Any other escape (e.g. \\, \`) skips both characters.
                i += 2;
                continue;
            }

            // Dollar delimiters: test the longer $$ before the single $.
            if (c == '$')
            {
                if (i + 1 < n && s[i + 1] == '$')
                {
                    int closer = FindBlockDollarCloser(s, i + 2);
                    if (closer >= 0)
                    {
                        AddExpression(results, MathKind.Block, s, i, latexStart: i + 2, latexEnd: closer, fullEnd: closer + 2);
                        i = closer + 2;
                        continue;
                    }

                    // Unmatched $$ opener -> literal.
                    i += 2;
                    continue;
                }

                if (CanOpenDollar(s, i))
                {
                    int closer = FindInlineDollarCloser(s, i + 1);
                    if (closer >= 0)
                    {
                        AddExpression(results, MathKind.Inline, s, i, latexStart: i + 1, latexEnd: closer, fullEnd: closer + 1);
                        i = closer + 1;
                        continue;
                    }
                }

                // Lone / currency / unmatched dollar -> literal.
                i++;
                continue;
            }

            i++;
        }

        return results;
    }

    private static void AddExpression(
        List<MathExpression> results,
        MathKind kind,
        string s,
        int start,
        int latexStart,
        int latexEnd,
        int fullEnd)
    {
        string latex = s.Substring(latexStart, latexEnd - latexStart);
        results.Add(new MathExpression(kind, latex, start, fullEnd - start));
    }

    private static bool IsAtLineStart(string s, int i) => i == 0 || s[i - 1] == '\n';

    /// <summary>
    /// If the line beginning at <paramref name="lineStart"/> opens a fenced code
    /// block, returns the index just past the closing fence line (or the end of
    /// the string when the fence is never closed). Returns <c>-1</c> when the
    /// line is not a fence opener.
    /// </summary>
    private static int SkipFencedBlock(string s, int lineStart)
    {
        int n = s.Length;
        int p = lineStart;

        // Up to three leading spaces are permitted before a fence.
        int spaces = 0;
        while (p < n && s[p] == ' ' && spaces < 4)
        {
            p++;
            spaces++;
        }

        if (spaces >= 4 || p >= n || s[p] != '`')
        {
            return -1;
        }

        int runLen = 0;
        while (p < n && s[p] == '`')
        {
            p++;
            runLen++;
        }

        if (runLen < 3)
        {
            return -1;
        }

        // A backtick fence's info string may not contain a backtick; otherwise
        // this is an inline code span, not a fence.
        int infoEnd = IndexOfNewline(s, p);
        for (int k = p; k < infoEnd; k++)
        {
            if (s[k] == '`')
            {
                return -1;
            }
        }

        // Scan subsequent lines for a closing fence of at least runLen backticks.
        int q = infoEnd < n ? infoEnd + 1 : n;
        while (q < n)
        {
            int r = q;
            int sp = 0;
            while (r < n && s[r] == ' ' && sp < 4)
            {
                r++;
                sp++;
            }

            if (sp < 4 && r < n && s[r] == '`')
            {
                int closeLen = 0;
                while (r < n && s[r] == '`')
                {
                    r++;
                    closeLen++;
                }

                if (closeLen >= runLen)
                {
                    int rest = r;
                    while (rest < n && s[rest] != '\n' && IsWhitespace(s[rest]))
                    {
                        rest++;
                    }

                    if (rest >= n || s[rest] == '\n')
                    {
                        int closeLineEnd = IndexOfNewline(s, r);
                        return closeLineEnd < n ? closeLineEnd + 1 : n;
                    }
                }
            }

            int lineEnd = IndexOfNewline(s, q);
            q = lineEnd < n ? lineEnd + 1 : n;
        }

        // Unclosed fence consumes the remainder of the document.
        return n;
    }

    /// <summary>
    /// Skips an inline code span starting at <paramref name="i"/> (a backtick).
    /// Returns the index just past the closing backtick run, or the index just
    /// past the opening run when there is no matching closer (the backticks are
    /// then literal text).
    /// </summary>
    private static int SkipInlineCode(string s, int i)
    {
        int n = s.Length;
        int p = i;
        int run = 0;
        while (p < n && s[p] == '`')
        {
            p++;
            run++;
        }

        int j = p;
        while (j < n)
        {
            if (s[j] == '`')
            {
                int k = j;
                int closeLen = 0;
                while (k < n && s[k] == '`')
                {
                    k++;
                    closeLen++;
                }

                if (closeLen == run)
                {
                    return k;
                }

                j = k;
                continue;
            }

            j++;
        }

        // No matching closing run: the opening backticks are literal.
        return p;
    }

    /// <summary>
    /// Finds the closing <c>$$</c> for a block expression, starting at
    /// <paramref name="from"/>. Block math may span multiple lines. Returns the
    /// index of the closing <c>$$</c>, or <c>-1</c> when unmatched.
    /// </summary>
    private static int FindBlockDollarCloser(string s, int from)
    {
        int n = s.Length;
        int j = from;
        while (j < n)
        {
            char c = s[j];
            if (c == '\\')
            {
                j += 2;
                continue;
            }

            if (c == '$')
            {
                if (j + 1 < n && s[j + 1] == '$')
                {
                    return j;
                }

                j++;
                continue;
            }

            j++;
        }

        return -1;
    }

    /// <summary>
    /// Finds the closing single <c>$</c> for an inline expression on the same
    /// line, starting at <paramref name="from"/>. Escaped <c>\$</c> sequences are
    /// skipped and a candidate must satisfy the closing-delimiter rules. Returns
    /// the index of the closing <c>$</c>, or <c>-1</c> when unmatched.
    /// </summary>
    private static int FindInlineDollarCloser(string s, int from)
    {
        int n = s.Length;
        int j = from;
        while (j < n)
        {
            char c = s[j];
            if (c == '\\')
            {
                j += 2;
                continue;
            }

            if (c == '\n')
            {
                // Inline math does not cross line boundaries.
                return -1;
            }

            if (c == '$' && CanCloseDollar(s, j))
            {
                return j;
            }

            j++;
        }

        return -1;
    }

    /// <summary>
    /// Finds the closing delimiter for a backslash-delimited expression (the
    /// <c>\)</c> of <c>\(</c> or the <c>\]</c> of <c>\[</c>), starting at
    /// <paramref name="from"/>. Returns the index of the closing backslash, or
    /// <c>-1</c> when unmatched.
    /// </summary>
    private static int FindBackslashCloser(string s, int from, char closerSecondChar)
    {
        int n = s.Length;
        int j = from;
        while (j < n)
        {
            if (s[j] == '\\')
            {
                if (j + 1 < n && s[j + 1] == closerSecondChar)
                {
                    return j;
                }

                // Some other escaped character: skip both.
                j += 2;
                continue;
            }

            j++;
        }

        return -1;
    }

    /// <summary>
    /// Determines whether the <c>$</c> at <paramref name="i"/> may open an inline
    /// expression. The character after it must not be whitespace, and the
    /// character before it must not be a digit (so currency like <c>100$</c> does
    /// not open math).
    /// </summary>
    private static bool CanOpenDollar(string s, int i)
    {
        int n = s.Length;
        if (i + 1 >= n)
        {
            return false;
        }

        char next = s[i + 1];
        if (IsWhitespace(next))
        {
            return false;
        }

        if (i > 0 && IsDigit(s[i - 1]))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Determines whether the <c>$</c> at <paramref name="j"/> may close an inline
    /// expression. The character before it must not be whitespace, and the
    /// character after it must not be a digit (so currency like <c>$200</c> does
    /// not close math).
    /// </summary>
    private static bool CanCloseDollar(string s, int j)
    {
        int n = s.Length;
        if (j == 0 || IsWhitespace(s[j - 1]))
        {
            return false;
        }

        if (j + 1 < n && IsDigit(s[j + 1]))
        {
            return false;
        }

        return true;
    }

    private static int IndexOfNewline(string s, int from)
    {
        int n = s.Length;
        for (int k = from; k < n; k++)
        {
            if (s[k] == '\n')
            {
                return k;
            }
        }

        return n;
    }

    private static bool IsWhitespace(char c) =>
        c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\f' || c == '\v';

    private static bool IsDigit(char c) => c >= '0' && c <= '9';
}
