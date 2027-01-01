using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// v2.0 one-click "Refresh Imported Diagram" (spec §4.6): finds diagram <c>diagramIndex</c>, reads its
/// <c>%% mermaid-import:</c> metadata, regenerates with the same options and returns one
/// <see cref="SourceEdit"/> that replaces the diagram body only (fences stay). User <c>%%</c> lines
/// before the first statement keep their position; the header and metadata lines are replaced in
/// place (the metadata keeps its <c>source=</c> as written, with a fresh <c>inputs=</c> hash).
/// Never applies anything itself and never throws except on cancellation.
/// </summary>
public sealed class CodebaseRefreshService
{
    private readonly CodebaseMermaidGeneratorService _generator;
    private readonly Func<string, bool>? _directoryExists;
    private readonly Func<string, bool>? _fileExists;

    /// <param name="generator">Null uses a generator over the disk.</param>
    /// <param name="directoryExists">Existence checks for the import source (tests inject these); null uses the disk.</param>
    public CodebaseRefreshService(CodebaseMermaidGeneratorService? generator = null, Func<string, bool>? directoryExists = null, Func<string, bool>? fileExists = null)
    {
        _generator = generator ?? new CodebaseMermaidGeneratorService();
        _directoryExists = directoryExists;
        _fileExists = fileExists;
    }

    /// <summary>"Already up to date" (toast text when <see cref="CodebaseRefreshResult.Unchanged"/>).</summary>
    public const string UpToDateSummary = "Already up to date";

