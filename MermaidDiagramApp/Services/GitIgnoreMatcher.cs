using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Decides whether a repository-relative path is ignored by <c>.gitignore</c> rules, following
/// git's semantics: blank lines and <c>#</c> comments, <c>\#</c> / <c>\!</c> escapes, trailing-space
/// trimming, <c>!</c> negation, trailing <c>/</c> (directories only), anchoring (leading or inner
/// <c>/</c>), <c>*</c>, <c>?</c>, <c>**/</c>, <c>/**</c>, <c>/**/</c> and <c>[a-z]</c> / <c>[!a]</c>
/// classes. Rules of nested <c>.gitignore</c> files only apply below their own directory, deeper
/// files take precedence, the last matching rule wins, and nothing below an ignored directory can be
/// re-included. Patterns that can't be compiled are dropped (fail open); matching never throws.
/// </summary>
public sealed class GitIgnoreMatcher
{
    /// <summary>Per-pattern regex match timeout; a timed-out pattern counts as "no match".</summary>
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);

    private readonly bool _ignoreCase;
    private readonly Func<string, string?>? _loader;
    private readonly List<Rule> _excludeRules = new();
    private readonly Dictionary<string, List<Rule>> _rulesByDirectory = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loadedDirectories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _directoryCache = new(StringComparer.Ordinal);

    /// <summary>An empty matcher; add rules with <see cref="Add"/> / <see cref="AddExclude"/>.</summary>
    /// <param name="ignoreCase">Match case-insensitively (git's <c>core.ignorecase</c>, the Windows default).</param>
    public GitIgnoreMatcher(bool ignoreCase = false)
    {
        _ignoreCase = ignoreCase;
    }

    /// <summary>
    /// A matcher that loads each directory's <c>.gitignore</c> on demand, the first time a path
    /// below that directory is checked.
    /// </summary>
    /// <param name="gitIgnoreLoader">Directory relative path ('' = root, '/' separators) → <c>.gitignore</c> text, or null when there is none.</param>
    public GitIgnoreMatcher(Func<string, string?> gitIgnoreLoader, bool ignoreCase = false)
        : this(ignoreCase)
    {
        _loader = gitIgnoreLoader ?? throw new ArgumentNullException(nameof(gitIgnoreLoader));
    }

    /// <summary>Number of compiled rules loaded so far (all files).</summary>
    public int RuleCount
    {
        get
        {
            var count = _excludeRules.Count;
            foreach (var rules in _rulesByDirectory.Values) count += rules.Count;
            return count;
        }
    }

    /// <summary>
    /// Builds a matcher over a scanned folder: <c>.git/info/exclude</c> (lowest precedence) plus the
    /// root and nested <c>.gitignore</c> files, read lazily through <paramref name="fileSource"/>.
    /// </summary>
    public static GitIgnoreMatcher ForFileSource(string root, ICodebaseFileSource fileSource, bool ignoreCase = false)
    {
        if (fileSource == null) throw new ArgumentNullException(nameof(fileSource));
        const long maxIgnoreFileBytes = 1024 * 1024;

        var matcher = new GitIgnoreMatcher(
            relativeDirectory => SafeRead(fileSource, CodebaseMermaidGeneratorService.CombinePath(root, relativeDirectory.Length == 0 ? ".gitignore" : relativeDirectory + "/.gitignore"), maxIgnoreFileBytes),
            ignoreCase);
        var exclude = SafeRead(fileSource, CodebaseMermaidGeneratorService.CombinePath(root, ".git/info/exclude"), maxIgnoreFileBytes);
        if (exclude != null) matcher.AddExclude(exclude);
        return matcher;
    }

    /// <summary>Adds the rules of the <c>.gitignore</c> that lives in <paramref name="baseDirectory"/> ('' = root).</summary>
    public void Add(string baseDirectory, string content)
    {
        var directory = NormalizePath(baseDirectory ?? string.Empty);
        _loadedDirectories.Add(directory);
        if (string.IsNullOrEmpty(content)) return;

        if (!_rulesByDirectory.TryGetValue(directory, out var rules))
        {
            rules = new List<Rule>();
            _rulesByDirectory[directory] = rules;
        }

        rules.AddRange(ParseRules(content, directory));
        _directoryCache.Clear();
    }

    /// <summary>Adds <c>.git/info/exclude</c> rules: root-relative, lower precedence than every <c>.gitignore</c>.</summary>
    public void AddExclude(string content)
    {
        if (string.IsNullOrEmpty(content)) return;
        _excludeRules.AddRange(ParseRules(content, string.Empty));
        _directoryCache.Clear();
    }

    /// <summary>
    /// True when <paramref name="relativePath"/> ('/' or '\' separators, relative to the root) is
    /// ignored, either by its own rules or because a parent directory is ignored.
    /// </summary>
    public bool IsIgnored(string relativePath, bool isDirectory)
    {
        var path = NormalizePath(relativePath ?? string.Empty);
        if (path.Length == 0) return false;

        // A parent directory that is excluded can't have anything re-included below it.
        var slash = path.IndexOf('/');
        while (slash >= 0)
        {
            if (IsDirectoryIgnoredSelf(path.Substring(0, slash))) return true;
            slash = path.IndexOf('/', slash + 1);
        }

        return isDirectory ? IsDirectoryIgnoredSelf(path) : MatchSelf(path, isDirectory: false);
    }

    private bool IsDirectoryIgnoredSelf(string directory)
    {
        if (_directoryCache.TryGetValue(directory, out var cached)) return cached;
        var ignored = MatchSelf(directory, isDirectory: true);
        _directoryCache[directory] = ignored;
        return ignored;
    }

    /// <summary>Applies the rules that can see <paramref name="path"/>, ignoring its parents; last match wins.</summary>
    private bool MatchSelf(string path, bool isDirectory)
    {
        var ignored = false;
        var parentEnd = path.LastIndexOf('/');

        // Precedence (lowest first): info/exclude, root .gitignore, then deeper .gitignore files.
        ApplyRules(_excludeRules, path, isDirectory, ref ignored);
        ApplyDirectory(string.Empty, path, isDirectory, ref ignored);
        var slash = path.IndexOf('/');
        while (slash >= 0 && slash <= parentEnd)
        {
            var directory = path.Substring(0, slash);
            ApplyDirectory(directory, path.Substring(slash + 1), isDirectory, ref ignored);
            slash = path.IndexOf('/', slash + 1);
        }

        return ignored;
    }

    private void ApplyDirectory(string directory, string pathBelow, bool isDirectory, ref bool ignored)
    {
        EnsureLoaded(directory);
        if (_rulesByDirectory.TryGetValue(directory, out var rules))
        {
            ApplyRules(rules, pathBelow, isDirectory, ref ignored);
        }
    }

    private static void ApplyRules(List<Rule> rules, string path, bool isDirectory, ref bool ignored)
    {
        foreach (var rule in rules)
        {
            if (rule.DirectoryOnly && !isDirectory) continue;
            if (ignored == !rule.Negated) continue; // Can't change the outcome.
            if (rule.IsMatch(path)) ignored = !rule.Negated;
        }
    }

    private void EnsureLoaded(string directory)
    {
        if (_loader == null || !_loadedDirectories.Add(directory)) return;
        string? content;
        try
        {
            content = _loader(directory);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to read .gitignore in '{directory}': {ex.Message}");
            content = null;
        }

        if (string.IsNullOrEmpty(content)) return;
        var rules = new List<Rule>(ParseRules(content, directory));
        if (rules.Count == 0) return;
        if (_rulesByDirectory.TryGetValue(directory, out var existing)) existing.AddRange(rules);
        else _rulesByDirectory[directory] = rules;
    }

    private IEnumerable<Rule> ParseRules(string content, string baseDirectory)
    {
        foreach (var rawLine in content.Split('\n'))
        {
            var rule = TryCompile(rawLine, _ignoreCase);
            if (rule != null) yield return rule;
        }
    }

    /// <summary>Compiles one <c>.gitignore</c> line; null for blanks, comments and unsupported patterns.</summary>
    internal static Rule? TryCompile(string line, bool ignoreCase)
    {
        if (line == null) return null;
        line = line.TrimEnd('\r');
        if (line.Length == 0 || line[0] == '#') return null;

        // Trailing spaces are dropped unless escaped with a backslash.
        var end = line.Length;
        while (end > 0 && line[end - 1] == ' ' && !(end >= 2 && line[end - 2] == '\\')) end--;
        line = line.Substring(0, end);
        if (line.Length == 0) return null;

        var negated = false;
        if (line[0] == '!')
        {
            negated = true;
            line = line.Substring(1);
        }

        var directoryOnly = false;
        while (line.Length > 0 && line[line.Length - 1] == '/' && !(line.Length >= 2 && line[line.Length - 2] == '\\'))
        {
            directoryOnly = true;
            line = line.Substring(0, line.Length - 1);
        }

        if (line.Length == 0) return null;

        // A slash at the start or in the middle anchors the pattern to the .gitignore's directory.
        var anchored = line.IndexOf('/') >= 0;
        if (line[0] == '/') line = line.Substring(1);
        if (line.Length == 0) return null;

        var body = TranslateGlob(line);
        if (body == null) return null;

        var pattern = anchored ? "^" + body + "$" : "^(?:.*/)?" + body + "$";
        try
        {
            var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
            return new Rule(new Regex(pattern, options, MatchTimeout), negated, directoryOnly);
        }
        catch (ArgumentException ex)
        {
            System.Diagnostics.Debug.WriteLine($"Unsupported .gitignore pattern '{line}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Glob → regex body (no anchors). Null when the glob is malformed (e.g. a trailing backslash).</summary>
    private static string? TranslateGlob(string glob)
    {
        var sb = new StringBuilder(glob.Length * 2);
        var i = 0;
        while (i < glob.Length)
        {
            var c = glob[i];
            switch (c)
            {
                case '*':
                {
                    var j = i;
                    while (j < glob.Length && glob[j] == '*') j++;
                    var atSegmentStart = i == 0 || glob[i - 1] == '/';
                    var atSegmentEnd = j == glob.Length || glob[j] == '/';
                    if (j - i >= 2 && atSegmentStart && atSegmentEnd)
                    {
                        if (j == glob.Length)
                        {
                            // "**" alone or a trailing "/**": everything (inside).
                            sb.Append(".*");
                            i = j;
                        }
                        else
                        {
                            // Leading "**/" or inner "/**/": zero or more directories.
                            sb.Append("(?:.*/)?");
                            i = j + 1;
                        }
                    }
                    else
                    {
                        // Any other run of asterisks behaves like a single "*".
                        sb.Append("[^/]*");
                        i = j;
                    }

                    break;
                }
                case '?':
                    sb.Append("[^/]");
                    i++;
                    break;
                case '[':
                {
                    // An unclosed class never matches in git, so the whole pattern is dropped.
                    var cls = TryTranslateClass(glob, i, out var next);
                    if (cls == null) return null;
                    sb.Append(cls);
                    i = next;
                    break;
                }
                case '\\':
                    if (i + 1 >= glob.Length) return null;
                    sb.Append(Regex.Escape(glob[i + 1].ToString()));
                    i += 2;
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    i++;
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>"[a-z]", "[!a]" or "[^a]" starting at <paramref name="start"/>; null when there is no closing bracket.</summary>
    private static string? TryTranslateClass(string glob, int start, out int next)
    {
        next = start;
        var i = start + 1;
        var negated = false;
        if (i < glob.Length && (glob[i] == '!' || glob[i] == '^'))
        {
            negated = true;
            i++;
        }

        var content = new StringBuilder();
        var first = true;
        while (i < glob.Length)
        {
            var c = glob[i];
            if (c == ']' && !first)
            {
                if (content.Length == 0) return null;
                next = i + 1;
                // Classes never match '/', like git's wildmatch with WM_PATHNAME.
                return negated ? "[^/" + content + "]" : "(?:(?!/)[" + content + "])";
            }

            if (c == '\\')
            {
                if (i + 1 >= glob.Length) return null;
                AppendClassChar(content, glob[i + 1]);
                i += 2;
            }
            else
            {
                if (c == '-' && !first && i + 1 < glob.Length && glob[i + 1] != ']') content.Append('-');
                else AppendClassChar(content, c);
                i++;
            }

            first = false;
        }

        return null;
    }

    private static void AppendClassChar(StringBuilder sb, char c)
    {
        if (c is '\\' or ']' or '[' or '^' or '-') sb.Append('\\');
        sb.Append(c);
    }

    private static string NormalizePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized.Substring(2);
        return normalized.Trim('/');
    }

    private static string? SafeRead(ICodebaseFileSource source, string fullPath, long maxBytes)
    {
        try
        {
            return source.ReadText(fullPath, maxBytes);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to read '{fullPath}': {ex.Message}");
            return null;
        }
    }

    /// <summary>One compiled pattern.</summary>
    internal sealed class Rule
    {
        private readonly Regex _regex;

        public Rule(Regex regex, bool negated, bool directoryOnly)
        {
            _regex = regex;
            Negated = negated;
            DirectoryOnly = directoryOnly;
        }

        public bool Negated { get; }
        public bool DirectoryOnly { get; }

        public bool IsMatch(string path)
        {
            try
            {
                return _regex.IsMatch(path);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
