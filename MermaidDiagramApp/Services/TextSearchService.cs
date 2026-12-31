using System;
using System.Collections.Generic;
using System.Text;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Options for <see cref="TextSearchService"/>.
/// </summary>
public sealed record SearchOptions
{
    /// <summary>Default options: case-insensitive, matches anywhere.</summary>
    public static SearchOptions Default { get; } = new();

    /// <summary>Match letter case exactly (ordinal comparison).</summary>
    public bool CaseSensitive { get; init; }

    /// <summary>
    /// Only match whole words: a query that starts (ends) with a word character must not be
    /// preceded (followed) by a letter, digit or underscore.
    /// </summary>
    public bool WholeWord { get; init; }
}

/// <summary>
/// A match of a search query: <see cref="Length"/> characters starting at <see cref="Index"/>.
/// </summary>
public readonly record struct SearchMatch(int Index, int Length)
{
    /// <summary>Index just past the end of the match.</summary>
    public int End => Index + Length;
}

/// <summary>
/// Result of a replace operation: the new text and how many matches were replaced.
/// </summary>
public readonly record struct ReplaceResult(string Text, int Count);

/// <summary>
/// UI-independent find &amp; replace over plain text, used by the editor's Find &amp; Replace
/// bar. Matches never overlap: after a match, searching continues at its end.
/// </summary>
public static class TextSearchService
{
    /// <summary>
    /// All non-overlapping matches of <paramref name="query"/> in <paramref name="text"/>, in
    /// order. An empty query or text yields no matches.
    /// </summary>
    public static IReadOnlyList<SearchMatch> FindAll(string? text, string? query, SearchOptions? options = null)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query))
        {
            return Array.Empty<SearchMatch>();
        }

        options ??= SearchOptions.Default;
        var comparison = options.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var matches = new List<SearchMatch>();

        var position = 0;
        while (position <= text.Length - query.Length)
        {
            var index = text.IndexOf(query, position, comparison);
            if (index < 0) break;

            if (options.WholeWord && !IsWholeWordAt(text, index, query))
            {
                position = index + 1;
                continue;
            }

            matches.Add(new SearchMatch(index, query.Length));
            position = index + query.Length;
        }

        return matches;
    }

    /// <summary>
    /// Index (into <paramref name="matches"/>) of the first match starting at or after
    /// <paramref name="caretPosition"/>, wrapping around to the first match. -1 if there are none.
    /// </summary>
    public static int FindNextIndex(IReadOnlyList<SearchMatch> matches, int caretPosition)
    {
        if (matches == null || matches.Count == 0) return -1;

        for (var i = 0; i < matches.Count; i++)
        {
            if (matches[i].Index >= caretPosition) return i;
        }
        return 0;
    }

    /// <summary>
    /// Index (into <paramref name="matches"/>) of the last match starting before
    /// <paramref name="caretPosition"/>, wrapping around to the last match. -1 if there are none.
    /// </summary>
    public static int FindPreviousIndex(IReadOnlyList<SearchMatch> matches, int caretPosition)
    {
        if (matches == null || matches.Count == 0) return -1;

        for (var i = matches.Count - 1; i >= 0; i--)
        {
            if (matches[i].Index < caretPosition) return i;
        }
        return matches.Count - 1;
    }

    /// <summary>
    /// Replaces the single <paramref name="match"/> with <paramref name="replacement"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The match is not inside <paramref name="text"/>.</exception>
    public static string ReplaceMatch(string text, SearchMatch match, string? replacement)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (match.Index < 0 || match.Length < 0 || match.End > text.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(match), match, "The match is outside the text.");
        }

        return string.Concat(text.AsSpan(0, match.Index), (replacement ?? string.Empty).AsSpan(), text.AsSpan(match.End));
    }

    /// <summary>
    /// Replaces every match of <paramref name="query"/> (as found by <see cref="FindAll"/>)
    /// with <paramref name="replacement"/>. Returns the original text and 0 when nothing matched.
    /// </summary>
    public static ReplaceResult ReplaceAll(string? text, string? query, string? replacement, SearchOptions? options = null)
    {
        text ??= string.Empty;
        var matches = FindAll(text, query, options);
        if (matches.Count == 0)
        {
            return new ReplaceResult(text, 0);
        }

        replacement ??= string.Empty;
        var builder = new StringBuilder(text.Length + (matches.Count * (replacement.Length - matches[0].Length)));
        var copied = 0;
        foreach (var match in matches)
        {
            builder.Append(text, copied, match.Index - copied);
            builder.Append(replacement);
            copied = match.End;
        }
        builder.Append(text, copied, text.Length - copied);

        return new ReplaceResult(builder.ToString(), matches.Count);
    }

    /// <summary>
    /// Text for the find bar's match counter: "3 of 12", "12 results" (no current match),
    /// "No results", or empty when there is no query.
    /// </summary>
    public static string FormatMatchCounter(int currentIndex, int matchCount, bool hasQuery)
    {
        if (!hasQuery) return string.Empty;
        if (matchCount <= 0) return "No results";
        if (currentIndex < 0 || currentIndex >= matchCount)
        {
            return matchCount == 1 ? "1 result" : $"{matchCount} results";
        }
        return $"{currentIndex + 1} of {matchCount}";
    }

    /// <summary>
    /// 0-based line and column of <paramref name="index"/> in <paramref name="text"/>, counting
    /// \r\n, \n and \r as one line break each.
    /// </summary>
    public static (int Line, int Column) GetLineAndColumn(string? text, int index)
    {
        if (string.IsNullOrEmpty(text) || index <= 0) return (0, 0);

        index = System.Math.Min(index, text.Length);
        var line = 0;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
        {
            var c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                if (i + 1 >= index) break; // index points between \r and \n
                i++;
            }
            else if (c != '\n' && c != '\r')
            {
                continue;
            }

            line++;
            lineStart = i + 1;
        }

        return (line, index - lineStart);
    }

    /// <summary>
    /// Character index of a 0-based line and column in <paramref name="text"/> (the inverse of
    /// <see cref="GetLineAndColumn"/>), clamped to the text and to the line's length.
    /// </summary>
    public static int GetIndex(string? text, int line, int column)
    {
        if (string.IsNullOrEmpty(text)) return 0;

        var lineStart = 0;
        for (var current = 0; current < line; current++)
        {
            var next = text.IndexOfAny(LineBreakChars, lineStart);
            if (next < 0) return text.Length;
            lineStart = next + (text[next] == '\r' && next + 1 < text.Length && text[next + 1] == '\n' ? 2 : 1);
        }

        var lineEnd = text.IndexOfAny(LineBreakChars, lineStart);
        if (lineEnd < 0) lineEnd = text.Length;
        return lineStart + System.Math.Clamp(column, 0, lineEnd - lineStart);
    }

    private static readonly char[] LineBreakChars = { '\r', '\n' };

    private static bool IsWholeWordAt(string text, int index, string query)
    {
        if (IsWordChar(query[0]) && index > 0 && IsWordChar(text[index - 1]))
        {
            return false;
        }

        var end = index + query.Length;
        if (IsWordChar(query[^1]) && end < text.Length && IsWordChar(text[end]))
        {
            return false;
        }

        return true;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