    /// <param name="documentText">The whole document (Markdown or a plain .mmd).</param>
    /// <param name="diagramIndex">0-based Mermaid diagram index (always 0 for a plain .mmd).</param>
    /// <param name="documentPath">The saved document's path; null for an unsaved document (absolute sources only).</param>
    public async Task<CodebaseRefreshResult> RefreshAsync(string documentText, int diagramIndex, bool isMarkdown, string? documentPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lines = MarkdownFenceScanner.SplitLines(documentText);
        IReadOnlyList<DiagramBlock> blocks;
        try
        {
            blocks = MermaidElementLocator.EnumerateBlocks(documentText ?? string.Empty, isMarkdown);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return CodebaseRefreshResult.Failure("The document couldn't be read.");
        }

        if (diagramIndex < 0 || diagramIndex >= blocks.Count)
        {
            return CodebaseRefreshResult.Failure("There is no diagram to refresh here.");
        }

        var block = blocks[diagramIndex];
        if (block.ContentEndLine < block.ContentStartLine)
        {
            return CodebaseRefreshResult.Failure("This diagram has no import metadata. Generate it again with \"Embed import metadata\" checked.");
        }

        var first = block.ContentStartLine - 1;
        var count = block.ContentEndLine - block.ContentStartLine + 1;
        var oldLines = lines.Skip(first).Take(count).ToList();
        var indent = block.IsMarkdownFence ? LeadingSpaces(lines[block.FenceLine - 1], 3) : string.Empty;
        var body = oldLines.Select(l => RemoveIndent(l, indent.Length)).ToList();
        var bodyText = string.Join("\n", body);

        if (!ImportMetadataService.TryFindMetadataLine(bodyText, out var metadataIndex, out _)
            || !ImportMetadataService.TryParse(bodyText, out var meta, out var parseError, out var metaWarnings))
        {
            var hasLine = ImportMetadataService.TryFindMetadataLine(bodyText, out _, out _);
            if (!hasLine) return CodebaseRefreshResult.Failure("This diagram has no import metadata. Generate it again with \"Embed import metadata\" checked.");
            ImportMetadataService.TryParse(bodyText, out _, out parseError, out _);
            return CodebaseRefreshResult.Failure(parseError ?? "The import metadata couldn't be read.");
        }

        var warnings = new List<string>(metaWarnings);
        string? documentFolder = null;
        if (!string.IsNullOrWhiteSpace(documentPath))
        {
            try
            {
                documentFolder = Path.GetDirectoryName(Path.GetFullPath(documentPath));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
            {
                documentFolder = null;
            }
        }

        if (!ImportMetadataService.TryResolve(meta, documentFolder, out var options, out var resolveError, _directoryExists, _fileExists))
        {
            return CodebaseRefreshResult.Failure(resolveError ?? "The import source couldn't be found.", warnings, meta);
        }

        // The metadata line is re-written from the stored metadata (source kept as written), so generate without it.
        var generated = await _generator.GenerateAsync(options with { EmbedImportMetadata = false }, null, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        warnings.AddRange(generated.Warnings);
        if (!generated.Success)
        {
            return CodebaseRefreshResult.Failure(generated.ErrorMessage ?? "The diagram couldn't be regenerated.", warnings, meta);
        }

        var newMeta = meta with { Version = ImportMetadataService.CurrentVersion, InputsHash = generated.InputsHash };
        var generatedLines = MarkdownFenceScanner.SplitLines(generated.MermaidSource).ToList();
        while (generatedLines.Count > 0 && generatedLines[^1].Length == 0) generatedLines.RemoveAt(generatedLines.Count - 1);
        if (generatedLines.Count == 0)
        {
            return CodebaseRefreshResult.Failure("The diagram couldn't be regenerated.", warnings, meta);
        }

        var newHeader = generatedLines[0];
        var newStatements = generatedLines.Skip(1).ToList();
        var newBody = MergeLeadingLines(body, block, metadataIndex, newHeader, ImportMetadataService.Format(newMeta));
        newBody.AddRange(newStatements);

        var newLines = newBody.Select(l => l.Length == 0 ? l : indent + l).ToList();
        var unchanged = string.Equals(
            PrDiagramDiffService.CanonicalizeForDrift(bodyText),
            PrDiagramDiffService.CanonicalizeForDrift(string.Join("\n", newBody)),
            StringComparison.Ordinal);
        var (added, removed) = CountLineChanges(oldLines, newLines);
        var identical = oldLines.SequenceEqual(newLines, StringComparer.Ordinal);
        var edit = identical ? null : new SourceEdit(block.ContentStartLine, count, newLines, oldLines);
        var summary = unchanged
            ? UpToDateSummary
            : "Refreshed · +" + added.ToString(CultureInfo.InvariantCulture) + " −" + removed.ToString(CultureInfo.InvariantCulture) + " lines";

        return new CodebaseRefreshResult(true, edit, unchanged, summary, warnings.Distinct(StringComparer.Ordinal).ToList(), null)
        {
            AddedLines = added,
            RemovedLines = removed,
            Metadata = newMeta
        };
    }

    /// <summary>
    /// The new leading section: the old lines before the first statement with the generator header
    /// and the metadata line replaced in place (user <c>%%</c> lines, blank lines and directives kept);
    /// a missing header is inserted first.
    /// </summary>
    private static List<string> MergeLeadingLines(List<string> body, DiagramBlock block, int metadataIndex, string newHeader, string newMetadata)
    {
        var leadingCount = block.HeaderLine > 0 ? block.HeaderLine - block.ContentStartLine : body.Count;
        leadingCount = System.Math.Clamp(leadingCount, 0, body.Count);
        var result = new List<string>();
        var sawHeader = false;
        for (var i = 0; i < leadingCount; i++)
        {
            var line = body[i];
            var trimmed = line.TrimStart();
            if (i == metadataIndex)
            {
                result.Add(newMetadata);
                continue;
            }

            if (trimmed.StartsWith(DriftMarkerParser.GeneratedHeaderPrefix, StringComparison.Ordinal))
            {
                if (!sawHeader) result.Add(newHeader);
                sawHeader = true;
                continue;
            }

            result.Add(line);
        }

        if (!sawHeader) result.Insert(0, newHeader);
        if (metadataIndex >= leadingCount) result.Insert(System.Math.Min(1, result.Count), newMetadata);

        return result;
    }

    /// <summary>Lines only in <paramref name="newLines"/> / only in <paramref name="oldLines"/> (LCS; large inputs fall back to a multiset count).</summary>
    internal static (int Added, int Removed) CountLineChanges(IReadOnlyList<string> oldLines, IReadOnlyList<string> newLines)
    {
        var n = oldLines.Count;
        var m = newLines.Count;
        if ((long)n * m > 4_000_000)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var line in oldLines) counts[line] = (counts.TryGetValue(line, out var c) ? c : 0) + 1;
            var common = 0;
            foreach (var line in newLines)
            {
                if (counts.TryGetValue(line, out var c) && c > 0)
                {
                    counts[line] = c - 1;
                    common++;
                }
            }

            return (m - common, n - common);
        }

        var previous = new int[m + 1];
        var current = new int[m + 1];
        for (var i = 1; i <= n; i++)
        {
            for (var j = 1; j <= m; j++)
            {
                current[j] = string.Equals(oldLines[i - 1], newLines[j - 1], StringComparison.Ordinal)
                    ? previous[j - 1] + 1
                    : System.Math.Max(previous[j], current[j - 1]);
            }

            (previous, current) = (current, previous);
        }

        var lcs = previous[m];
        return (m - lcs, n - lcs);
    }

    private static string LeadingSpaces(string line, int max)
    {
        var count = 0;
        while (count < line.Length && count < max && line[count] == ' ') count++;
        return new string(' ', count);
    }

    private static string RemoveIndent(string line, int indent)
    {
        var remove = 0;
        while (remove < indent && remove < line.Length && line[remove] == ' ') remove++;
        return line.Substring(remove);
    }
}
