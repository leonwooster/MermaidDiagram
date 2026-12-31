using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Mermaid code pulled out of an AI response. <paramref name="Prose"/> is the text outside the
    /// chosen block (fences removed, ≤ 1,500 characters); <paramref name="Truncated"/> is set for an
    /// unclosed fence.
    /// </summary>
    public sealed record MermaidExtraction(bool Success, string Code, string Prose, bool Truncated, IReadOnlyList<string> Warnings)
    {
        public static MermaidExtraction Empty { get; } = new(false, string.Empty, string.Empty, false, Array.Empty<string>());
    }

    /// <summary>
    /// Extracts the Mermaid diagram from an AI response (spec §3.1.5): reasoning blocks removed, the
    /// first <c>mermaid</c> fence preferred, then a fence starting with a diagram keyword, then an
    /// unfenced diagram with trailing prose trimmed. Pure; never throws.
    /// </summary>
    public static class MermaidResponseExtractor
    {
        public const int MaxProseChars = 1500;

        /// <summary>Diagram header keywords (the <see cref="MermaidElementLocator"/> list plus the -beta and C4 names).</summary>
        public static IReadOnlyList<string> DiagramKeywords { get; } = new[]
        {
            "flowchart-elk", "flowchart", "graph", "sequenceDiagram", "classDiagram-v2", "classDiagram",
            "stateDiagram-v2", "stateDiagram", "erDiagram", "gantt", "pie", "mindmap", "journey", "gitGraph",
            "timeline", "quadrantChart", "requirementDiagram", "C4Context", "C4Container", "C4Component",
            "C4Dynamic", "C4Deployment", "sankey-beta", "sankey", "xychart-beta", "xychart", "block-beta", "block",
            "packet-beta", "packet", "architecture-beta", "architecture", "kanban", "radar-beta", "treemap-beta",
        };

        /// <summary>Statement keywords that make a line "look like Mermaid" in an unfenced response.</summary>
        private static readonly HashSet<string> StatementKeywords = new(StringComparer.Ordinal)
        {
            "end", "subgraph", "participant", "actor", "class", "section", "title", "state", "note", "Note", "loop", "alt",
            "else", "opt", "par", "and", "critical", "break", "rect", "autonumber", "activate", "deactivate", "direction",
            "style", "classDef", "linkStyle", "click", "dateFormat", "axisFormat", "excludes", "todayMarker", "commit",
            "branch", "checkout", "merge", "accTitle", "accDescr", "service", "group", "junction", "columns",
            "x-axis", "y-axis", "quadrant-1", "quadrant-2", "quadrant-3", "quadrant-4", "line", "bar", "box", "link",
            "links", "properties", "callback", "showData", "root", "create", "destroy",
        };

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private static readonly Regex ClosedThink = new(@"<(think|thinking)\b[^>]*>.*?</\1\s*>", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout);
        private static readonly Regex OpenThink = new(@"^\s*<(think|thinking)\b[^>]*>", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);
        private static readonly Regex StrayCloseThink = new(@"</(think|thinking)\s*>", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

        private static readonly Regex KeywordLine = new(
            @"^(?:" + string.Join("|", DiagramKeywords.Select(Regex.Escape)) + @")(?=$|[\s;:{])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        private static readonly Regex ProseLine = new(@"^[A-Z][a-z']*\s.*\.$", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        /// <summary>Extracts the diagram from <paramref name="response"/>. Never throws.</summary>
        public static MermaidExtraction Extract(string? response)
        {
            try
            {
                return ExtractCore(response);
            }
            catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException or InvalidOperationException)
            {
                System.Diagnostics.Debug.WriteLine($"Mermaid extraction failed ({ex.GetType().Name}).");
                return MermaidExtraction.Empty;
            }
        }

        /// <summary>True when the trimmed line starts with a diagram header keyword.</summary>
        public static bool StartsWithDiagramKeyword(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;
            try
            {
                return KeywordLine.IsMatch(line.Trim());
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        /// <summary>CRLF/CR → LF, then <c>&lt;think&gt;</c>/<c>&lt;thinking&gt;</c> reasoning blocks removed (also an unclosed leading one, or a stray leading close tag).</summary>
        public static string RemoveReasoning(string? text)
        {
            var normalized = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            try
            {
                normalized = ClosedThink.Replace(normalized, string.Empty);
                if (OpenThink.IsMatch(normalized)) return string.Empty; // unclosed leading reasoning: nothing usable follows
                var stray = StrayCloseThink.Match(normalized);
                if (stray.Success) normalized = normalized.Substring(stray.Index + stray.Length);
            }
            catch (RegexMatchTimeoutException)
            {
                // keep the normalized text
            }
            return normalized;
        }

        private static MermaidExtraction ExtractCore(string? response)
        {
            var text = RemoveReasoning(response);
            if (string.IsNullOrWhiteSpace(text)) return MermaidExtraction.Empty;

            var lines = text.Split('\n');
            var warnings = new List<string>();
            var blocks = MarkdownFenceScanner.Scan(lines);

            var mermaidBlocks = blocks.Where(b => b.IsMermaid).ToList();
            var chosen = mermaidBlocks.FirstOrDefault() ?? blocks.FirstOrDefault(b => StartsWithDiagramKeyword(FirstSignificantLine(b.ContentLines)));
            if (mermaidBlocks.Count > 1)
            {
                warnings.Add($"The response had {mermaidBlocks.Count} diagrams; using the first");
            }

            int start, end; // 0-based inclusive range of the code lines
            int outsideStart, outsideEnd; // 0-based inclusive range of the chosen block, fences included
            IReadOnlyList<string> codeLines;
            var truncated = false;
            if (chosen != null)
            {
                codeLines = chosen.ContentLines;
                truncated = !chosen.IsClosed;
                outsideStart = chosen.OpenLine - 1;
                outsideEnd = chosen.EndLine - 1;
            }
            else
            {
                if (!TryFindUnfenced(lines, out start, out end)) return new MermaidExtraction(false, string.Empty, BuildProse(lines, -1, -1, blocks), false, warnings);
                codeLines = lines.Skip(start).Take(end - start + 1).ToList();
                outsideStart = start;
                outsideEnd = end;
            }

            var code = CleanCode(codeLines);
            var prose = BuildProse(lines, outsideStart, outsideEnd, blocks);
            return new MermaidExtraction(code.Length > 0, code, prose, truncated, warnings);
        }

        private static string? FirstSignificantLine(IReadOnlyList<string> lines)
        {
            var inFrontMatter = false;
            var first = true;
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                if (trimmed == "---")
                {
                    if (first || inFrontMatter)
                    {
                        inFrontMatter = !inFrontMatter;
                        first = false;
                        continue;
                    }
                }
                first = false;
                if (inFrontMatter || trimmed.StartsWith("%%", StringComparison.Ordinal)) continue;
                if (trimmed.Equals("mermaid", StringComparison.OrdinalIgnoreCase)) continue;
                return trimmed;
            }
            return null;
        }

        /// <summary>First keyword line (with an init directive / front matter directly above it) to the last Mermaid-looking line.</summary>
        private static bool TryFindUnfenced(string[] lines, out int start, out int end)
        {
            start = end = -1;
            var header = Array.FindIndex(lines, l => StartsWithDiagramKeyword(l));
            if (header < 0) return false;

            start = header;
            var i = header - 1;
            while (i >= 0)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.StartsWith("%%", StringComparison.Ordinal) || (trimmed.EndsWith("}%%", StringComparison.Ordinal) && HasInitAbove(lines, i)))
                {
                    start = i;
                    i--;
                    continue;
                }
                if (trimmed == "---")
                {
                    var open = i - 1;
                    while (open >= 0 && lines[open].Trim() != "---") open--;
                    if (open >= 0)
                    {
                        start = open;
                        i = open - 1;
                        continue;
                    }
                }
                break;
            }

            end = header;
            for (var k = lines.Length - 1; k > header; k--)
            {
                if (LooksLikeMermaid(lines[k]))
                {
                    end = k;
                    break;
                }
            }

            // A trailing run of ≥ 2 capitalized sentences is prose even when it contains ':' or '('.
            var cut = end;
            var proseCount = 0;
            while (cut > header && (string.IsNullOrWhiteSpace(lines[cut]) || IsProseSentence(lines[cut])))
            {
                if (!string.IsNullOrWhiteSpace(lines[cut])) proseCount++;
                cut--;
            }
            if (proseCount >= 2) end = cut;
            return true;
        }

        private static bool HasInitAbove(string[] lines, int index)
        {
            for (var k = index; k >= 0; k--)
            {
                if (lines[k].TrimStart().StartsWith("%%{", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static bool IsProseSentence(string line)
        {
            if (line.Length == 0 || char.IsWhiteSpace(line[0])) return false;
            var trimmed = line.TrimEnd();
            try
            {
                if (!ProseLine.IsMatch(trimmed)) return false;
                if (trimmed.Contains("->", StringComparison.Ordinal) || trimmed.Contains("--", StringComparison.Ordinal) || trimmed.Contains('|')) return false;
                var word = trimmed.Substring(0, trimmed.IndexOf(' '));
                if (word == "Note")
                {
                    // a sequence note is "Note left of|right of|over X: text"
                    var rest = trimmed.Substring(5).TrimStart();
                    return !(rest.StartsWith("left of", StringComparison.Ordinal) || rest.StartsWith("right of", StringComparison.Ordinal) || rest.StartsWith("over", StringComparison.Ordinal));
                }
                return !StatementKeywords.Contains(word);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        /// <summary>Indented, or contains Mermaid punctuation, or starts with a statement/diagram keyword.</summary>
        internal static bool LooksLikeMermaid(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;
            if (char.IsWhiteSpace(line[0])) return true;
            if (line.Contains("-->", StringComparison.Ordinal) || line.Contains("---", StringComparison.Ordinal)
                || line.IndexOfAny(new[] { ':', '[', '(', '{', '}' }) >= 0 || line.Contains("%%", StringComparison.Ordinal))
            {
                return true;
            }
            var trimmed = line.Trim();
            var word = new string(trimmed.TakeWhile(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
            return StatementKeywords.Contains(word) || StartsWithDiagramKeyword(trimmed);
        }

        private static string CleanCode(IReadOnlyList<string> codeLines)
        {
            var lines = codeLines.Select(l => l.TrimEnd()).ToList();
            var firstContent = lines.FindIndex(l => l.Length > 0);
            if (firstContent >= 0 && lines[firstContent].Trim().Equals("mermaid", StringComparison.OrdinalIgnoreCase))
            {
                lines.RemoveAt(firstContent);
            }
            while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
            while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return string.Join("\n", lines);
        }

        /// <summary>The text outside [<paramref name="skipStart"/>, <paramref name="skipEnd"/>] with other fenced blocks removed, trimmed and capped.</summary>
        private static string BuildProse(string[] lines, int skipStart, int skipEnd, IReadOnlyList<FencedBlock> blocks)
        {
            var skip = new bool[lines.Length];
            if (skipStart >= 0)
            {
                for (var i = skipStart; i <= skipEnd && i < lines.Length; i++) skip[i] = true;
            }
            foreach (var block in blocks)
            {
                for (var i = block.OpenLine - 1; i <= block.EndLine - 1 && i < lines.Length; i++) skip[i] = true;
            }

            var builder = new StringBuilder();
            var blankRun = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                if (skip[i]) continue;
                var line = lines[i].TrimEnd();
                if (line.Length == 0)
                {
                    blankRun++;
                    if (blankRun > 1) continue;
                }
                else
                {
                    blankRun = 0;
                }
                builder.Append(line).Append('\n');
            }

            var prose = builder.ToString().Trim();
            if (prose.Length > MaxProseChars) prose = prose.Substring(0, MaxProseChars - 1).TrimEnd() + "…";
            return prose;
        }
    }
}
