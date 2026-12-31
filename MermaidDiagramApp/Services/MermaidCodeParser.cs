using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Parses Mermaid code to extract element definitions and their line numbers
    /// </summary>
    public class MermaidCodeParser
    {
        private static readonly Regex HeadingRegex = new(@"^(#{1,6})\s+(.+)$", RegexOptions.Compiled);
        private static readonly Regex ListMarkerRegex = new(@"^(?:[\*\-\+]|\d+\.)\s+", RegexOptions.Compiled);
        private static readonly Regex ListItemRegex = new(@"^(?:[\*\-\+]|\d+\.)\s+(.+)$", RegexOptions.Compiled);
        private static readonly Regex SubgraphRegex = new(@"subgraph\s+(\w+)(?:\s*\[(.+?)\])?", RegexOptions.Compiled);
        private static readonly Regex NodeRegex = new(@"(\w+)[\[\(\{]([^\]\)\}]+)[\]\)\}]", RegexOptions.Compiled);

        public class MermaidElement
        {
            public string Id { get; set; } = string.Empty;
            public int LineNumber { get; set; }
            public string Type { get; set; } = string.Empty;
            public string Label { get; set; } = string.Empty;
        }

        public List<MermaidElement> ParseCode(string code, bool isMarkdown = false)
        {
            var elements = new List<MermaidElement>();
            if (string.IsNullOrEmpty(code))
                return elements;

            // Check if this is a Markdown file
            var mermaidBlocks = ExtractMermaidBlocks(code);
            
            if (mermaidBlocks.Count > 0 || isMarkdown)
            {
                // Parse Markdown structure for scroll sync
                var markdownElements = ParseMarkdownStructure(code);
                elements.AddRange(markdownElements);
                
                // Also parse Mermaid blocks if present
                foreach (var block in mermaidBlocks)
                {
                    var blockElements = ParseMermaidCode(block.Code, block.StartLine);
                    elements.AddRange(blockElements);
                }
            }
            else
            {
                // Parse as pure Mermaid code
                var pureElements = ParseMermaidCode(code, 0);
                elements.AddRange(pureElements);
            }

            return elements;
        }

        private List<MermaidElement> ParseMarkdownStructure(string markdown)
        {
            var elements = new List<MermaidElement>();
            if (string.IsNullOrEmpty(markdown))
                return elements;

            var lines = markdown.Split('\n');
            bool inCodeBlock = false;
            
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                int lineNumber = i + 1; // 1-based line numbers

                // Skip empty lines
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var trimmedLine = line.TrimStart();
                
                // Detect code block boundaries
                if (trimmedLine.StartsWith("```"))
                {
                    inCodeBlock = !inCodeBlock;
                    // Don't parse the ``` line itself or content inside code blocks
                    continue;
                }
                
                // Skip lines inside code blocks
                if (inCodeBlock)
                {
                    continue;
                }

                // Parse headings (# H1, ## H2, etc.)
                if (trimmedLine.StartsWith("#"))
                {
                    var match = HeadingRegex.Match(trimmedLine);
                    if (match.Success)
                    {
                        var level = match.Groups[1].Value.Length;
                        var text = match.Groups[2].Value.Trim();
                        // Keep the original text with special characters for better matching
                        elements.Add(new MermaidElement
                        {
                            Id = $"heading-{lineNumber}",
                            LineNumber = lineNumber,
                            Type = $"h{level}",
                            Label = text
                        });
                    }
                }
                // Parse list items
                else if (ListMarkerRegex.IsMatch(trimmedLine))
                {
                    var listMatch = ListItemRegex.Match(trimmedLine);
                    var listText = listMatch.Success ? listMatch.Groups[1].Value.Trim() : trimmedLine;
                    
                    elements.Add(new MermaidElement
                    {
                        Id = $"list-{lineNumber}",
                        LineNumber = lineNumber,
                        Type = "list",
                        Label = listText
                    });
                }
                // Parse paragraphs (non-empty lines that aren't special)
                else if (!trimmedLine.StartsWith(">") &&
                         !trimmedLine.StartsWith("|") &&
                         !trimmedLine.StartsWith("---") &&
                         !trimmedLine.StartsWith("==="))
                {
                    var paraText = trimmedLine.Substring(0, System.Math.Min(100, trimmedLine.Length));
                    elements.Add(new MermaidElement
                    {
                        Id = $"para-{lineNumber}",
                        LineNumber = lineNumber,
                        Type = "paragraph",
                        Label = paraText
                    });
                }
            }

            return elements;
        }

        private class MermaidBlock
        {
            public string Code { get; set; } = string.Empty;
            public int StartLine { get; set; }
        }

        private List<MermaidBlock> ExtractMermaidBlocks(string markdown)
        {
            var blocks = new List<MermaidBlock>();
            var lines = markdown.Split('\n');
            bool inMermaidBlock = false;
            int blockStartLine = 0;
            var currentBlock = new System.Text.StringBuilder();

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd();

                if (line.Trim().StartsWith("```mermaid", StringComparison.OrdinalIgnoreCase))
                {
                    inMermaidBlock = true;
                    blockStartLine = i + 1; // Start from next line (skip the ```mermaid line)
                    currentBlock.Clear();
                }
                else if (inMermaidBlock && line.Trim().StartsWith("```"))
                {
                    // End of Mermaid block
                    blocks.Add(new MermaidBlock
                    {
                        Code = currentBlock.ToString(),
                        StartLine = blockStartLine
                    });
                    inMermaidBlock = false;
                    currentBlock.Clear();
                }
                else if (inMermaidBlock)
                {
                    currentBlock.AppendLine(line);
                }
            }

            return blocks;
        }

        private List<MermaidElement> ParseMermaidCode(string code, int lineOffset)
        {
            var elements = new List<MermaidElement>();
            if (string.IsNullOrEmpty(code))
                return elements;

            var lines = code.Split('\n');
            var seenIds = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                int lineNumber = lineOffset + i + 1; // 1-based line numbers

                // Skip empty lines and comments
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("%%"))
                    continue;

                // Parse subgraphs
                if (line.StartsWith("subgraph"))
                {
                    var match = SubgraphRegex.Match(line);
                    if (match.Success)
                    {
                        seenIds.Add(match.Groups[1].Value);
                        elements.Add(new MermaidElement
                        {
                            Id = match.Groups[1].Value,
                            LineNumber = lineNumber,
                            Type = "subgraph",
                            Label = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[1].Value
                        });
                    }
                }
                // Parse nodes (various formats)
                else
                {
                    // Node formats: A[Label], A(Label), A{Label}, A((Label)), etc.
                    var nodeMatches = NodeRegex.Matches(line);
                    foreach (Match match in nodeMatches)
                    {
                        var id = match.Groups[1].Value;
                        var label = match.Groups[2].Value;
                        
                        // Avoid duplicates (O(1) lookup instead of a linear scan per match)
                        if (seenIds.Add(id))
                        {
                            elements.Add(new MermaidElement
                            {
                                Id = id,
                                LineNumber = lineNumber,
                                Type = "node",
                                Label = label
                            });
                        }
                    }
                }
            }

            return elements;
        }

        /// <summary>
        /// Returns the diagram elements (nodes and subgraphs) of <paramref name="code"/> with their
        /// 1-based source lines. The renderer tags the matching SVG elements with data-line while
        /// it renders, so click-to-navigate works without a delayed DOM scan. Markdown block
        /// elements are tagged by markdown-it's token line map instead and are not included.
        /// </summary>
        public List<MermaidElement> GetDiagramElements(string code, bool isMarkdown = false)
        {
            if (string.IsNullOrEmpty(code))
                return new List<MermaidElement>();

            var mermaidBlocks = ExtractMermaidBlocks(code);
            if (mermaidBlocks.Count == 0 && !isMarkdown)
                return ParseMermaidCode(code, 0);

            var diagramElements = new List<MermaidElement>();
            foreach (var block in mermaidBlocks)
            {
                diagramElements.AddRange(ParseMermaidCode(block.Code, block.StartLine));
            }
            return diagramElements;
        }

        /// <summary>
        /// Serializes diagram elements to the compact JSON line map consumed by
        /// UnifiedRenderer.html: <c>[{"id":"A","line":3,"type":"node","label":"Start"}, ...]</c>.
        /// </summary>
        public static string SerializeLineMap(IEnumerable<MermaidElement> elements)
        {
            var items = new List<LineMapItem>();
            foreach (var element in elements)
            {
                items.Add(new LineMapItem(element.Id, element.LineNumber, element.Type, element.Label));
            }
            return System.Text.Json.JsonSerializer.Serialize(items);
        }

        private sealed record LineMapItem(
            [property: System.Text.Json.Serialization.JsonPropertyName("id")] string Id,
            [property: System.Text.Json.Serialization.JsonPropertyName("line")] int Line,
            [property: System.Text.Json.Serialization.JsonPropertyName("type")] string Type,
            [property: System.Text.Json.Serialization.JsonPropertyName("label")] string Label);
    }
}
