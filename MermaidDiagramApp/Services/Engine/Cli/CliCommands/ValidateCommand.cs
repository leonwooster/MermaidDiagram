using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// <c>validate</c>: static checks without a browser (spec §6.3, VAL001–VAL011); with <c>--renderer</c> every
    /// diagram also goes through <c>mermaid.parse</c> in the headless browser (VAL012).
    /// </summary>
    public static class ValidateCommand
    {
        private static readonly Regex LinePrefix = new(@"^Line (?<n>\d+):\s*", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        /// <summary>Mermaid 11–13 diagram keywords beyond the ones <see cref="MermaidElementLocator"/> names.</summary>
        private static readonly HashSet<string> ExtraKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "info", "zenuml", "treemap", "treemap-beta", "sankey-beta", "xychart-beta", "block-beta", "packet-beta", "packet",
            "architecture-beta", "kanban", "radar-beta", "venn-beta", "ishikawa-beta", "C4Context", "C4Container", "C4Component",
            "C4Dynamic", "C4Deployment", "requirementDiagram", "gitGraph", "journey", "timeline", "mindmap", "quadrantChart"
        };

        /// <summary>Static findings of one document (paths in the findings are <paramref name="displayPath"/>).</summary>
        public static IReadOnlyList<CliFinding> ValidateText(string displayPath, string text, bool isMarkdown)
        {
            var findings = new List<CliFinding>();
            var lines = MarkdownFenceScanner.SplitLines(text);

            void Add(string ruleId, int line, string message, int? diagram = null) =>
                findings.Add(new CliFinding(ruleId, CliRules.NameOf(ruleId), LintSeverity.Error, message, displayPath, System.Math.Max(1, line), 1, diagram,
                    Array.Empty<string>(), CliRules.Fingerprint(ruleId, displayPath, diagram?.ToString() ?? "", message)));

            if (isMarkdown)
            {
                foreach (var fence in MarkdownFenceScanner.Scan(lines))
                {
                    if (fence.IsMermaid && !fence.IsClosed) Add("VAL001", fence.OpenLine, "The mermaid fence is never closed.");
                }
            }

            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            if (!isMarkdown && blocks.Count == 0)
            {
                Add("VAL002", 1, "The file has no diagram.", 1);
                return findings;
            }

            // %% @id / front matter id: one shared scanner with the workspace graph (DiagramIdIndex)
            var declarations = DiagramIdIndex.ScanDeclarations(text, isMarkdown);
            foreach (var d in declarations.Where(d => !d.IsValid))
                Add("VAL010", d.Line, $"Invalid diagram id '{Shorten(d.Id)}' (use a letter, then letters, digits, '.', '_' or '-'; at most 64 characters).", d.DiagramIndex);
            foreach (var group in DiagramIdIndex.FindDuplicates(declarations))
            {
                var first = group[0];
                foreach (var d in group.Where(d => d.DiagramIndex != first.DiagramIndex))
                    Add("VAL011", d.Line, $"Diagram id '{d.Id}' is already used by diagram {first.DiagramIndex}.", d.DiagramIndex);
            }

            foreach (var block in blocks)
            {
                var number = block.Index + 1;
                var blockLine = block.FenceLine > 0 ? block.FenceLine : System.Math.Max(1, block.ContentStartLine);
                var content = Slice(lines, block.ContentStartLine, block.ContentEndLine);
                CheckFrontMatter(lines, block, number, Add);

                if (block.HeaderLine == 0)
                {
                    Add("VAL002", blockLine, $"Diagram {number} is empty.", number);
                    continue;
                }

                var header = lines[block.HeaderLine - 1].Trim();
                var keyword = Regex.Match(header, @"^[A-Za-z0-9\-]+").Value;
                if (block.Type == MermaidDiagramIndexService.UnknownType && !ExtraKeywords.Contains(keyword))
                {
                    Add("VAL003", block.HeaderLine, $"Unknown diagram type '{Shorten(keyword.Length > 0 ? keyword : header)}'.", number);
                    continue;
                }

                if (content.Count(s => !string.IsNullOrWhiteSpace(s) && !s.TrimStart().StartsWith("%%", StringComparison.Ordinal)) <= 1 && block.Type is "flowchart" or "sequence" or "class" or "state" or "er")
                {
                    Add("VAL002", block.HeaderLine, $"Diagram {number} has a header but no content.", number);
                }

                CheckStructure(lines, block, number, Add);
                CheckWalkthrough(text, isMarkdown, block, number, Add);
            }

            return findings;
        }

        private static void CheckStructure(string[] lines, DiagramBlock block, int number, Action<string, int, string, int?> add)
        {
            try
            {
                switch (block.Type)
                {
                    case "flowchart":
                        var flow = FlowchartStatementParser.Parse(lines, block);
                        if (flow != null)
                        {
                            foreach (var span in FlowchartSubgraphIndex.Build(flow, lines).Subgraphs.Where(s => !s.IsClosed))
                                add("VAL004", span.StartLine, $"Subgraph '{Shorten(span.Title.Length > 0 ? span.Title : span.Id)}' has no 'end'.", number);
                        }

                        break;
                    case "sequence":
                        var seq = SequenceStatementParser.Parse(lines, block);
                        if (seq is { OpenDepth: > 0 })
                            add("VAL005", block.HeaderLine, $"{seq.OpenDepth} sequence block(s) are never closed with 'end'.", number);
                        break;
                    case "class":
                        var cls = ClassStatementParser.Parse(lines, block);
                        if (cls is { HasOpenBlock: true }) add("VAL006", block.HeaderLine, "A class or namespace block is never closed with '}'.", number);
                        break;
                    case "state":
                        var state = StateStatementParser.Parse(lines, block);
                        if (state != null)
                        {
                            foreach (var warning in state.Warnings)
                            {
                                var (line, message) = SplitLinePrefix(warning, 0, block.HeaderLine);
                                add("VAL007", line, message, number);
                            }
                        }

                        break;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Parsers are exception-free by design; never let one crash the CLI
                System.Diagnostics.Debug.WriteLine("validate: parser failed: " + ex.GetType().Name);
            }
        }

        private static void CheckWalkthrough(string text, bool isMarkdown, DiagramBlock block, int number, Action<string, int, string, int?> add)
        {
            var source = WalkthroughDirectiveParser.ExtractDiagramSource(text, isMarkdown, block.Index, out var firstLine);
            if (source == null || !WalkthroughDirectiveParser.HasDirectives(source)) return;
            var doc = WalkthroughDirectiveParser.Parse(source, block.Index);
            foreach (var warning in doc.Warnings)
            {
                var (line, message) = SplitLinePrefix(warning, firstLine - 1, block.HeaderLine);
                add("VAL009", line, message, number);
            }
        }

        private static void CheckFrontMatter(string[] lines, DiagramBlock block, int number, Action<string, int, string, int?> add)
        {
            var first = block.ContentStartLine;
            while (first <= block.ContentEndLine && first <= lines.Length && string.IsNullOrWhiteSpace(lines[first - 1])) first++;
            if (first > block.ContentEndLine || first > lines.Length || lines[first - 1].Trim() != "---") return;
            var close = first + 1;
            while (close <= block.ContentEndLine && lines[close - 1].Trim() != "---") close++;
            if (close > block.ContentEndLine)
            {
                add("VAL008", first, "The front matter block is never closed with '---'.", number);
                return;
            }

            var yaml = string.Join("\n", Slice(lines, first + 1, close - 1));
            if (yaml.Trim().Length == 0) return;
            MiniYamlReader.Read(yaml, out var warnings);
            if (warnings.Count > 0) add("VAL008", first, "Front matter: " + Shorten(warnings[0], 200), number);
        }

        private static (int Line, string Message) SplitLinePrefix(string warning, int lineOffset, int fallbackLine)
        {
            var m = LinePrefix.Match(warning);
            if (m.Success && int.TryParse(m.Groups["n"].Value, out var n)) return (n + lineOffset, warning.Substring(m.Length));
            return (fallbackLine, warning);
        }

        private static IReadOnlyList<string> Slice(string[] lines, int from, int to)
        {
            var list = new List<string>();
            for (var l = System.Math.Max(1, from); l <= to && l <= lines.Length; l++) list.Add(lines[l - 1]);
            return list;
        }

        private static string Shorten(string s, int max = 60) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";

        public static async Task<int> RunAsync(CliCommandContext ctx)
        {
            var o = ctx.Options;
            var inputs = await ctx.ResolveInputsAsync(o.Positionals).ConfigureAwait(false);
            var configs = new CliLintConfigResolver(ctx.Fs, o.Config, ctx.Environment.CurrentDirectory);
            var findings = new List<CliFinding>();
            var texts = new List<(CliInputFile File, string Text)>();
            foreach (var file in inputs)
            {
                ctx.CancellationToken.ThrowIfCancellationRequested();
                var text = ctx.ReadInput(file.FullPath);
                texts.Add((file, text));
                findings.AddRange(ValidateText(file.DisplayPath, text, file.IsMarkdown));
            }

            if (o.RendererSpecified && o.Renderer != CliRendererKind.None)
            {
                var renderer = CliRendering.CreateRenderer(ctx) ?? throw new CliUsageException("No headless Chrome/Edge found for --renderer (use --browser <path> or MERMAID_CLI_BROWSER).");
                findings.AddRange(await ParseWithBrowserAsync(ctx, renderer, texts).ConfigureAwait(false));
            }

            // fail-on: --fail-on, else the config of the first input, else error
            LintSeverity? threshold = LintSeverity.Error;
            if (o.FailOn != null) CliRules.TryParseFailOn(o.FailOn, out threshold);
            else if (inputs.Count > 0) threshold = configs.For(inputs[0].FullPath, inputs[0].ScanRoot).Config.FailOn;

            var report = CliReportWriter.Render(ctx, "validate", findings, null, inputs.Count, CliRules.Validation);
            ctx.WriteReport(report);
            return CliReportWriter.ExitCodeFor(findings, threshold);
        }

        private static async Task<IReadOnlyList<CliFinding>> ParseWithBrowserAsync(CliCommandContext ctx, HeadlessBrowserRenderer renderer, IReadOnlyList<(CliInputFile File, string Text)> texts)
        {
            var jobs = new List<(CliInputFile File, DiagramBlock Block, string Code)>();
            foreach (var (file, text) in texts)
            {
                var lines = MarkdownFenceScanner.SplitLines(text);
                foreach (var block in MermaidElementLocator.EnumerateBlocks(text, file.IsMarkdown))
                {
                    jobs.Add((file, block, string.Join("\n", Slice(lines, block.ContentStartLine, block.ContentEndLine))));
                }
            }

            var results = await renderer.RunBatchAsync(jobs.Select(j => j.Code).ToList(), "default", parseOnly: true, ctx.CancellationToken).ConfigureAwait(false);
            var findings = new List<CliFinding>();
            foreach (var r in results.Where(r => r.Error != null && r.Index >= 0 && r.Index < jobs.Count))
            {
                var job = jobs[r.Index];
                var line = job.Block.HeaderLine > 0 ? job.Block.HeaderLine : job.Block.ContentStartLine;
                var m = Regex.Match(r.Error!, @"(?i)\bline\s+(\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out var rel)) line = job.Block.ContentStartLine + rel - 1;
                var message = Shorten(r.Error!.Replace('\n', ' ').Trim(), 300);
                findings.Add(new CliFinding("VAL012", CliRules.NameOf("VAL012"), LintSeverity.Error, message, job.File.DisplayPath, line, 1, job.Block.Index + 1,
                    Array.Empty<string>(), CliRules.Fingerprint("VAL012", job.File.DisplayPath, (job.Block.Index + 1).ToString(), message)));
            }

            return findings;
        }
    }
}
