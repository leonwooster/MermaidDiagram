using System;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Syntax checks for git refs typed on the <c>--diff-pr</c> command line (<c>main</c>,
    /// <c>origin/main</c>, <c>v1.6.0</c>, <c>HEAD~3</c>, <c>main^2</c>) and for the hashes
    /// <c>git rev-parse</c> resolves them to. A safe ref can never be read by git as an option,
    /// a pathspec, a reflog selector or a range, so it can be passed as <c>{ref}^{commit}</c>.
    /// Only resolved hashes (<see cref="IsResolvedHash"/>) are ever passed to <c>git diff</c> or <c>git show</c>.
    /// </summary>
    public static class GitRefValidator
    {
        public const int MaxRefLength = 256;

        private static readonly Regex ResolvedHash = new(@"^(?:[0-9a-f]{40}|[0-9a-f]{64})\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Trailing <c>~N</c> / <c>^N</c> / <c>~</c> / <c>^</c> navigation suffixes (only at the end).</summary>
        private static readonly Regex NavigationSuffix = new(@"(?:[~^][0-9]*)+\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// True when <paramref name="s"/> is a ref name that is safe to hand to git: 1..256 ASCII
        /// characters from <c>[A-Za-z0-9._/@{}~^-]</c>; no leading <c>-</c> or <c>/</c>; no
        /// <c>..</c>, <c>//</c>, <c>@{</c>; no component starting with <c>.</c> or ending with
        /// <c>.lock</c>; no trailing <c>/</c> or <c>.</c>; <c>~N</c>/<c>^N</c> only as a suffix.
        /// <c>HEAD</c> and <c>@</c> alone are allowed.
        /// </summary>
        public static bool IsSafeRefName(string? s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > MaxRefLength) return false;
            if (s == "HEAD" || s == "@") return true;

            foreach (var c in s)
            {
                var allowed = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c is '.' or '_' or '/' or '@' or '{' or '}' or '~' or '^' or '-';
                if (!allowed) return false; // also rejects whitespace, control chars, \ : ? * [ and non-ASCII
            }

            if (s[0] is '-' or '/') return false;
            if (s.Contains("..", StringComparison.Ordinal) || s.Contains("//", StringComparison.Ordinal)
                || s.Contains("@{", StringComparison.Ordinal))
            {
                return false;
            }

            // Split off the navigation suffix; the base name must not contain ~ or ^ itself
            var suffix = NavigationSuffix.Match(s);
            var name = suffix.Success ? s.Substring(0, suffix.Index) : s;
            if (name.Length == 0) return false;
            if (name.IndexOf('~') >= 0 || name.IndexOf('^') >= 0) return false;
            // { and } only make sense in @{…} (rejected above) or ^{type} (we add ^{commit} ourselves)
            if (name.IndexOf('{') >= 0 || name.IndexOf('}') >= 0) return false;
            if (name == "HEAD" || name == "@") return true;

            if (name.EndsWith('/') || name.EndsWith('.')) return false;
            if (name[0] == '-') return false;

            foreach (var component in name.Split('/'))
            {
                if (component.Length == 0) return false;
                if (component[0] == '.') return false;
                if (component.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return false;
            }

            return true;
        }

        /// <summary>A full object id as <c>git rev-parse</c> prints it: 40 (SHA-1) or 64 (SHA-256) lowercase hex digits.</summary>
        public static bool IsResolvedHash(string? s) => s != null && ResolvedHash.IsMatch(s);
    }
}
