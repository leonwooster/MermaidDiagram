using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Extracts the heading outline (table of contents) of a Markdown document for the outline
/// sidebar. Recognizes CommonMark ATX headings (<c>#</c> through <c>######</c>) and skips
/// fenced code blocks; setext (underlined) headings are not included.
/// </summary>
public static class MarkdownOutlineParser
{
    /// <summary>Lines indented by this many columns or more are indented code, not headings or fences.</summary>
    private const int MaxIndent = 3;

    // Links and images keep their text; an escaped "\[" does not start one
    private static readonly Regex ImagePattern = new(@"(?<!\\)!\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex InlineLinkPattern = new(@"(?<!\\)\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex ReferenceLinkPattern = new(@"(?<!\\)\[([^\]]*)\]\[[^\]]*\]", RegexOptions.Compiled);
    private static readonly Regex AutolinkPattern = new(@"<((?:https?|ftp|mailto):[^>\s]+)>", RegexOptions.Compiled);
    private static readonly Regex HtmlTagPattern = new(@"</?[A-Za-z][A-Za-z0-9-]*(?:\s[^<>]*)?/?>", RegexOptions.Compiled);
    private static readonly Regex StrongEmphasisPattern = new(@"\*\*\*(?=\S)(.+?)(?<=\S)\*\*\*", RegexOptions.Compiled);
    private static readonly Regex StrongAsteriskPattern = new(@"\*\*(?=\S)(.+?)(?<=\S)\*\*", RegexOptions.Compiled);
    private static readonly Regex StrongUnderscorePattern = new(@"(?<![\p{L}\p{N}_])__(?=\S)(.+?)(?<=\S)__(?![\p{L}\p{N}_])", RegexOptions.Compiled);
    private static readonly Regex StrikethroughPattern = new(@"~~(?=\S)(.+?)(?<=\S)~~", RegexOptions.Compiled);
    private static readonly Regex EmphasisAsteriskPattern = new(@"\*(?=\S)(.+?)(?<=\S)\*", RegexOptions.Compiled);
    private static readonly Regex EmphasisUnderscorePattern = new(@"(?<![\p{L}\p{N}_])_(?=\S)(.+?)(?<=\S)_(?![\p{L}\p{N}_])", RegexOptions.Compiled);
    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Characters github-slugger removes: everything except letters, marks, digits, connector punctuation, spaces and hyphens.</summary>
    private static readonly Regex SlugRemovePattern = new(@"[^\p{L}\p{M}\p{N}\p{Pc} -]", RegexOptions.Compiled);

    /// <summary>
    /// Returns the document's headings in source order. Headings inside fenced code blocks and
    /// headings whose text is empty after cleanup are skipped.
    /// </summary>
    public static IReadOnlyList<OutlineHeading> Parse(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return Array.Empty<OutlineHeading>();
        }

        var headings = new List<OutlineHeading>();
        var slugOccurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var fenceChar = '\0';
        var fenceLength = 0;
        var lineNumber = 0;

        foreach (var line in EnumerateLines(markdown))
        {
            lineNumber++;

            if (fenceChar != '\0')
            {
                if (IsClosingFence(line, fenceChar, fenceLength))
                {
                    fenceChar = '\0';
                }
                continue;
            }

            if (TryParseOpeningFence(line, out fenceChar, out fenceLength))
            {
                continue;
            }

            if (TryParseAtxHeading(line, out var level, out var rawTitle))
            {
                var title = StripInlineMarkdown(rawTitle);
                if (title.Length == 0) continue;

                headings.Add(new OutlineHeading(level, title, lineNumber, CreateUniqueSlug(title, slugOccurrences)));
            }
        }

        return headings;
    }

    /// <summary>
    /// GitHub-style anchor slug (github-slugger): lower-cased, punctuation and symbols removed,
    /// each space replaced by a hyphen. Does not de-duplicate.
    /// </summary>
    public static string CreateSlug(string? title)
    {
        if (string.IsNullOrEmpty(title)) return string.Empty;
        return SlugRemovePattern.Replace(title.ToLowerInvariant(), string.Empty).Replace(' ', '-');
    }

    /// <summary>
    /// Removes inline Markdown from heading text: emphasis, strikethrough, code-span backticks,
    /// links and images (keeping their text), HTML tags and backslash escapes. Code-span
    /// contents are kept verbatim. Whitespace is collapsed and trimmed.
    /// </summary>
    public static string StripInlineMarkdown(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        // Links first, so link text that contains a code span ([`Api`](url)) is unwrapped too
        text = ImagePattern.Replace(text, "$1");
        text = InlineLinkPattern.Replace(text, "$1");
        text = ReferenceLinkPattern.Replace(text, "$1");

        var result = new StringBuilder(text.Length);
        var plain = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];

            // Backslash escape: keep the pair together so the escaped character is never
            // treated as a code span or emphasis delimiter
            if (c == '\\' && i + 1 < text.Length && IsAsciiPunctuation(text[i + 1]))
            {
                plain.Append(c).Append(text[i + 1]);
                i += 2;
                continue;
            }

