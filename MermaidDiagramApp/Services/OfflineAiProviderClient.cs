using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The built-in "Offline (built-in rules)" provider (spec §3.3): no I/O, no randomness, no model.
    /// The mode comes from the <see cref="AiPromptBuilder.ModeMarker"/> line of the system prompt and
    /// the data from the user prompt the <see cref="AiPromptBuilder"/> built:
    /// <list type="bullet">
    /// <item>Generate → <see cref="OfflineDiagramSketcher.Sketch"/>;</item>
    /// <item>FixError → <see cref="MermaidSyntaxFixer"/> over <see cref="MermaidSyntaxAnalyzer"/> issues;</item>
    /// <item>Explain → Markdown with Overview / Key components / Flow &amp; relationships / Notes from the statement parsers;</item>
    /// <item>Refactor → keyword rules: left-to-right, readable ids, group into subgraphs, clean up layout;
    /// an unknown instruction returns the diagram unchanged (the Copilot reports "unchanged").</item>
    /// </list>
    /// Replies are Markdown with one <c>```mermaid</c> fence (code modes), streamed in
    /// <see cref="ChunkSize"/>-character chunks without delay.
    /// </summary>
    public sealed class OfflineAiProviderClient : IAiStreamingProviderClient
    {
        /// <summary>Characters per streamed chunk.</summary>
        public const int ChunkSize = 48;

        public const string UnknownModeMessage = "Offline mode couldn't tell which Copilot mode this request is for.";
        public const string GeneratedNote = "Sketched offline with built-in rules; no data left this PC.";

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private static readonly Regex GeneratePrompt = new(@"^Create an? (?<type>.+?) diagram for: (?<prompt>.*)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline, RegexTimeout);

        private static readonly Regex FlowchartHeader = new(@"^(?<lead>\s*)(?<kw>flowchart|graph)(?<dir>\s+(?:TD|TB|BT|RL|LR))?(?<rest>\s*(?:;.*)?)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        private static readonly Regex DirectiveIds = new(@"^(?<lead>\s*(?:class|style|click)\s+)(?<list>[^\s]+)(?<rest>.*)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        private static readonly HashSet<string> ReservedIds = new(StringComparer.OrdinalIgnoreCase)
        {
            "end", "graph", "flowchart", "subgraph", "class", "classDef", "style", "linkStyle", "click", "direction", "default",
            "call", "href", "TD", "TB", "BT", "RL", "LR",
        };

        public OfflineAiProviderClient(AiProviderConfig? config = null)
        {
            Config = config ?? AiProviderDefaults.For(AiProviderKind.Offline);
        }

        public AiProviderKind Kind => AiProviderKind.Offline;

        public AiProviderConfig Config { get; }

        /// <inheritdoc />
        public Task<AiCompletionResponse> CompleteAsync(AiCompletionRequest request, CancellationToken ct) =>
            Task.FromResult(Complete(request, ct));

        /// <inheritdoc />
        public Task<AiConnectionTestResult> TestConnectionAsync(CancellationToken ct) =>
            Task.FromResult(new AiConnectionTestResult(true, "Offline mode is ready. It uses built-in rules; no data leaves this PC.",
                new[] { AiProviderDefaults.OfflineModel }));

        /// <inheritdoc />
        public async IAsyncEnumerable<AiStreamChunk> StreamAsync(AiCompletionRequest request, AiStreamOutcome outcome,
            [EnumeratorCancellation] CancellationToken ct)
        {
            outcome ??= new AiStreamOutcome();
            var response = Complete(request, ct);
            if (!response.Success)
            {
                outcome.Response = response;
                yield break;
            }

            var text = response.Text;
            for (var i = 0; i < text.Length; i += ChunkSize)
            {
                if (ct.IsCancellationRequested)
                {
                    outcome.Response = Cancelled(response.Model);
                    yield break;
                }
                yield return new AiStreamChunk(text.Substring(i, System.Math.Min(ChunkSize, text.Length - i)), false, null);
            }
            if (ct.IsCancellationRequested)
            {
                outcome.Response = Cancelled(response.Model);
                yield break;
            }
            outcome.Response = response;
            await Task.CompletedTask.ConfigureAwait(false);
            yield return new AiStreamChunk(string.Empty, true, response.FinishReason);
        }

        private AiCompletionResponse Complete(AiCompletionRequest? request, CancellationToken ct)
        {
            var model = string.IsNullOrWhiteSpace(request?.Model) ? Config.Model ?? AiProviderDefaults.OfflineModel : request!.Model.Trim();
            if (ct.IsCancellationRequested) return Cancelled(model);
            if (request == null) return Fail(AiErrorKind.InvalidConfig, "No AI request was given.", model);

            var endpointError = AiEndpointValidator.ValidateEndpoint(AiProviderKind.Offline, Config.Endpoint, new List<string>());
            if (endpointError != null) return Fail(AiErrorKind.InvalidConfig, endpointError, model);

            try
            {
                var mode = AiPromptBuilder.ParseModeMarker(request.SystemPrompt);
                var user = request.UserPrompt ?? string.Empty;
                var text = mode switch
                {
                    AiCopilotMode.Generate => Generate(user),
                    AiCopilotMode.Explain => Explain(ExtractDiagram(user)),
                    AiCopilotMode.Refactor => Refactor(ExtractDiagram(user), ExtractInstruction(user)),
                    AiCopilotMode.FixError => Fix(ExtractDiagram(user)),
                    _ => null,
                };
                if (text == null) return Fail(AiErrorKind.InvalidConfig, UnknownModeMessage, model);
                return new AiCompletionResponse(true, text, model, AiErrorKind.None, null, null) { FinishReason = "stop" };
            }
            catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException or InvalidOperationException or IndexOutOfRangeException)
            {
                return Fail(AiErrorKind.BadResponse, "The built-in rules couldn't process this diagram.", model);
            }
        }

        #region Modes

        private static string Generate(string userPrompt)
        {
            string? type = null;
            var prompt = userPrompt;
            var m = GeneratePrompt.Match(userPrompt);
            if (m.Success)
            {
                prompt = m.Groups["prompt"].Value;
                var typeText = m.Groups["type"].Value;
                if (!typeText.StartsWith("the most suitable", StringComparison.Ordinal))
                {
                    var space = typeText.IndexOf(' ');
                    type = space > 0 ? typeText.Substring(0, space) : typeText;
                }
            }
            var code = OfflineDiagramSketcher.Sketch(prompt, type);
            return Fence(code) + GeneratedNote + "\n";
        }

        private static string Fix(string source)
        {
            var analyzer = new MermaidSyntaxAnalyzer();
            var issues = analyzer.Analyze(source);
            var fixedSource = new MermaidSyntaxFixer().ApplyFixes(source, issues);
            var count = issues.Count(i => i.IsSelected);
            var note = count == 0
                ? "The built-in rules found nothing to fix."
                : $"Applied {count.ToString(CultureInfo.InvariantCulture)} built-in syntax fix{(count == 1 ? string.Empty : "es")} (dashes, arrows, quotes, line breaks, parentheses).";
            return Fence(fixedSource) + note + "\n";
        }

        /// <summary>Refactor by keyword rules; unknown instructions return the diagram unchanged.</summary>
        internal static string Refactor(string source, string instruction)
        {
            var preset = DetectPreset(instruction);
            string result;
            string summary;
            switch (preset)
            {
                case AiRefactorPreset.CleanLayout:
                    result = CleanLayout(source);
                    summary = "Cleaned up indentation, spacing and blank lines and applied the Balanced layout.";
                    break;
                case AiRefactorPreset.LeftToRight:
                    result = LeftToRight(source);
                    summary = "Changed the flowchart direction to left-to-right.";
                    break;
                case AiRefactorPreset.ReadableIds:
                    result = ReadableIds(source);
                    summary = "Renamed node ids after their labels.";
                    break;
                case AiRefactorPreset.GroupSubgraphs:
                    result = GroupSubgraphs(source);
                    summary = "Grouped nodes that share a label prefix into subgraphs.";
                    break;
                default:
                    result = source;
                    summary = "The built-in rules don't know this change.";
                    break;
            }
            return Fence(result) + "- " + summary + "\n";
        }

        /// <summary>Maps an instruction to a preset by keywords (Free when nothing matches).</summary>
        public static AiRefactorPreset DetectPreset(string? instruction)
        {
            var t = (instruction ?? string.Empty).ToLowerInvariant();
            if (t.Length == 0) return AiRefactorPreset.Free;
            if (t.Contains("improve readability") || t.Contains("clean up") || t.Contains("cleanup") || t.Contains("tidy")
                || t.Contains("clean layout")) return AiRefactorPreset.CleanLayout;
            if (t.Contains("left-to-right") || t.Contains("left to right") || HasWord(t, "lr")
                || t.Contains("horizontal")) return AiRefactorPreset.LeftToRight;
            if (t.Contains("readable id") || t.Contains("rename node id") || t.Contains("meaningful id") || t.Contains("ids from label")
                || t.Contains("ids derived from")) return AiRefactorPreset.ReadableIds;
            if (t.Contains("subgraph") || t.Contains("group")) return AiRefactorPreset.GroupSubgraphs;
            return AiRefactorPreset.Free;
        }

        private static bool HasWord(string text, string word)
        {
            var index = 0;
            while ((index = text.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
            {
                var before = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
                var end = index + word.Length;
                var after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
                if (before && after) return true;
                index = end;
            }
            return false;
        }

        /// <summary>Layout clean-up + the Balanced layout preset (flowcharts only; others just the clean-up).</summary>
        internal static string CleanLayout(string source)
        {
            var cleaned = MermaidLayoutCleanup.Normalize(source);
            var preset = MermaidLayoutPresetService.ApplyPreset(cleaned, false, 0, "balanced");
            return preset.Success ? preset.UpdatedSource : cleaned;
        }

        /// <summary>Rewrites a <c>flowchart TD|TB|BT|RL</c> (or bare) header to <c>LR</c>; other types are unchanged.</summary>
        internal static string LeftToRight(string source)
        {
            var lines = MarkdownFenceScanner.SplitLines(source);
            var blocks = MermaidElementLocator.EnumerateBlocks(source, false);
            if (blocks.Count == 0 || blocks[0].Type != "flowchart" || blocks[0].HeaderLine <= 0) return source;
            var index = blocks[0].HeaderLine - 1;
            var m = FlowchartHeader.Match(lines[index]);
            if (!m.Success) return source;
            lines[index] = m.Groups["lead"].Value + m.Groups["kw"].Value + " LR" + m.Groups["rest"].Value;
            return string.Join("\n", lines);
        }

        /// <summary>Renames labelled flowchart nodes to camelCase ids from their labels (collisions get a number; empty → <c>N1</c>…).</summary>
        internal static string ReadableIds(string source)
        {
            var lines = MarkdownFenceScanner.SplitLines(source);
            var blocks = MermaidElementLocator.EnumerateBlocks(source, false);
            if (blocks.Count == 0 || blocks[0].Type != "flowchart") return source;
            var model = FlowchartStatementParser.Parse(lines, blocks[0]);
            if (model == null) return source;

            var taken = new HashSet<string>(model.AllIds, StringComparer.OrdinalIgnoreCase);
            var renames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var id in model.NodeIds)
            {
                if (!model.IsNode(id) || !model.Declarations.TryGetValue(id, out var declaration) || string.IsNullOrWhiteSpace(declaration.Label)) continue;
                var candidate = IdFromLabel(declaration.Label);
                if (string.Equals(candidate, id, StringComparison.Ordinal)) continue;
                if (candidate.Length == 0)
                {
                    candidate = MermaidCanvasEditService.GenerateNodeId(taken);
                }
                else if (taken.Contains(candidate))
                {
                    var n = 2;
                    while (taken.Contains(candidate + n.ToString(CultureInfo.InvariantCulture))) n++;
                    candidate += n.ToString(CultureInfo.InvariantCulture);
                }
                taken.Add(candidate);
                renames[id] = candidate;
            }
            if (renames.Count == 0) return source;

            // Statement tokens (exact columns), right to left per line.
            var edits = new Dictionary<int, List<(int Start, int Length, string Text)>>();
            foreach (var statement in model.Statements)
            {
                foreach (var group in statement.Groups)
                {
                    foreach (var node in group)
                    {
                        if (!renames.TryGetValue(node.Id, out var renamed)) continue;
                        if (!edits.TryGetValue(statement.Line, out var list)) edits[statement.Line] = list = new List<(int, int, string)>();
                        list.Add((node.IdStart, node.Id.Length, renamed));
                    }
                }
            }
            foreach (var (line, list) in edits)
            {
                var text = lines[line - 1];
                foreach (var (start, length, replacement) in list.Distinct().OrderByDescending(e => e.Start))
                {
                    if (start < 0 || start + length > text.Length) continue;
                    text = text.Substring(0, start) + replacement + text.Substring(start + length);
                }
                lines[line - 1] = text;
            }

            // class / style / click lines name ids in their first argument.
            foreach (var flowLine in model.Lines)
            {
                if (flowLine.Kind != FlowchartLineKind.Directive) continue;
                var index = flowLine.Line - 1;
                var m = DirectiveIds.Match(lines[index]);
                if (!m.Success) continue;
                var ids = m.Groups["list"].Value.Split(',');
                var changed = false;
                for (var i = 0; i < ids.Length; i++)
                {
                    if (renames.TryGetValue(ids[i], out var renamed))
                    {
                        ids[i] = renamed;
                        changed = true;
                    }
                }
                if (changed) lines[index] = m.Groups["lead"].Value + string.Join(",", ids) + m.Groups["rest"].Value;
            }
            return string.Join("\n", lines);
        }

        /// <summary>camelCase ASCII letters/digits of <paramref name="label"/> (≤ 32 chars, starts with a letter); "" when nothing usable.</summary>
        public static string IdFromLabel(string? label)
        {
            var words = new List<string>();
            var current = new StringBuilder();
            foreach (var ch in label ?? string.Empty)
            {
                if (ch < 128 && char.IsLetterOrDigit(ch))
                {
                    current.Append(ch);
                    continue;
                }
                if (current.Length > 0) words.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) words.Add(current.ToString());
            var builder = new StringBuilder();
            foreach (var word in words)
            {
                if (builder.Length == 0)
                {
                    builder.Append(word.ToLowerInvariant());
                }
                else
                {
                    builder.Append(char.ToUpperInvariant(word[0])).Append(word.Substring(1).ToLowerInvariant());
                }
            }
            var id = builder.ToString();
            while (id.Length > 0 && !char.IsLetter(id[0])) id = id.Substring(1);
            if (id.Length > 32) id = id.Substring(0, 32);
            if (id.Length > 0 && ReservedIds.Contains(id)) id += "Node";
            return id;
        }

        /// <summary>
        /// Appends one subgraph per group of ≥ 2 labelled nodes that share their first label word (the
        /// subgraph title is the group's longest common word prefix). Only for flowcharts without subgraphs.
        /// </summary>
        internal static string GroupSubgraphs(string source)
        {
            var lines = MarkdownFenceScanner.SplitLines(source);
            var blocks = MermaidElementLocator.EnumerateBlocks(source, false);
            if (blocks.Count == 0 || blocks[0].Type != "flowchart") return source;
            var model = FlowchartStatementParser.Parse(lines, blocks[0]);
            if (model == null || model.SubgraphIds.Count > 0) return source;

            var groups = new Dictionary<string, List<(string Id, string[] Words)>>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var id in model.NodeIds)
            {
                if (!model.IsNode(id) || !model.Declarations.TryGetValue(id, out var declaration) || string.IsNullOrWhiteSpace(declaration.Label)) continue;
                var words = declaration.Label.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length < 2) continue;
                var key = words[0];
                if (!groups.TryGetValue(key, out var list))
                {
                    groups[key] = list = new List<(string, string[])>();
                    order.Add(key);
                }
                list.Add((id, words));
            }

            var taken = new HashSet<string>(model.AllIds, StringComparer.OrdinalIgnoreCase);
            var builder = new StringBuilder();
            foreach (var key in order)
            {
                var members = groups[key];
                if (members.Count < 2) continue;
                var prefixLength = members.Min(m => m.Words.Length - 1);
                var common = 0;
                while (common < prefixLength && members.All(m => string.Equals(m.Words[common], members[0].Words[common], StringComparison.OrdinalIgnoreCase))) common++;
                var title = string.Join(" ", members[0].Words.Take(System.Math.Max(1, common)));
                var baseId = "grp" + char.ToUpperInvariant(IdFromLabel(title).FirstOrDefault('x')) + new string(IdFromLabel(title).Skip(1).ToArray());
                var groupId = baseId;
                for (var n = 2; taken.Contains(groupId); n++) groupId = baseId + n.ToString(CultureInfo.InvariantCulture);
                taken.Add(groupId);

                builder.Append("\n    subgraph ").Append(groupId).Append("[\"").Append(title.Replace("\"", "#quot;", StringComparison.Ordinal)).Append("\"]");
                foreach (var (id, _) in members) builder.Append("\n        ").Append(id);
                builder.Append("\n    end");
            }
            if (builder.Length == 0) return source;
            return string.Join("\n", lines).TrimEnd('\n') + builder;
        }

        /// <summary>Markdown explanation from the statement parsers (exact section shape of <see cref="AiExplanationParser"/>).</summary>
        internal static string Explain(string source)
        {
            var lines = MarkdownFenceScanner.SplitLines(source);
            var blocks = MermaidElementLocator.EnumerateBlocks(source, false);
            var type = blocks.Count > 0 ? blocks[0].Type : "unknown";
            var components = new List<string>();
            var relationships = new List<string>();
            string overview;
            var notes = new List<string> { "Generated offline from the diagram structure; no AI model was used." };
            const int maxItems = 20;

            switch (type)
            {
                case "flowchart" when FlowchartStatementParser.Parse(lines, blocks[0]) is { } flow:
                {
                    var nodes = flow.NodeIds.Where(flow.IsNode).ToList();
                    var inDegree = nodes.ToDictionary(n => n, _ => 0, StringComparer.Ordinal);
                    foreach (var edge in flow.Edges)
                    {
                        if (inDegree.ContainsKey(edge.To)) inDegree[edge.To]++;
                    }
                    var entries = nodes.Where(n => inDegree[n] == 0).ToList();
                    overview = $"This flowchart has {Count(nodes.Count, "node")}, {Count(flow.Edges.Count, "edge")} and {Count(flow.SubgraphIds.Count, "subgraph")}.";
                    if (entries.Count > 0) overview += " It starts at " + string.Join(", ", entries.Take(5).Select(n => Name(flow, n))) + ".";
                    foreach (var node in nodes.Take(maxItems)) components.Add($"**{Name(flow, node)}** — node `{node}`");
                    foreach (var subgraph in flow.SubgraphIds.OrderBy(s => s, StringComparer.Ordinal).Take(maxItems)) components.Add($"**{subgraph}** — subgraph");
                    foreach (var edge in flow.Edges.Take(maxItems))
                    {
                        relationships.Add(edge.Label is { Length: > 0 } label
                            ? $"{Name(flow, edge.From)} → {Name(flow, edge.To)} ({label})"
                            : $"{Name(flow, edge.From)} → {Name(flow, edge.To)}");
                    }
                    break;
                }
                case "sequence" when SequenceStatementParser.Parse(lines, blocks[0]) is { } seq:
                    overview = $"This sequence diagram has {Count(seq.ParticipantIds.Count, "participant")} and {Count(seq.Messages.Count, "message")}.";
                    foreach (var p in seq.ParticipantIds.Take(maxItems))
                    {
                        var alias = seq.Declarations.FirstOrDefault(d => d.Id == p)?.Alias;
                        components.Add(alias is { Length: > 0 } ? $"**{alias}** — participant `{p}`" : $"**{p}** — participant");
                    }
                    foreach (var message in seq.Messages.Take(maxItems))
                    {
                        relationships.Add(message.Label.Length > 0 ? $"{message.From} → {message.To}: {message.Label}" : $"{message.From} → {message.To}");
                    }
                    break;
                case "er" when ErStatementParser.Parse(lines, blocks[0]) is { } er:
                    overview = $"This ER diagram has {Count(er.Entities.Count, "entity", "entities")} and {Count(er.Relationships.Count, "relationship")}.";
                    foreach (var entity in er.Entities.Take(maxItems)) components.Add($"**{entity.Name}** — entity with {Count(entity.Attributes.Count(), "attribute")}");
                    foreach (var rel in er.Relationships.Take(maxItems))
                    {
                        relationships.Add(rel.Label.Length > 0 ? $"{rel.Left} — {rel.Right}: {rel.Label}" : $"{rel.Left} — {rel.Right}");
                    }
                    break;
                case "class" when ClassStatementParser.Parse(lines, blocks[0]) is { } cls:
                    overview = $"This class diagram has {Count(cls.Classes.Count, "class", "classes")} and {Count(cls.Relationships.Count, "relationship")}.";
                    foreach (var c in cls.Classes.Take(maxItems)) components.Add($"**{c.Name}** — class with {Count(c.Members.Count, "member")}");
                    foreach (var rel in cls.Relationships.Take(maxItems))
                    {
                        relationships.Add(rel.Label is { Length: > 0 } label ? $"{rel.Left} {rel.Arrow} {rel.Right}: {label}" : $"{rel.Left} {rel.Arrow} {rel.Right}");
                    }
                    break;
                case "state" when StateStatementParser.Parse(lines, blocks[0]) is { } state:
                {
                    var states = state.States.Where(s => !s.IsPseudo).ToList();
                    overview = $"This state diagram has {Count(states.Count, "state")} and {Count(state.Transitions.Count, "transition")}.";
                    foreach (var s in states.Take(maxItems)) components.Add($"**{s.Label}** — state `{s.Id}`");
                    foreach (var t in state.Transitions.Take(maxItems))
                    {
                        relationships.Add(t.Label is { Length: > 0 } label ? $"{t.From} → {t.To}: {label}" : $"{t.From} → {t.To}");
                    }
                    break;
                }
                default:
                {
                    var significant = lines.Count(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("%%", StringComparison.Ordinal));
                    var keyword = FirstKeyword(lines);
                    overview = $"This is a {keyword} diagram with {Count(System.Math.Max(0, significant - 1), "statement")}.";
                    notes.Add("Detailed offline explanations cover flowchart, sequence, class, state and ER diagrams.");
                    break;
                }
            }

            var builder = new StringBuilder();
            builder.Append("## Overview\n").Append(overview).Append("\n\n## Key components\n");
            if (components.Count == 0) builder.Append("- (none found)\n");
            foreach (var c in components) builder.Append("- ").Append(c).Append('\n');
            builder.Append("\n## Flow & relationships\n");
            if (relationships.Count == 0) builder.Append("- (none found)\n");
            foreach (var r in relationships) builder.Append("- ").Append(r).Append('\n');
            builder.Append("\n## Notes\n").Append(string.Join(" ", notes)).Append('\n');
            return builder.ToString();
        }

        #endregion

        #region Helpers

        /// <summary>The diagram between the first <c>&lt;diagram&gt;</c> line and the last <c>&lt;/diagram&gt;</c>.</summary>
        internal static string ExtractDiagram(string userPrompt)
        {
            var open = userPrompt.IndexOf(AiPromptBuilder.DiagramOpenTag, StringComparison.Ordinal);
            var close = userPrompt.LastIndexOf(AiPromptBuilder.DiagramCloseTag, StringComparison.Ordinal);
            if (open < 0 || close < open) return string.Empty;
            var start = open + AiPromptBuilder.DiagramOpenTag.Length;
            if (start < userPrompt.Length && userPrompt[start] == '\n') start++;
            var end = close;
            if (end > start && userPrompt[end - 1] == '\n') end--;
            return end > start ? userPrompt.Substring(start, end - start) : string.Empty;
        }

        /// <summary>The instruction of a Refactor user prompt ("Apply this change: … . Keep every node id …").</summary>
        internal static string ExtractInstruction(string userPrompt)
        {
            const string lead = "Apply this change: ";
            const string tail = ". Keep every node id that still exists";
            var start = userPrompt.IndexOf(lead, StringComparison.Ordinal);
            if (start < 0) return string.Empty;
            start += lead.Length;
            var end = userPrompt.IndexOf(tail, start, StringComparison.Ordinal);
            return end < 0 ? userPrompt.Substring(start) : userPrompt.Substring(start, end - start);
        }

        private static string Fence(string code) => "```mermaid\n" + (code ?? string.Empty).TrimEnd('\n') + "\n```\n";

        private static string Name(FlowchartModel model, string id) =>
            model.Declarations.TryGetValue(id, out var d) && !string.IsNullOrWhiteSpace(d.Label) ? d.Label!.Trim() : id;

        private static string Count(int n, string singular, string? plural = null) =>
            n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? singular : plural ?? singular + "s");

        private static string FirstKeyword(string[] lines)
        {
            foreach (var line in lines)
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith("%%", StringComparison.Ordinal) || t == "---" || t.Contains(':', StringComparison.Ordinal) && !t.Contains(' ', StringComparison.Ordinal)) continue;
                var space = t.IndexOfAny(new[] { ' ', '\t', ';' });
                return space > 0 ? t.Substring(0, space) : t;
            }
            return "Mermaid";
        }

        private AiCompletionResponse Fail(AiErrorKind kind, string message, string model) =>
            new(false, string.Empty, model, kind, message, null);

        private static AiCompletionResponse Cancelled(string model) =>
            new(false, string.Empty, model, AiErrorKind.Cancelled, "The request was cancelled.", null);

        #endregion
    }
}
