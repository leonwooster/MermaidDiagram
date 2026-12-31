using System;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services.Rendering;

/// <summary>
/// Detects content type from file content and extension.
/// Results are cached by exact content, so re-detecting unchanged text (every preview render
/// re-checks the editor text) does not re-scan it.
/// </summary>
public partial class ContentTypeDetector : IContentTypeDetector
{
    /// <summary>
    /// Only documents up to this size are kept in the multi-entry cache; larger documents rely on
    /// the single most-recent-result slot so the cache never pins several big strings in memory.
    /// </summary>
    internal const int MaxCachedContentLength = 64 * 1024;

    /// <summary>Maximum number of entries in the multi-entry cache before it is reset.</summary>
    internal const int MaxCacheEntries = 64;

    private readonly ConcurrentDictionary<string, Func<string, ContentType>> _customRules = new();
    private readonly ConcurrentDictionary<(string Extension, string Content), ContentType> _detectionCache = new();
    private DetectionResult? _lastResult;
    private long _analysisCount;

    /// <summary>
    /// Number of times content was actually analyzed (cache misses). For tests and diagnostics.
    /// </summary>
    internal long AnalysisCount => Interlocked.Read(ref _analysisCount);

    public ContentType DetectContentType(string content, string fileExtension)
    {
        if (string.IsNullOrWhiteSpace(content))
            return ContentType.Unknown;

        // Normalize extension
        fileExtension = fileExtension?.ToLowerInvariant().TrimStart('.') ?? string.Empty;

        // Fast path: same text as the previous call (reference check first, then ordinal compare)
        var last = Volatile.Read(ref _lastResult);
        if (last != null
            && last.Extension == fileExtension
            && (ReferenceEquals(last.Content, content) || string.Equals(last.Content, content, StringComparison.Ordinal)))
        {
            return last.Type;
        }

        var cacheable = content.Length <= MaxCachedContentLength;
        if (cacheable && _detectionCache.TryGetValue((fileExtension, content), out var cachedType))
        {
            Volatile.Write(ref _lastResult, new DetectionResult(fileExtension, content, cachedType));
            return cachedType;
        }

        Interlocked.Increment(ref _analysisCount);

        // Check custom rules first
        var detectedType = _customRules.TryGetValue(fileExtension, out var customRule)
            ? customRule(content)
            : DetectContentTypeInternal(content, fileExtension);

        if (cacheable)
        {
            if (_detectionCache.Count >= MaxCacheEntries)
            {
                _detectionCache.Clear();
            }
            _detectionCache[(fileExtension, content)] = detectedType;
        }
        Volatile.Write(ref _lastResult, new DetectionResult(fileExtension, content, detectedType));

        return detectedType;
    }

    private static ContentType DetectContentTypeInternal(string content, string fileExtension)
    {
        // CONTENT-FIRST DETECTION: Analyze content patterns before considering file extension
        // This ensures pasted content is correctly detected regardless of file type

        // Priority 1: Mermaid code blocks (```mermaid) = MarkdownWithMermaid
        // This is the strongest indicator - explicit Mermaid blocks in markdown
        if (ContainsMermaidCodeBlocks(content))
        {
            return ContentType.MarkdownWithMermaid;
        }

        var hasMermaidKeywords = ContainsMermaidKeywords(content);

        // Priority 2: Markdown indicators = Markdown or MarkdownWithMermaid
        // If content has markdown syntax (headers, lists, tables, etc.); Mermaid keywords in the
        // first lines as well mean Mermaid mixed with markdown outside code blocks.
        if (ContainsMarkdownIndicators(content))
        {
            return hasMermaidKeywords ? ContentType.MarkdownWithMermaid : ContentType.Markdown;
        }

        // Priority 3: Pure Mermaid keywords at start of content
        // If content starts with Mermaid diagram syntax (no markdown formatting)
        if (hasMermaidKeywords)
        {
            return ContentType.Mermaid;
        }

        // Priority 4: File extension hints (only as fallback)
        // Use file extension only when content analysis is inconclusive
        if (fileExtension == "mmd")
        {
            return ContentType.Mermaid;
        }

        if (fileExtension == "md" || fileExtension == "markdown")
        {
            return ContentType.Markdown;
        }

        // Priority 5: Final fallback
        // When pasting content with no file extension and no clear indicators, default to Markdown
        // Markdown is more forgiving and can still render plain text
        return ContentType.Markdown;
    }

    private static bool ContainsMarkdownIndicators(string content) =>
        MarkdownIndicatorRegex().IsMatch(content);

    /// <summary>
    /// Looks for a Mermaid diagram keyword at the start of one of the first 10 lines.
    /// </summary>
    private static bool ContainsMermaidKeywords(string content) =>
        MermaidKeywordRegex().IsMatch(FirstLines(content, 10));

    private static bool ContainsMermaidCodeBlocks(string content) =>
        MermaidCodeBlockRegex().IsMatch(content);

    /// <summary>
    /// Returns the first <paramref name="count"/> lines without splitting the whole document.
    /// </summary>
    internal static ReadOnlySpan<char> FirstLines(string content, int count)
    {
        var index = -1;
        for (var line = 0; line < count; line++)
        {
            index = content.IndexOf('\n', index + 1);
            if (index < 0) return content.AsSpan();
        }
        return content.AsSpan(0, index);
    }

    // Common Markdown syntax: headers, bold (** / __), unordered/ordered lists, links,
    // blockquotes, code fences, tables.
    [GeneratedRegex(@"^#{1,6}\s+|\*\*[^*]+\*\*|__[^_]+__|^\s*[-*+]\s+|^\s*\d+\.\s+|\[.+\]\(.+\)|^>\s+|^\s*```|\|.+\|", RegexOptions.Multiline)]
    private static partial Regex MarkdownIndicatorRegex();

    // Mermaid diagram keywords at the start of a line (after optional whitespace).
    [GeneratedRegex(@"(^|\n)\s*(?:graph|flowchart|sequenceDiagram|classDiagram|stateDiagram|erDiagram|gantt|pie|journey|gitGraph|mindmap|timeline|quadrantChart|requirementDiagram|C4Context)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MermaidKeywordRegex();

    // ```mermaid code fences (optional whitespace between the fence and the language).
    [GeneratedRegex(@"```\s*mermaid\b", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex MermaidCodeBlockRegex();

    public void RegisterDetectionRule(string extension, Func<string, ContentType> rule)
    {
        if (string.IsNullOrWhiteSpace(extension))
            throw new ArgumentException("Extension cannot be null or empty", nameof(extension));

        if (rule == null)
            throw new ArgumentNullException(nameof(rule));

        extension = extension.ToLowerInvariant().TrimStart('.');
        _customRules[extension] = rule;

        // Clear cache when rules change
        ClearCache();
    }

    public void ClearCache()
    {
        _detectionCache.Clear();
        Volatile.Write(ref _lastResult, null);
    }

    private sealed record DetectionResult(string Extension, string Content, ContentType Type);
}
