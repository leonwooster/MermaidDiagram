using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 ignore-pattern glob over workspace-relative <c>/</c> paths: <c>**</c> (any folders),
    /// <c>*</c> and <c>?</c> (within one segment), <c>[abc]</c>/<c>[a-z]</c>/<c>[!a]</c> classes and a leading
    /// <c>!</c> negation. A pattern without <c>/</c> matches at any depth (<c>*.md</c> = <c>**/*.md</c>); a
    /// pattern also matches everything below a matched folder. Matching uses a 100 ms regex timeout
    /// (a timeout counts as no match).
    /// </summary>
    public sealed class PathGlob
    {
        public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);

        private readonly Regex _regex;

        private PathGlob(string pattern, bool negated, Regex regex)
        {
            Pattern = pattern;
            IsNegated = negated;
            _regex = regex;
        }

        public string Pattern { get; }

        public bool IsNegated { get; }

        /// <summary>Default case rule: insensitive on Windows, sensitive elsewhere.</summary>
        public static bool DefaultIgnoreCase => OperatingSystem.IsWindows();

        public static bool TryParse(string? pattern, bool ignoreCase, out PathGlob? glob, out string? error)
        {
            glob = null;
            error = null;
            if (string.IsNullOrWhiteSpace(pattern))
            {
                error = "Empty pattern";
                return false;
            }

            var p = pattern.Trim().Replace('\\', '/');
            var negated = false;
            if (p.StartsWith("!", StringComparison.Ordinal))
            {
                negated = true;
                p = p.Substring(1);
            }

            while (p.StartsWith("./", StringComparison.Ordinal)) p = p.Substring(2);
            if (p.StartsWith("/", StringComparison.Ordinal)) p = p.TrimStart('/');
            else if (!p.Contains('/')) p = "**/" + p;
            p = p.TrimEnd('/');
            if (p.Length == 0)
            {
                error = "Empty pattern";
                return false;
            }

            if (!TryTranslate(p, out var body, out error)) return false;
            var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
            try
            {
                glob = new PathGlob(pattern.Trim(), negated, new Regex("^" + body + "(?:/.*)?$", options, MatchTimeout));
                return true;
            }
            catch (ArgumentException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static PathGlob Parse(string pattern, bool? ignoreCase = null) =>
            TryParse(pattern, ignoreCase ?? DefaultIgnoreCase, out var glob, out var error)
                ? glob!
                : throw new FormatException(error);

        public static bool IsValid(string? pattern, out string? error) => TryParse(pattern, false, out _, out error);

        /// <summary>True when <paramref name="relativePath"/> matches the pattern (negation is ignored here; see <see cref="PathGlobSet"/>).</summary>
        public bool IsMatch(string? relativePath)
        {
            if (string.IsNullOrEmpty(relativePath)) return false;
            var path = relativePath.Replace('\\', '/').TrimStart('/');
            while (path.StartsWith("./", StringComparison.Ordinal)) path = path.Substring(2);
            try
            {
                return _regex.IsMatch(path);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        private static bool TryTranslate(string p, out string body, out string? error)
        {
            var sb = new StringBuilder();
            error = null;
            body = string.Empty;
            var i = 0;
            while (i < p.Length)
            {
                var c = p[i];
                if (c == '*')
                {
                    if (i + 1 < p.Length && p[i + 1] == '*')
                    {
                        var atStart = i == 0 || p[i - 1] == '/';
                        var followedBySlash = i + 2 < p.Length && p[i + 2] == '/';
                        var atEnd = i + 2 == p.Length;
                        if (atStart && followedBySlash)
                        {
                            sb.Append("(?:.*/)?");
                            i += 3;
                            continue;
                        }

                        if (atStart && atEnd)
                        {
                            // "a/**" → everything below a (the folder suffix adds "(?:/.*)?")
                            if (sb.Length >= 1 && sb[sb.Length - 1] == '/')
                            {
                                sb.Length -= 1;
                                sb.Append("(?:/.*)?");
                            }
                            else
                            {
                                sb.Append(".*");
                            }

                            i += 2;
                            continue;
                        }

                        sb.Append(".*");
                        i += 2;
                        continue;
                    }

                    sb.Append("[^/]*");
                    i++;
                    continue;
                }

                if (c == '?')
                {
                    sb.Append("[^/]");
                    i++;
                    continue;
                }

                if (c == '[')
                {
                    var close = p.IndexOf(']', i + 1);
                    if (close < 0 || close == i + 1)
                    {
                        error = "Unclosed '[' in pattern";
                        return false;
                    }

                    var inner = p.Substring(i + 1, close - i - 1);
                    var negate = inner.StartsWith("!", StringComparison.Ordinal) || inner.StartsWith("^", StringComparison.Ordinal);
                    if (negate) inner = inner.Substring(1);
                    if (inner.Length == 0)
                    {
                        error = "Empty character class";
                        return false;
                    }

                    sb.Append('[');
                    if (negate) sb.Append('^');
                    foreach (var ch in inner)
                    {
                        if (ch == '-' ) sb.Append('-');
                        else if (ch == '\\' || ch == '^' || ch == '[' || ch == ']') sb.Append('\\').Append(ch);
                        else sb.Append(ch);
                    }

                    sb.Append(']');
                    i = close + 1;
                    continue;
                }

                if (c == ']')
                {
                    error = "Unmatched ']' in pattern";
                    return false;
                }

                sb.Append(Regex.Escape(c.ToString()));
                i++;
            }

            body = sb.ToString();
            return true;
        }
    }

    /// <summary>An ordered glob list: the last matching pattern wins, so <c>!keep.md</c> re-includes.</summary>
    public sealed class PathGlobSet
    {
        private readonly IReadOnlyList<PathGlob> _globs;

        public PathGlobSet(IEnumerable<string>? patterns, bool? ignoreCase = null)
        {
            var ic = ignoreCase ?? PathGlob.DefaultIgnoreCase;
            var list = new List<PathGlob>();
            foreach (var p in patterns ?? Array.Empty<string>())
            {
                if (PathGlob.TryParse(p, ic, out var g, out _)) list.Add(g!);
            }

            _globs = list;
        }

        public int Count => _globs.Count;

        public bool IsMatch(string? relativePath)
        {
            var matched = false;
            foreach (var g in _globs)
            {
                if (g.IsNegated ? matched && g.IsMatch(relativePath) : !matched && g.IsMatch(relativePath))
                {
                    matched = !g.IsNegated;
                }
            }

            return matched;
        }
    }
}
