using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 E1 edge cut: file-kind checks shared by the app and the CLI without linking
    /// <c>BatchExportService</c> (which pulls Markdig/export/WinRT into the closure).
    /// </summary>
    public static class MermaidFileKinds
    {
        /// <summary>Standalone Mermaid files.</summary>
        public static IReadOnlyList<string> MermaidExtensions { get; } = new[] { ".mmd", ".mermaid" };

        /// <summary>Markdown documents that may contain mermaid fences.</summary>
        public static IReadOnlyList<string> MarkdownExtensions { get; } = new[] { ".md", ".markdown" };

        public static bool IsMermaidPath(string? path) =>
            !string.IsNullOrEmpty(path) && MermaidExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        public static bool IsMarkdownPath(string? path) =>
            !string.IsNullOrEmpty(path) && MarkdownExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        /// <summary>A file the engine can lint, diff or export (.mmd, .mermaid, .md, .markdown).</summary>
        public static bool IsDiagramDocumentPath(string? path) => IsMermaidPath(path) || IsMarkdownPath(path);
    }
}