            if (c == '`')
            {
                var run = CountRun(text, i, '`');
                var close = FindClosingBacktickRun(text, i + run, run);
                if (close < 0)
                {
                    plain.Append('`', run); // unmatched backticks are literal
                    i += run;
                    continue;
                }

                result.Append(StripFormatting(plain.ToString()));
                plain.Clear();

                var code = text.Substring(i + run, close - (i + run));
                if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0)
                {
                    code = code.Substring(1, code.Length - 2);
                }
                result.Append(code);
                i = close + run;
                continue;
            }

            plain.Append(c);
            i++;
        }

        result.Append(StripFormatting(plain.ToString()));
        return WhitespacePattern.Replace(result.ToString(), " ").Trim();
    }

    private static string StripFormatting(string text)
    {
        if (text.Length == 0) return text;

        // Hide escaped characters behind unique private-use placeholders while the patterns run
        Dictionary<char, char>? escapes = null;
        if (text.IndexOf('\\') >= 0)
        {
            var builder = new StringBuilder(text.Length);
            var next = '';
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length && IsAsciiPunctuation(text[i + 1]) && next < '')
                {
                    escapes ??= new Dictionary<char, char>();
                    escapes[next] = text[i + 1];
                    builder.Append(next++);
                    i++;
                }
                else
                {
                    builder.Append(text[i]);
                }
            }
            text = builder.ToString();
        }

        text = AutolinkPattern.Replace(text, "$1");
        text = HtmlTagPattern.Replace(text, string.Empty);
        text = StrongEmphasisPattern.Replace(text, "$1");
        text = StrongAsteriskPattern.Replace(text, "$1");
        text = StrongUnderscorePattern.Replace(text, "$1");
        text = StrikethroughPattern.Replace(text, "$1");
        text = EmphasisAsteriskPattern.Replace(text, "$1");
        text = EmphasisUnderscorePattern.Replace(text, "$1");

        if (escapes != null)
        {
            var builder = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                builder.Append(escapes.TryGetValue(c, out var original) ? original : c);
            }
            text = builder.ToString();
        }

        return text;
    }

    /// <summary>
    /// Same de-duplication as github-slugger: the first "foo" is "foo", later ones "foo-1",
    /// "foo-2", ..., skipping suffixes already taken by another heading.
    /// </summary>
    private static string CreateUniqueSlug(string title, Dictionary<string, int> occurrences)
    {
        var baseSlug = CreateSlug(title);
        var slug = baseSlug;
        while (occurrences.ContainsKey(slug))
        {
            var count = occurrences[baseSlug] + 1;
            occurrences[baseSlug] = count;
            slug = $"{baseSlug}-{count}";
        }
        occurrences[slug] = 0;
        return slug;
    }

    private static bool TryParseAtxHeading(string line, out int level, out string title)
    {
        level = 0;
        title = string.Empty;

        if (!TryGetContentStart(line, out var start)) return false;

        var hashes = CountRun(line, start, '#');
        if (hashes < 1 || hashes > 6) return false;

        var afterHashes = start + hashes;
        if (afterHashes < line.Length && line[afterHashes] != ' ' && line[afterHashes] != '\t')
        {
            return false; // "#5" or "#hashtag" is not a heading
        }

        var content = line.Substring(afterHashes).Trim(' ', '\t');

        // Optional closing sequence: trailing #s preceded by a space (or the whole content)
        var end = content.Length;
        while (end > 0 && content[end - 1] == '#') end--;
        if (end == 0)
        {
            content = string.Empty;
        }
        else if (end < content.Length && (content[end - 1] == ' ' || content[end - 1] == '\t'))
        {
            content = content.Substring(0, end).TrimEnd(' ', '\t');
        }

        level = hashes;
        title = content;
        return true;
    }

    private static bool TryParseOpeningFence(string line, out char fenceChar, out int fenceLength)
    {
        fenceChar = '\0';
        fenceLength = 0;

        if (!TryGetContentStart(line, out var start)) return false;

        var c = line[start];
        if (c != '`' && c != '~') return false;

        var run = CountRun(line, start, c);
        if (run < 3) return false;

        // A backtick fence's info string may not contain backticks (that's an inline code span)
        if (c == '`' && line.IndexOf('`', start + run) >= 0) return false;

        fenceChar = c;
        fenceLength = run;
        return true;
    }

    private static bool IsClosingFence(string line, char fenceChar, int fenceLength)
    {
        if (!TryGetContentStart(line, out var start)) return false;

        var run = CountRun(line, start, fenceChar);
        if (run < fenceLength) return false;

        for (var i = start + run; i < line.Length; i++)
        {
            if (line[i] != ' ' && line[i] != '\t') return false;
        }
        return true;
    }

    /// <summary>
    /// Finds the first non-blank character of a line indented by at most three columns
    /// (tabs advance to the next multiple of four). False for blank or more indented lines.
    /// </summary>
    private static bool TryGetContentStart(string line, out int start)
    {
        var column = 0;
        start = 0;
        while (start < line.Length)
        {
            var c = line[start];
            if (c == ' ')
            {
                column++;
            }
            else if (c == '\t')
            {
                column += 4 - (column % 4);
            }
            else
            {
                break;
            }

            if (column > MaxIndent) return false;
            start++;
        }

        return start < line.Length;
    }

    private static int CountRun(string text, int start, char c)
    {
        var end = start;
        while (end < text.Length && text[end] == c) end++;
        return end - start;
    }

    /// <summary>Index of the next run of exactly <paramref name="length"/> backticks at or after <paramref name="from"/>, or -1.</summary>
    private static int FindClosingBacktickRun(string text, int from, int length)
    {
        var i = from;
        while (i < text.Length)
        {
            if (text[i] != '`')
            {
                i++;
                continue;
            }

            var run = CountRun(text, i, '`');
            if (run == length) return i;
            i += run;
        }
        return -1;
    }

    private static bool IsAsciiPunctuation(char c) =>
        c is >= '!' and <= '/' or >= ':' and <= '@' or >= '[' and <= '`' or >= '{' and <= '~';

    /// <summary>Splits on \r\n, \n and \r (a trailing newline does not add an empty line).</summary>
    private static IEnumerable<string> EnumerateLines(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c != '\n' && c != '\r') continue;

            yield return text.Substring(start, i - start);
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            start = i + 1;
        }

        if (start < text.Length)
        {
            yield return text.Substring(start);
        }
    }
}
