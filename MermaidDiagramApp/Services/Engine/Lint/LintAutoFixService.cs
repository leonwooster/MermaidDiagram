using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>A previewable lint fix: one <see cref="SourceEdit"/> (one undo step, expected-lines guarded).</summary>
    public sealed record LintFixPlan(string FixId, string Title, string Description, SourceEdit Edit, string PreviewUnifiedDiff,
        IReadOnlyList<string> ResolvedIssueFingerprints, bool IsSafe);

    /// <summary>
    /// Deterministic, idempotent lint auto-fixes (spec §4.6). Patches are composed with
    /// <see cref="MermaidSourcePatcher.TryCompose"/> into a single <see cref="SourceEdit"/> whose
    /// <c>ExpectedOldLines</c> make a stale document fail to apply. The issues are re-computed from the
    /// given lines, so a result from older text is refused. Never runs on diagrams with parser warnings.
    /// </summary>
    public static class LintAutoFixService
    {
        public const string AddDirection = "add-direction";
        public const string RemoveOrphans = "remove-orphans";
        public const string NormalizeIdCasing = "normalize-id-casing";
        public const string DedupeLabels = "dedupe-labels";
        public const string AnnotateDenseSubgraph = "annotate-dense-subgraph";
        public const string SplitDenseSubgraph = "split-dense-subgraph";
        public const string AllSafeFixId = "all-safe";

        public const string StaleMessage = "The diagram changed; re-run the linter.";
        public const string NothingToFixMessage = "Nothing to fix.";
        public const string ParserWarningMessage = "The diagram has syntax problems; fix them before applying lint fixes.";
        public const string UnknownFixMessage = "Unknown fix.";
        public const string SplitUnverifiedMessage = "The split can't be verified (subgraph membership would change); split the subgraph manually.";

        /// <summary>Every fix id in canonical order.</summary>
        public static IReadOnlyList<string> AllFixIds { get; } = new[] { AddDirection, RemoveOrphans, NormalizeIdCasing, DedupeLabels, AnnotateDenseSubgraph, SplitDenseSubgraph };

        /// <summary>Fixes "Fix all safe" applies, in application order.</summary>
        public static IReadOnlyList<string> SafeFixIds { get; } = new[] { AddDirection, RemoveOrphans, DedupeLabels, AnnotateDenseSubgraph };

        public static bool IsSafe(string fixId) => SafeFixIds.Contains(fixId, StringComparer.Ordinal);

        public static string TitleOf(string fixId) => fixId switch
        {
            AddDirection => "Add a direction",
            RemoveOrphans => "Remove unused nodes",
            NormalizeIdCasing => "Normalize id casing",
            DedupeLabels => "Make duplicate labels unique",
            AnnotateDenseSubgraph => "Annotate dense subgraph",
            SplitDenseSubgraph => "Split dense subgraph",
            AllSafeFixId => "Fix all safe problems",
            _ => fixId
        };

        public static string DescriptionOf(string fixId) => fixId switch
        {
            AddDirection => "Appends TD (or the configured direction) to the flowchart header.",
            RemoveOrphans => "Deletes declarations of nodes with no connections and unused participants.",
            NormalizeIdCasing => "Renames ids to the diagram's main naming style in every statement. External links to these ids may break.",
            DedupeLabels => "Adds (2), (3), … to repeated labels.",
            AnnotateDenseSubgraph => "Adds a mermaidlint comment after the subgraph line.",
            SplitDenseSubgraph => "Moves the subgraph's nodes into nested parts of at most the configured size.",
            _ => string.Empty
        };

        /// <summary>Fix ids offered by a result's issues, in canonical order.</summary>
        public static IReadOnlyList<string> AvailableFixes(LintDiagramResult result)
        {
            var ids = new HashSet<string>(result?.Issues.SelectMany(i => i.FixIds) ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            return AllFixIds.Where(ids.Contains).ToList();
        }

        public static bool TryPlan(string[] documentLines, DiagramBlock block, LintDiagramResult result, string fixId,
            LintEffectiveConfig cfg, out LintFixPlan? plan, out string? error)
        {
            plan = null;
            error = null;
            cfg ??= LintEffectiveConfig.Default;
            if (!AllFixIds.Contains(fixId, StringComparer.Ordinal)) { error = UnknownFixMessage; return false; }
            if (documentLines == null || block == null || result == null) { error = StaleMessage; return false; }
            if (block.ContentEndLine > documentLines.Length || block.ContentStartLine < 1) { error = StaleMessage; return false; }

            var requested = result.Issues.Where(i => i.FixIds.Contains(fixId)).Select(i => i.Fingerprint).ToHashSet(StringComparer.Ordinal);
            if (requested.Count == 0) { error = NothingToFixMessage; return false; }
            var relativePath = result.Issues.FirstOrDefault()?.RelativePath ?? string.Empty;

            var ctx = LintContextBuilder.Build(block, documentLines, cfg);
            if (ctx == null) { error = StaleMessage; return false; }
            if (ctx.HasParserWarnings) { error = ParserWarningMessage; return false; }

            var fresh = new LintEngine().LintBlock(relativePath, documentLines, block, cfg);
            var freshFix = fresh.Issues.Where(i => i.FixIds.Contains(fixId)).ToList();
            if (freshFix.Count == 0) { error = NothingToFixMessage; return false; }
            var issues = freshFix.Where(i => requested.Contains(i.Fingerprint)).ToList();
            if (issues.Count == 0) { error = StaleMessage; return false; }

            List<SourcePatch>? patches;
            switch (fixId)
            {
                case AddDirection: patches = PlanAddDirection(ctx, cfg); break;
                case RemoveOrphans: patches = PlanRemoveOrphans(ctx, issues); break;
                case DedupeLabels: patches = PlanDedupe(ctx, issues); break;
                case AnnotateDenseSubgraph: patches = PlanAnnotate(ctx, issues, cfg); break;
                case SplitDenseSubgraph: patches = PlanSplit(ctx, issues, cfg, out error); break;
                case NormalizeIdCasing: patches = PlanNormalize(ctx, issues, cfg); break;
                default: patches = null; break;
            }

            if (patches == null) { error ??= NothingToFixMessage; return false; }
            if (patches.Count == 0) { error = NothingToFixMessage; return false; }
            if (!MermaidSourcePatcher.TryCompose(documentLines, block, patches, out var edit, out error)) return false;
            if (edit == null) { error = NothingToFixMessage; return false; }

            if (fixId == SplitDenseSubgraph && !VerifySplit(documentLines, block, edit, ctx, issues, cfg))
            {
                error = SplitUnverifiedMessage;
                return false;
            }

            plan = new LintFixPlan(fixId, TitleOf(fixId), DescriptionOf(fixId), edit, Preview(documentLines, edit),
                issues.Select(i => i.Fingerprint).ToList(), IsSafe(fixId));
            return true;
        }

        /// <summary>
        /// Applies every safe fix of every diagram in sequence (re-linting between fixes) and returns ONE
        /// composed edit spanning the first to the last changed line.
        /// </summary>
        public static bool TryPlanAllSafe(string[] documentLines, IReadOnlyList<DiagramBlock> blocks, IReadOnlyList<LintDiagramResult> results,
            LintEffectiveConfig cfg, out LintFixPlan? plan, out string? error)
        {
            plan = null;
            error = null;
            cfg ??= LintEffectiveConfig.Default;
            if (documentLines == null || blocks == null || results == null || blocks.Count == 0) { error = NothingToFixMessage; return false; }
            var isMarkdown = blocks[0].IsMarkdownFence;
            var relativePath = results.SelectMany(r => r.Issues).FirstOrDefault()?.RelativePath ?? string.Empty;
            var working = documentLines.ToArray();
            var resolved = new List<string>();
            var engine = new LintEngine();
            foreach (var result in results.OrderBy(r => r.DiagramIndex))
            {
                foreach (var fix in SafeFixIds)
                {
                    var current = MermaidElementLocator.EnumerateBlocks(string.Join("\n", working), isMarkdown);
                    var block = current.FirstOrDefault(b => b.Index == result.DiagramIndex - 1);
                    if (block == null) break;
                    var fresh = engine.LintBlock(relativePath, working, block, cfg);
                    if (!fresh.Issues.Any(i => i.FixIds.Contains(fix))) continue;
                    if (!TryPlan(working, block, fresh, fix, cfg, out var step, out var stepError))
                    {
                        if (stepError == ParserWarningMessage) break;
                        continue;
                    }

                    var text = string.Join("\n", working);
                    if (!MermaidSourceEditService.TryApply(text, step!.Edit, out var updated)) continue;
                    working = MarkdownFenceScanner.SplitLines(updated);
                    resolved.AddRange(step.ResolvedIssueFingerprints);
                }
            }

            var edit = MinimalEdit(documentLines, working);
            if (edit == null) { error = NothingToFixMessage; return false; }
            plan = new LintFixPlan(AllSafeFixId, TitleOf(AllSafeFixId), "Applies every safe fix in one step.", edit, Preview(documentLines, edit),
                resolved.Distinct(StringComparer.Ordinal).ToList(), true);
            return true;
        }

        #region Fixes

        private static List<SourcePatch>? PlanAddDirection(LintContext ctx, LintEffectiveConfig cfg)
        {
            if (ctx.DiagramType != "flowchart" || ctx.HeaderLine <= 0) return null;
            var updated = FlowchartHeaderReader.WithDirection(ctx.Lines[ctx.HeaderLine - 1], cfg.DefaultDirection);
            return updated == null ? null : new List<SourcePatch> { SourcePatch.Replace(ctx.HeaderLine, updated) };
        }

        private static readonly Regex StyleOrClick = new(@"^\s*(?:style|click)\s+(?<id>[^\s,]+)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        private static readonly Regex ClassAssign = new(@"^(?<lead>\s*class\s+)(?<list>\S+)(?<rest>\s+\S.*)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        private static List<SourcePatch> PlanRemoveOrphans(LintContext ctx, IReadOnlyList<LintIssue> issues)
        {
            var ids = issues.SelectMany(i => i.Elements).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
            var patches = new List<SourcePatch>();
            var first = ctx.Block.ContentStartLine;
            var last = System.Math.Min(ctx.Block.ContentEndLine, ctx.Lines.Length);
            switch (ctx.DiagramType)
            {
                case "flowchart":
                {
                    var model = ctx.Flowchart!;
                    foreach (var line in model.Lines)
                    {
                        var original = ctx.Lines[line.Line - 1];
                        string? updated = null;
                        if (line.Kind == FlowchartLineKind.Statement)
                        {
                            var text = original;
                            foreach (var st in model.Statements.Where(s => s.Line == line.Line).OrderByDescending(s => s.Start))
                            {
                                if (st.Links.Count != 0 || st.Groups.Count != 1) continue;
                                var group = st.Groups[0];
                                var kept = group.Where(n => !ids.Contains(n.Id)).ToList();
                                if (kept.Count == group.Count) continue;
                                if (kept.Count == 0)
                                {
                                    var end = st.End;
                                    var j = end;
                                    while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                                    if (j < text.Length && text[j] == ';')
                                    {
                                        end = j + 1;
                                        // a leading "C; A --> B": drop the space after the separator too
                                        if (text.Substring(0, st.Start).Trim().Length == 0)
                                        {
                                            while (end < text.Length && text[end] == ' ') end++;
                                        }
                                    }
                                    text = text.Substring(0, st.Start) + text.Substring(end);
                                }
                                else
                                {
                                    var replacement = string.Join(" & ", kept.Select(n => original.Substring(n.IdStart, n.End - n.IdStart)));
                                    text = text.Substring(0, st.Start) + replacement + text.Substring(st.End);
                                }
                            }

                            if (text != original) updated = text;
                        }
                        else if (line.Kind == FlowchartLineKind.Directive)
                        {
                            var trimmed = original.TrimStart();
                            var sc = StyleOrClick.Match(original);
                            if (sc.Success && ids.Contains(sc.Groups["id"].Value)) updated = string.Empty;
                            var ca = ClassAssign.Match(original);
                            if (trimmed.StartsWith("class ", StringComparison.Ordinal) && ca.Success)
                            {
                                var list = ca.Groups["list"].Value.Split(',');
                                var keep = list.Where(x => !ids.Contains(x.Trim())).ToList();
                                if (keep.Count == 0) updated = string.Empty;
                                else if (keep.Count != list.Length) updated = ca.Groups["lead"].Value + string.Join(",", keep) + ca.Groups["rest"].Value;
                            }
                        }

                        if (updated == null) continue;
                        if (updated.Trim().Trim(';').Trim().Length == 0) patches.Add(SourcePatch.Delete(line.Line));
                        else patches.Add(SourcePatch.Replace(line.Line, updated.TrimEnd()));
                    }

                    break;
                }

                case "sequence":
                    foreach (var d in ctx.Sequence!.Declarations.Where(d => ids.Contains(d.Id)).Select(d => d.Line).Distinct())
                    {
                        patches.Add(SourcePatch.Delete(d));
                    }

                    break;

                case "state":
                    for (var l = first; l <= last; l++)
                    {
                        var text = ctx.Lines[l - 1];
                        foreach (var id in ids)
                        {
                            var e = Regex.Escape(id);
                            if (Regex.IsMatch(text, @"^\s*state\s+(?:""[^""]*""\s+as\s+)?" + e + @"\s*(?:<<\w+>>)?\s*$")
                                || Regex.IsMatch(text, @"^\s*" + e + @"\s*:")
                                || Regex.IsMatch(text, @"^\s*style\s+" + e + @"\s"))
                            {
                                patches.Add(SourcePatch.Delete(l));
                                break;
                            }
                        }
                    }

                    break;

                case "class":
                    foreach (var c in ctx.Class!.Classes.Where(c => ids.Contains(c.Name)))
                    {
                        if (c.Members.Count > 0 || c.Declarations.Any(d => d.HasBody)) continue;
                        foreach (var l in c.Declarations.Select(d => d.StartLine).Concat(c.StereotypeLines).Distinct()) patches.Add(SourcePatch.Delete(l));
                    }

                    break;

                case "er":
                    foreach (var e in ctx.Er!.Entities.Where(e => ids.Contains(e.Name)))
                    {
                        if (e.Attributes.Any()) continue;
                        foreach (var l in e.BareLines) patches.Add(SourcePatch.Delete(l));
                        foreach (var b in e.Blocks)
                        {
                            var end = b.EndLine == 0 ? b.StartLine : b.EndLine;
                            for (var l = b.StartLine; l <= end; l++) patches.Add(SourcePatch.Delete(l));
                        }
                    }

                    break;
            }

            return patches.GroupBy(p => (p.Kind, p.Line)).Select(g => g.First()).ToList();
        }

        private static List<SourcePatch>? PlanDedupe(LintContext ctx, IReadOnlyList<LintIssue> issues)
        {
            var kind = ctx.DiagramType switch { "state" => "state", "class" => "class", "er" => "entity", _ => "node" };
            var text = string.Join("\n", ctx.Lines);
            var used = new HashSet<string>(ctx.Nodes.Select(n => DuplicateLabelRule.NormalizeLabel(n.Label)), StringComparer.OrdinalIgnoreCase);
            foreach (var issue in issues)
            {
                var nodes = issue.Elements.Select(e => ctx.Node(e.Id)).Where(n => n != null).Select(n => n!).OrderBy(n => n.Line).ThenBy(n => n.Id, StringComparer.Ordinal).ToList();
                if (nodes.Count < 2) continue;
                var baseLabel = DuplicateLabelRule.NormalizeLabel(nodes[0].Label);
                var next = 2;
                foreach (var node in nodes.Skip(1))
                {
                    string candidate;
                    do { candidate = $"{baseLabel} ({next++})"; } while (used.Contains(candidate));
                    var location = MermaidElementLocator.Locate(text, ctx.Block.IsMarkdownFence, ctx.Block.Index, node.Id, kind);
                    if (location == null) continue;
                    if (!MermaidSourceEditService.TryRenameLabel(text, location, candidate, out var edit, out _) || edit == null) continue;
                    if (!MermaidSourceEditService.TryApply(text, edit, out var updated)) continue;
                    text = updated;
                    used.Add(candidate);
                }
            }

            return LinePatches(ctx.Lines, MarkdownFenceScanner.SplitLines(text), ctx.Block);
        }

        private static string AnnotationPrefix(string id) => $"%% mermaidlint ARCH004: subgraph {id} ";

        private static List<SourcePatch> PlanAnnotate(LintContext ctx, IReadOnlyList<LintIssue> issues, LintEffectiveConfig cfg)
        {
            var max = cfg.Threshold("maxNodesPerSubgraph", "ARCH004");
            var patches = new List<SourcePatch>();
            foreach (var id in issues.SelectMany(i => i.Elements).Where(e => e.Kind == "subgraph").Select(e => e.Id).Distinct(StringComparer.Ordinal))
            {
                var sg = ctx.Subgraphs.FirstOrDefault(s => s.Id == id);
                if (sg == null) continue;
                var next = sg.StartLine + 1;
                while (next <= ctx.Lines.Length && string.IsNullOrWhiteSpace(ctx.Lines[next - 1])) next++;
                if (next <= ctx.Lines.Length && ctx.Lines[next - 1].TrimStart().StartsWith(AnnotationPrefix(id), StringComparison.Ordinal)) continue;
                var indent = MermaidSourcePatcher.IndentFor(ctx.Lines, sg.StartLine, body: true);
                patches.Add(SourcePatch.After(sg.StartLine, indent + AnnotationPrefix(id) + $"has {sg.Members.Count} nodes (max {max}); consider splitting"));
            }

            return patches;
        }

        private static List<SourcePatch>? PlanSplit(LintContext ctx, IReadOnlyList<LintIssue> issues, LintEffectiveConfig cfg, out string? error)
        {
            error = null;
            if (ctx.DiagramType != "flowchart") { error = NothingToFixMessage; return null; }
            var max = System.Math.Max(1, cfg.Threshold("maxNodesPerSubgraph", "ARCH004"));
            var patches = new List<SourcePatch>();
            foreach (var id in issues.SelectMany(i => i.Elements).Where(e => e.Kind == "subgraph").Select(e => e.Id).Distinct(StringComparer.Ordinal))
            {
                var sg = ctx.Subgraphs.FirstOrDefault(s => s.Id == id);
                if (sg == null || sg.HasNestedSubgraphs || id.Contains('~')) { error = SplitUnverifiedMessage; return null; }
                var parts = Partition(ctx, sg, max);
                var k = parts.Count;
                for (var i = 1; i <= k; i++)
                {
                    if (ctx.Flowchart!.AllIds.Contains($"{id}_part{i}")) { error = SplitUnverifiedMessage; return null; }
                }

                var indent = MermaidSourcePatcher.IndentFor(ctx.Lines, sg.StartLine, body: true);
                var unit = MermaidSourcePatcher.Unit(indent);
                var title = (sg.Title ?? id).Replace("\"", "#quot;");
                for (var i = 0; i < k; i++)
                {
                    patches.Add(SourcePatch.After(sg.StartLine, $"{indent}subgraph {id}_part{i + 1} [\"{title} ({i + 1}/{k})\"]"));
                    foreach (var member in parts[i]) patches.Add(SourcePatch.After(sg.StartLine, indent + unit + member));
                    patches.Add(SourcePatch.After(sg.StartLine, indent + "end"));
                }
            }

            return patches;
        }

        /// <summary>Members split into ⌈N/M⌉ parts: connected components first (by first member), then source order.</summary>
        internal static List<List<string>> Partition(LintContext ctx, LintSubgraph sg, int max)
        {
            var members = sg.Members.ToList();
            var set = new HashSet<string>(members, StringComparer.Ordinal);
            var (keys, adjacency) = GraphAlgorithms.BuildAdjacency(members, ctx.Edges.Where(e => set.Contains(e.From) && set.Contains(e.To)).Select(e => (e.From, e.To)));
            var ordered = GraphAlgorithms.WeakComponents(keys.Count, adjacency).SelectMany(c => c).Select(i => keys[i]).ToList();
            var parts = new List<List<string>>();
            for (var i = 0; i < ordered.Count; i += max) parts.Add(ordered.Skip(i).Take(max).ToList());
            return parts;
        }

        private static bool VerifySplit(string[] lines, DiagramBlock block, SourceEdit edit, LintContext before, IReadOnlyList<LintIssue> issues, LintEffectiveConfig cfg)
        {
            var text = string.Join("\n", lines);
            if (!MermaidSourceEditService.TryApply(text, edit, out var updated)) return false;
            var newLines = MarkdownFenceScanner.SplitLines(updated);
            var newBlock = MermaidElementLocator.EnumerateBlocks(updated, block.IsMarkdownFence).FirstOrDefault(b => b.Index == block.Index);
            if (newBlock == null) return false;
            var model = FlowchartStatementParser.Parse(newLines, newBlock);
            if (model == null) return false;
            var index = FlowchartSubgraphIndex.Build(model, newLines);
            var max = System.Math.Max(1, cfg.Threshold("maxNodesPerSubgraph", "ARCH004"));
            foreach (var id in issues.SelectMany(i => i.Elements).Where(e => e.Kind == "subgraph").Select(e => e.Id).Distinct(StringComparer.Ordinal))
            {
                var sg = before.Subgraphs.First(s => s.Id == id);
                var parts = Partition(before, sg, max);
                for (var i = 0; i < parts.Count; i++)
                {
                    foreach (var member in parts[i])
                    {
                        if (index.SubgraphOf(member) != $"{id}_part{i + 1}") return false;
                    }
                }
            }

            // Nodes outside the split subgraphs keep their membership
            foreach (var n in before.Nodes)
            {
                if (issues.Any(i => i.Elements.Any(e => e.Id == n.ParentId))) continue;
                if (index.SubgraphOf(n.Id) != n.ParentId) return false;
            }

            return true;
        }

        private static List<SourcePatch>? PlanNormalize(LintContext ctx, IReadOnlyList<LintIssue> issues, LintEffectiveConfig cfg)
        {
            var nodes = ctx.Nodes.Where(n => !n.IsPseudo && !ctx.IsIgnored(n.Id)).ToList();
            var target = IdCasing.ResolveTarget(nodes.Select(n => n.Id), cfg.IdCasing);
            var style = target ?? (cfg.IdCasing != "auto" ? cfg.IdCasing : "camel");
            var taken = new HashSet<string>(ctx.Nodes.Select(n => n.Id), StringComparer.Ordinal);
            foreach (var s in ctx.Subgraphs) taken.Add(s.Id);
            if (ctx.Flowchart != null) taken.UnionWith(ctx.Flowchart.AllIds);
            var renames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var issue in issues.OrderBy(i => i.Line))
            {
                foreach (var e in issue.Elements)
                {
                    if (renames.ContainsKey(e.Id)) continue;
                    var node = ctx.Node(e.Id);
                    if (node == null) continue;
                    var source = issue.RuleId == "STYLE006" ? node.Label : node.Id;
                    var baseId = IdCasing.Format(source, style);
                    if (baseId == node.Id || baseId.Length == 0) continue;
                    var candidate = baseId;
                    var n = 2;
                    while (taken.Contains(candidate)) candidate = baseId + "_" + n++;
                    taken.Add(candidate);
                    renames[node.Id] = candidate;
                }
            }

            if (renames.Count == 0) return null;
            var newLines = ctx.Lines.ToArray();
            if (ctx.DiagramType == "flowchart") RenameFlowchart(ctx, renames, newLines);
            else RenameGeneric(ctx, renames, newLines);
            return LinePatches(ctx.Lines, newLines, ctx.Block);
        }

        private static readonly Regex LinkOrStep = new(@"^\s*%%\s*@(?:link|step)\b", RegexOptions.CultureInvariant);

        private static void RenameFlowchart(LintContext ctx, IReadOnlyDictionary<string, string> renames, string[] newLines)
        {
            var model = ctx.Flowchart!;
            foreach (var line in model.Lines)
            {
                var original = ctx.Lines[line.Line - 1];
                var spans = new List<(int Start, int Length, string Text)>();
                if (line.Kind == FlowchartLineKind.Statement)
                {
                    foreach (var st in model.Statements.Where(s => s.Line == line.Line))
                    {
                        foreach (var group in st.Groups)
                        {
                            foreach (var n in group)
                            {
                                if (renames.TryGetValue(n.Id, out var to)) spans.Add((n.IdStart, n.Id.Length, to));
                            }
                        }
                    }
                }
                else if (line.Kind == FlowchartLineKind.Directive || (line.Kind == FlowchartLineKind.Comment && LinkOrStep.IsMatch(original)))
                {
                    var trimmed = original.TrimStart();
                    if (trimmed.StartsWith("classDef", StringComparison.Ordinal) || trimmed.StartsWith("linkStyle", StringComparison.Ordinal)) continue;
                    newLines[line.Line - 1] = ReplaceWords(original, renames, stopAtColon: false, skipQuotes: true);
                    continue;
                }

                if (spans.Count == 0) continue;
                var sb = new StringBuilder(original);
                foreach (var (start, length, text) in spans.OrderByDescending(s => s.Start))
                {
                    sb.Remove(start, length).Insert(start, text);
                }

                newLines[line.Line - 1] = sb.ToString();
            }
        }

        private static void RenameGeneric(LintContext ctx, IReadOnlyDictionary<string, string> renames, string[] newLines)
        {
            var skip = new HashSet<int>();
            if (ctx.Class != null) foreach (var l in ctx.Class.Lines.Where(l => l.Kind is ClassLineKind.ClassBodyLine or ClassLineKind.Comment or ClassLineKind.Note)) skip.Add(l.Line);
            if (ctx.Er != null) foreach (var l in ctx.Er.Lines.Where(l => l.Kind is ErDiagramLineKind.Attribute or ErDiagramLineKind.Comment)) skip.Add(l.Line);
            var first = ctx.Block.HeaderLine > 0 ? ctx.Block.HeaderLine + 1 : ctx.Block.ContentStartLine;
            var last = System.Math.Min(ctx.Block.ContentEndLine, ctx.Lines.Length);
            for (var l = first; l <= last; l++)
            {
                var text = ctx.Lines[l - 1];
                var trimmed = text.TrimStart();
                if (trimmed.StartsWith("%%", StringComparison.Ordinal) && !LinkOrStep.IsMatch(text)) continue;
                if (skip.Contains(l) && !LinkOrStep.IsMatch(text)) continue;
                if (trimmed.StartsWith("note ", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("classDef", StringComparison.Ordinal)) continue;
                newLines[l - 1] = ReplaceWords(text, renames, stopAtColon: !LinkOrStep.IsMatch(text), skipQuotes: true);
            }
        }

        /// <summary>Whole-id replacement outside double quotes (and before the first ':' when asked).</summary>
        internal static string ReplaceWords(string line, IReadOnlyDictionary<string, string> renames, bool stopAtColon, bool skipQuotes)
        {
            static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
            var sb = new StringBuilder();
            var i = 0;
            var inQuote = false;
            while (i < line.Length)
            {
                var c = line[i];
                if (skipQuotes && c == '"') { inQuote = !inQuote; sb.Append(c); i++; continue; }
                if (!inQuote && stopAtColon && c == ':') { sb.Append(line, i, line.Length - i); break; }
                if (!inQuote && IsWord(c) && (i == 0 || !(IsWord(line[i - 1]) || line[i - 1] == '-' && i >= 2 && IsWord(line[i - 2]))))
                {
                    var j = i;
                    while (j < line.Length && (IsWord(line[j]) || (line[j] == '-' && j + 1 < line.Length && IsWord(line[j + 1])))) j++;
                    var token = line.Substring(i, j - i);
                    if (renames.TryGetValue(token, out var to)) { sb.Append(to); i = j; continue; }
                    // a kebab token may be "A-B"-style text; try the plain word prefix
                    var k = i;
                    while (k < line.Length && IsWord(line[k])) k++;
                    var word = line.Substring(i, k - i);
                    if (k < j && renames.TryGetValue(word, out var to2) && !(k + 1 < line.Length && IsWord(line[k + 1]) && line[k] == '-'))
                    {
                        sb.Append(to2);
                        i = k;
                        continue;
                    }

                    sb.Append(token);
                    i = j;
                    continue;
                }

                sb.Append(c);
                i++;
            }

            return sb.ToString();
        }

        #endregion

        #region Helpers

        /// <summary>Replace patches for changed lines inside the block (same line count required).</summary>
        private static List<SourcePatch>? LinePatches(IReadOnlyList<string> before, IReadOnlyList<string> after, DiagramBlock block)
        {
            if (before.Count != after.Count) return null;
            var patches = new List<SourcePatch>();
            for (var l = block.ContentStartLine; l <= block.ContentEndLine && l <= before.Count; l++)
            {
                if (!string.Equals(before[l - 1], after[l - 1], StringComparison.Ordinal)) patches.Add(SourcePatch.Replace(l, after[l - 1]));
            }

            return patches;
        }

        /// <summary>One edit from the first to the last differing line (at least one old line when possible); null when equal.</summary>
        internal static SourceEdit? MinimalEdit(IReadOnlyList<string> before, IReadOnlyList<string> after)
        {
            var prefix = 0;
            while (prefix < before.Count && prefix < after.Count && before[prefix] == after[prefix]) prefix++;
            if (prefix == before.Count && prefix == after.Count) return null;
            var suffix = 0;
            while (suffix < before.Count - prefix && suffix < after.Count - prefix && before[before.Count - 1 - suffix] == after[after.Count - 1 - suffix]) suffix++;
            var removeCount = before.Count - prefix - suffix;
            if (removeCount == 0)
            {
                if (prefix > 0) prefix--;
                else if (suffix > 0) suffix--;
                removeCount = before.Count - prefix - suffix;
            }

            var oldLines = before.Skip(prefix).Take(removeCount).ToList();
            var newLines = after.Skip(prefix).Take(after.Count - prefix - suffix).ToList();
            return new SourceEdit(prefix + 1, removeCount, newLines, oldLines);
        }

        private static string Preview(IReadOnlyList<string> lines, SourceEdit edit)
        {
            var before = string.Join("\n", lines);
            if (!MermaidSourceEditService.TryApply(before, edit, out var after)) return string.Empty;
            return MarkdownDiffService.FormatUnifiedDiff(MarkdownDiffService.ComputeDiff(before, after, "before", "after"), 3);
        }

        #endregion
    }
}
