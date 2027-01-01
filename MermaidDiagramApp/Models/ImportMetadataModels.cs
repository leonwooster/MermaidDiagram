using System;
using System.Collections.Generic;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Models
{
    /// <summary>What an imported diagram was generated from: a folder scan or a single file (<c>kind=folder|file</c>).</summary>
    public enum ImportSourceKind { Folder, File }

    /// <summary>
    /// The <c>%% mermaid-import:</c> line 2 of a generated diagram (v2.0 P2). Everything needed to
    /// regenerate it: where from, which mode (the resolved one, never Auto after a generation), the
    /// limits, and <paramref name="InputsHash"/> (first 16 hex of SHA-256 over the sorted
    /// <c>relPath\0sha256(content)\n</c> of the contributing files). No timestamps.
    /// </summary>
    /// <param name="Source">Folder or file; relative (to the document's folder, '/' separators) or absolute.</param>
    public sealed record ImportMetadata(int Version, string Source, ImportSourceKind Kind, CodebaseDiagramMode Mode, int MaxDepth, int MaxNodes,
                                        int MaxFiles, long MaxFileBytes, bool RespectGitIgnore, bool IncludeExternal, string InputsHash);

    /// <summary>
    /// Outcome of <see cref="CodebaseRefreshService.RefreshAsync"/>. <paramref name="Edit"/> replaces the
    /// diagram body only (fences stay); it is null when nothing changed byte-for-byte or on failure.
    /// <paramref name="Unchanged"/> is true when the old and new bodies are equal after
    /// <see cref="PrDiagramDiffService.CanonicalizeForDrift"/> (the edit may then only refresh the
    /// <c>inputs=</c> hash / header count).
    /// </summary>
    public sealed record CodebaseRefreshResult(bool Success, SourceEdit? Edit, bool Unchanged, string Summary, IReadOnlyList<string> Warnings, string? Error)
    {
        /// <summary>Lines added / removed by <see cref="Edit"/> (line diff of the old and new body).</summary>
        public int AddedLines { get; init; }

        public int RemovedLines { get; init; }

        /// <summary>The metadata found in the diagram (null when it had none or it couldn't be read).</summary>
        public ImportMetadata? Metadata { get; init; }

        internal static CodebaseRefreshResult Failure(string error, IReadOnlyList<string>? warnings = null, ImportMetadata? metadata = null) =>
            new(false, null, false, error, warnings ?? Array.Empty<string>(), error) { Metadata = metadata };
    }
}
