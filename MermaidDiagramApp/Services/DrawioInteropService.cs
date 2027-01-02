using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Result of <see cref="DrawioInteropService.Detect"/> (host method <c>detect</c>).</summary>
    internal sealed record DrawioDetectResult(bool IsDrawio, DrawioSourceKind Kind, int PageCount)
    {
        /// <summary><c>mxfile</c>, <c>model</c>, <c>svg</c> or <c>none</c> (the host-service wire value).</summary>
        public string KindName => Kind switch
        {
            DrawioSourceKind.MxFile => "mxfile",
            DrawioSourceKind.Model => "model",
            DrawioSourceKind.Svg => "svg",
            _ => "none"
        };
    }

    /// <summary>One diagram of a document, for the export picker.</summary>
    internal sealed record DrawioDiagramChoice(int Index, string Type, bool IsExportable, int HeaderLine, string Header);

    /// <summary>
    /// draw.io facade (spec §5.10) used by <see cref="DrawioHostService"/> and Pass 2 UI: export a diagram of a
    /// document, import a draw.io file, sniff a file, pick the diagram at the caret, suggest file names. Stateless;
    /// never throws for bad input (errors are results).
    /// </summary>
    internal sealed class DrawioInteropService
    {
        public const int MaxImportChars = DrawioXmlReader.MaxInputChars;

        public const string TooLargeMessage = "This draw.io file is damaged or too large";

        public string AppVersion { get; init; } = "2.0.1";

        /// <summary>Exports diagram <paramref name="diagramIndex"/> of <paramref name="text"/>.</summary>
        public DrawioExportResult Export(string? text, bool isMarkdown, int diagramIndex, DrawioLayoutHint? layoutHint = null, string? svg = null,
                                         DrawioExportOptions? options = null)
        {
            var effective = options ?? new DrawioExportOptions();
            effective.AppVersion = AppVersion;
            if (layoutHint != null) effective.Layout = layoutHint;
            if (svg != null) effective.Svg = svg;
            return MermaidToDrawioConverter.Convert(text, isMarkdown, diagramIndex, effective);
        }

        /// <summary>Imports <paramref name="text"/> (<paramref name="fileName"/> is only used to reject <c>.drawio.png</c>).</summary>
        public DrawioImportResult Import(string? text, string? fileName, DrawioImportOptions? options = null)
        {
            if (fileName != null && fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return DrawioImportResult.Fail(DrawioXmlReader.PngNotSupportedMessage);
            if (string.IsNullOrWhiteSpace(text)) return DrawioImportResult.Fail(DrawioXmlReader.NotDrawioMessage);
            if (text.Length > MaxImportChars) return DrawioImportResult.Fail(TooLargeMessage);
            return DrawioToMermaidConverter.Convert(text, options ?? new DrawioImportOptions());
        }

        /// <summary>Sniffs <paramref name="text"/>; <see cref="DrawioDetectResult.PageCount"/> comes from a full (capped) read.</summary>
        public DrawioDetectResult Detect(string? text)
        {
            var kind = DrawioXmlReader.Sniff(text);
            if (kind == DrawioSourceKind.None) return new DrawioDetectResult(false, DrawioSourceKind.None, 0);
            var read = DrawioXmlReader.Read(text);
            return read.Success ? new DrawioDetectResult(true, kind, read.PageCount) : new DrawioDetectResult(false, kind, 0);
        }

        /// <summary>Every diagram of the document with whether draw.io can export it.</summary>
        public IReadOnlyList<DrawioDiagramChoice> ListDiagrams(string? text, bool isMarkdown)
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            return MermaidElementLocator.EnumerateBlocks(text, isMarkdown)
                .Select(b => new DrawioDiagramChoice(b.Index, b.Type, MermaidToDrawioConverter.IsSupportedType(b.Type) && b.HeaderLine > 0, b.HeaderLine,
                    b.HeaderLine > 0 && b.HeaderLine <= lines.Length ? lines[b.HeaderLine - 1].Trim() : string.Empty))
                .ToList();
        }

        /// <summary>
        /// The diagram at the 1-based <paramref name="caretLine"/>: the block containing it, else (Markdown) the nearest
        /// block above it, else the only block; -1 when the caller must show the picker (several blocks, none above).
        /// </summary>
        public int FindDiagramAt(string? text, bool isMarkdown, int caretLine)
        {
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            if (blocks.Count == 0) return -1;
            if (blocks.Count == 1) return 0;
            foreach (var block in blocks)
            {
                var first = block.FenceLine > 0 ? block.FenceLine : block.ContentStartLine;
                var last = block.CloseFenceLine ?? block.ContentEndLine;
                if (caretLine >= first && caretLine <= last) return block.Index;
            }
            var above = blocks.LastOrDefault(b => (b.CloseFenceLine ?? b.ContentEndLine) < caretLine);
            return above?.Index ?? -1;
        }

        /// <summary>The exact text of diagram <paramref name="diagramIndex"/> (null when absent).</summary>
        public static string? GetBlockText(string? text, bool isMarkdown, int diagramIndex)
        {
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            if (diagramIndex < 0 || diagramIndex >= blocks.Count) return null;
            return MermaidToDrawioConverter.BlockSource(MarkdownFenceScanner.SplitLines(text), blocks[diagramIndex]);
        }

        /// <summary>True for file names draw.io import handles by name (<c>.drawio</c>, <c>.drawio.svg</c>, <c>.drawio.xml</c>).</summary>
        public static bool IsDrawioFileName(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            var name = fileName.Trim();
            return name.EndsWith(".drawio", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".drawio.svg", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".drawio.xml", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>True for names that need a content sniff (<c>.xml</c>, <c>.svg</c> without the draw.io suffix).</summary>
        public static bool NeedsSniff(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || IsDrawioFileName(fileName)) return false;
            return fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The new tab's name: <c>&lt;stem&gt;.mmd</c> (or <c>.md</c> when all pages are imported).</summary>
        public static string SuggestImportName(string? fileName, bool allPages)
        {
            var name = string.IsNullOrWhiteSpace(fileName) ? "diagram" : fileName.Replace('\\', '/').Split('/')[^1].Trim();
            foreach (var extension in new[] { ".drawio.svg", ".drawio.xml", ".drawio.png", ".drawio", ".xml", ".svg" })
            {
                if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    name = name.Substring(0, name.Length - extension.Length);
                    break;
                }
            }
            foreach (var c in Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '|', '?', '*', '\\', '/' })) name = name.Replace(c, '_');
            if (name.Trim('.', ' ').Length == 0) name = "diagram";
            return name + (allPages ? ".md" : ".mmd");
        }

        /// <summary>The export success message (<c>Exported to architecture.drawio (12 shapes, 14 connectors)</c>).</summary>
        public static string ExportSummary(string fileName, DrawioExportResult result) =>
            $"Exported to {fileName} ({result.Shapes} shape{(result.Shapes == 1 ? string.Empty : "s")}, {result.Connectors} connector{(result.Connectors == 1 ? string.Empty : "s")})";
    }
}
