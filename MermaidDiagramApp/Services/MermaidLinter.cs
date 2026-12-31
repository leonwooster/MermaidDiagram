using System;
using MermaidDiagramApp.Models;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Version-specific lint rules for Mermaid code. The last result is cached per (code, version),
    /// so linting unchanged code on each preview render does not re-scan it.
    /// </summary>
    public partial class MermaidLinter
    {
        private readonly object _gate = new();
        private string? _lastCode;
        private Version? _lastVersion;
        private List<SyntaxIssue>? _lastIssues;

        /// <summary>
        /// Returns the lint issues for <paramref name="code"/>. Each call returns a new list, so
        /// callers may modify it.
        /// </summary>
        public List<SyntaxIssue> Lint(string code, Version mermaidVersion)
        {
            lock (_gate)
            {
                if (_lastIssues != null
                    && Equals(_lastVersion, mermaidVersion)
                    && string.Equals(_lastCode, code, StringComparison.Ordinal))
                {
                    return new List<SyntaxIssue>(_lastIssues);
                }
            }

            var issues = LintCore(code, mermaidVersion);

            lock (_gate)
            {
                _lastCode = code;
                _lastVersion = mermaidVersion;
                _lastIssues = issues;
            }
            return new List<SyntaxIssue>(issues);
        }

        private static List<SyntaxIssue> LintCore(string code, Version mermaidVersion)
        {
            var issues = new List<SyntaxIssue>();

            // Rule: Check for incompatible Font Awesome syntax
            if (mermaidVersion < new Version(10, 0, 0))
            {
                // Older versions expect fa(icon-name)
                if (ModernIconRegex().IsMatch(code))
                {
                    issues.Add(new SyntaxIssue
                    {
                        Description = "You are using modern Font Awesome syntax (e.g., `fa:fa-icon`) with an older version of Mermaid.js.",
                        ProposeFix = (currentCode) => ModernIconRegex().Replace(currentCode, "fa($1)")
                    });
                }
            }
            else
            {
                // Modern versions expect `fa:fa-icon-name`
                if (LegacyIconRegex().IsMatch(code))
                {
                    issues.Add(new SyntaxIssue
                    {
                        Description = "You are using legacy Font Awesome syntax (e.g., fa(fa-icon)) with a modern version of Mermaid.js.",
                        // $1 already includes the "fa-" prefix: fa(fa-home) -> `fa:fa-home`
                        ProposeFix = (currentCode) => LegacyIconRegex().Replace(currentCode, "`fa:$1`")
                    });
                }
            }

            return issues;
        }

        [GeneratedRegex(@"`fa:fa-([a-zA-Z0-9-]+)`")]
        private static partial Regex ModernIconRegex();

        [GeneratedRegex(@"fa\((fa-[a-zA-Z0-9-]+)\)")]
        private static partial Regex LegacyIconRegex();
    }
}
