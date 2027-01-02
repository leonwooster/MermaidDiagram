using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// In-source suppressions (spec §4.4), all Mermaid comments:
    /// <c>%% mermaidlint-disable [IDS]</c> … <c>%% mermaidlint-enable [IDS]</c>, <c>%% mermaidlint-disable-next-line [IDS]</c>,
    /// and <c>%% mermaidlint-disable-file</c> (first significant line of a <c>.mmd</c> or of a block).
    /// No ids = every rule. Unknown ids become <c>LINT000</c> info findings.
    /// </summary>
    public sealed class LintSuppressions
    {
        public const string UnknownRuleId = "LINT000";
        public const string UnknownRuleName = "unknown-rule-id";

        private static readonly Regex Directive = new(
            @"^\s*%%\s*mermaidlint-(?<kind>disable-next-line|disable-file|disable|enable)\b(?<ids>[^%]*)$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        private readonly List<(int From, int To, HashSet<string>? Ids)> _ranges = new();
        private readonly Dictionary<int, HashSet<string>?> _lines = new();
        private readonly List<(int Line, string Id)> _unknown = new();

        public bool DisablesAll { get; private set; }

        public IReadOnlyList<(int Line, string Id)> UnknownIds => _unknown;

        /// <summary>Parses lines <paramref name="startLine"/>..<paramref name="endLine"/> (1-based, inclusive).</summary>
        public static LintSuppressions Parse(IReadOnlyList<string> lines, int startLine, int endLine, Func<string, bool>? isKnownRule = null)
        {
            isKnownRule ??= id => LintRuleCatalog.IsKnownId(id);
            var result = new LintSuppressions();
            var open = new Dictionary<string, int>(StringComparer.Ordinal);
            int? openAll = null;
            var firstSignificant = true;
            var last = System.Math.Min(endLine, lines.Count);
            for (var l = System.Math.Max(1, startLine); l <= last; l++)
            {
                var text = lines[l - 1] ?? string.Empty;
                if (string.IsNullOrWhiteSpace(text)) continue;
                Match m;
                try { m = Directive.Match(text); }
                catch (RegexMatchTimeoutException) { continue; }
                if (!m.Success)
                {
                    firstSignificant = false;
                    continue;
                }

                var kind = m.Groups["kind"].Value;
                var ids = m.Groups["ids"].Value.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
                var known = new HashSet<string>(StringComparer.Ordinal);
                foreach (var id in ids)
                {
                    if (isKnownRule(id)) known.Add(id);
                    else result._unknown.Add((l, id));
                }

                var all = ids.Count == 0;
                switch (kind)
                {
                    case "disable-file":
                        if (firstSignificant) result.DisablesAll = true;
                        break;
                    case "disable-next-line":
                        result._lines[l + 1] = all ? null : known;
                        break;
                    case "disable":
                        if (all) openAll ??= l;
                        else foreach (var id in known) open.TryAdd(id, l);
                        break;
                    case "enable":
                        if (all)
                        {
                            if (openAll.HasValue) result._ranges.Add((openAll.Value, l, null));
                            openAll = null;
                            foreach (var p in open) result._ranges.Add((p.Value, l, new HashSet<string>(StringComparer.Ordinal) { p.Key }));
                            open.Clear();
                        }
                        else
                        {
                            foreach (var id in known)
                            {
                                if (open.TryGetValue(id, out var from))
                                {
                                    result._ranges.Add((from, l, new HashSet<string>(StringComparer.Ordinal) { id }));
                                    open.Remove(id);
                                }
                            }
                        }

                        break;
                }

                firstSignificant = false;
            }

            if (openAll.HasValue) result._ranges.Add((openAll.Value, int.MaxValue, null));
            foreach (var p in open) result._ranges.Add((p.Value, int.MaxValue, new HashSet<string>(StringComparer.Ordinal) { p.Key }));
            return result;
        }

        /// <summary>True when <paramref name="ruleId"/> is suppressed on 1-based <paramref name="line"/>.</summary>
        public bool IsSuppressed(string ruleId, int line)
        {
            if (DisablesAll) return true;
            if (_lines.TryGetValue(line, out var set) && (set == null || set.Contains(ruleId))) return true;
            foreach (var (from, to, ids) in _ranges)
            {
                if (line > from && line < to && (ids == null || ids.Contains(ruleId))) return true;
            }

            return false;
        }
    }
}
