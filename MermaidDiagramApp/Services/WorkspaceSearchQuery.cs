using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary>
/// A search result excerpt split around the highlighted match, for the three <c>Run</c>s of a
/// Search view row (Before / Match in accent SemiBold / After).
/// </summary>
public sealed record ExcerptParts(string Before, string Match, string After);

/// <summary>
/// What Search in Workspace looks for: plain text or a .NET regular expression, with Match case
/// and Whole word options. Plain whole-word matching uses the editor Find rule
/// (<see cref="TextSearchService"/>): a word boundary is only required on a side where the query
/// itself starts / ends with a letter, digit or underscore. Regex whole-word matching applies the
/// same rule to the matched text.
/// </summary>
public sealed record WorkspaceSearchQuery(string Text, bool CaseSensitive = false, bool WholeWord = false, bool IsRegex = false)
{
    /// <summary>Time budget for regex matching per file; a file that exceeds it is skipped and counted.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>True when there is nothing to search for.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Text);

    /// <summary>
    /// Validates the query. False for an empty query (<paramref name="error"/> null) and for an
    /// invalid regular expression (<paramref name="error"/> = "Invalid regular expression: …").
    /// </summary>
    public bool TryCompile(out string? error) => TryCreateMatcher(out _, out error);

    /// <summary>
    /// Builds the line matcher for this query. Same failure rules as <see cref="TryCompile"/>.
    /// </summary>
    public bool TryCreateMatcher(out WorkspaceSearchMatcher? matcher, out string? error)
    {
        matcher = null;
        error = null;
        if (IsEmpty) return false;

        if (!IsRegex)
        {
            matcher = new WorkspaceSearchMatcher(this, null);
            return true;
        }

        try
        {
            var options = RegexOptions.CultureInvariant;
            if (!CaseSensitive) options |= RegexOptions.IgnoreCase;
            matcher = new WorkspaceSearchMatcher(this, new Regex(Text, options, RegexTimeout));
            return true;
        }
        catch (ArgumentException ex)
        {
            error = "Invalid regular expression: " + ex.Message;
            return false;
        }
    }
}

/// <summary>
/// Finds the matches of a <see cref="WorkspaceSearchQuery"/> within single lines. Matches never
/// overlap and are never empty (zero-length regex matches such as <c>^</c> are skipped). Regex
/// matching can throw <see cref="RegexMatchTimeoutException"/>.
/// </summary>
public sealed class WorkspaceSearchMatcher
{
    private readonly WorkspaceSearchQuery _query;
    private readonly Regex? _regex;

    internal WorkspaceSearchMatcher(WorkspaceSearchQuery query, Regex? regex)
    {
        _query = query;
        _regex = regex;
    }

    public WorkspaceSearchQuery Query => _query;

    /// <summary>All non-overlapping, non-empty matches in <paramref name="line"/>, in order.</summary>
    public IReadOnlyList<SearchMatch> FindAll(string? line)
    {
        if (string.IsNullOrEmpty(line)) return Array.Empty<SearchMatch>();

        if (_regex == null)
        {
            return TextSearchService.FindAll(line, _query.Text, new SearchOptions
            {
                CaseSensitive = _query.CaseSensitive,
                WholeWord = _query.WholeWord
            });
        }

        var matches = new List<SearchMatch>();
        for (var match = _regex.Match(line); match.Success; match = match.NextMatch())
        {
            if (match.Length == 0) continue;
            if (_query.WholeWord && !IsWholeWordAt(line, match.Index, match.Length)) continue;
            matches.Add(new SearchMatch(match.Index, match.Length));
        }
        return matches;
    }

    /// <summary>The editor Find rule applied to an arbitrary span of <paramref name="text"/>.</summary>
    internal static bool IsWholeWordAt(string text, int index, int length)
    {
        if (length <= 0) return false;
        if (IsWordChar(text[index]) && index > 0 && IsWordChar(text[index - 1])) return false;

        var end = index + length;
        if (IsWordChar(text[end - 1]) && end < text.Length && IsWordChar(text[end])) return false;
        return true;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
