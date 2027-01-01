using Markdig.Extensions.Mathematics;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.Services.Math;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// Service that orchestrates the export of Markdown files to Word documents.
/// </summary>
public class MarkdownToWordExportService
{
    private readonly IMarkdownParser _markdownParser;
    private readonly IWordDocumentGenerator _wordGenerator;
    private readonly IMermaidImageRenderer _mermaidRenderer;
    private readonly LatexToOmmlConverter? _ommlConverter;
    private readonly ILogger _logger;
    private readonly List<string> _temporaryFiles = new();
    private int _tablesProcessed;

    /// <summary>
    /// Holds the math expressions detected in the source content paired with the
    /// result of rendering each one. Currently unused — will be populated by
    /// AST-based math detection during document generation.
    /// </summary>
    private List<RenderedMath> _renderedMath = new();
    private Dictionary<string, (MathExpression expr, string? omml)> _mathPlaceholderMap = new();

    /// <summary>
    /// The raw Markdown source for the current export. Stored during
    /// <see cref="ExportToWordAsync"/> so the document-generation walk can use the
    /// absolute <see cref="MathExpression.Start"/>/<see cref="MathExpression.Length"/>
    /// offsets (which index into this exact string) to associate math expressions with
    /// the AST block that contains them and to slice the surrounding text (task 9.2).
    /// </summary>
    private string _markdownContent = string.Empty;

    /// <summary>
    /// Gets the math expressions detected in the most recently exported content along
    /// with their per-expression rendered image paths (or failure information). Document
    /// generation uses this to interleave block/inline math images with text and to fall
    /// back to the literal LaTeX source when an expression failed to render.
    /// </summary>
    public IReadOnlyList<RenderedMath> RenderedMathExpressions => _renderedMath;

    public MarkdownToWordExportService(
        IMarkdownParser markdownParser,
        IWordDocumentGenerator wordGenerator,
        IMermaidImageRenderer mermaidRenderer,
        ILogger logger,
        LatexToOmmlConverter? ommlConverter = null)
    {
        _markdownParser = markdownParser ?? throw new ArgumentNullException(nameof(markdownParser));
        _wordGenerator = wordGenerator ?? throw new ArgumentNullException(nameof(wordGenerator));
        _mermaidRenderer = mermaidRenderer ?? throw new ArgumentNullException(nameof(mermaidRenderer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ommlConverter = ommlConverter; // Optional — null means fall back to text
    }

    /// <summary>
    /// Exports Markdown content to a Word document.
    /// </summary>
    /// <param name="markdownContent">The Markdown content to export.</param>
    /// <param name="markdownFilePath">The path to the source Markdown file (for resolving relative paths).</param>
    /// <param name="outputPath">The path where the Word document will be created.</param>
    /// <param name="progress">Progress reporter for tracking export progress.</param>
    /// <param name="cancellationToken">Cancellation token for cancelling the operation.</param>
    /// <returns>An ExportResult containing the outcome of the operation.</returns>
    public async Task<ExportResult> ExportToWordAsync(
        string markdownContent,
        string markdownFilePath,
        string outputPath,
        IProgress<ExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = new ExportResult();

        try
        {
            // Validate inputs
            if (string.IsNullOrWhiteSpace(markdownContent))
            {
                throw new ArgumentException("Markdown content cannot be empty.", nameof(markdownContent));
            }

            // Normalize non-standard bracket math delimiters to $$ format before parsing.
            // This converts [ \n LaTeX \n ] to $$ \n LaTeX \n $$ so Markdig's Mathematics
            // extension can produce the correct MathBlock AST nodes.
            markdownContent = NormalizeBracketMathDelimiters(markdownContent);
            _markdownContent = markdownContent;
            _mathPlaceholderMap = new Dictionary<string, (MathExpression expr, string? omml)>();

            if (string.IsNullOrWhiteSpace(outputPath))
            {
                throw new ArgumentException("Output path cannot be empty.", nameof(outputPath));
            }

            // Validate output directory exists and is writable
            try
            {
                var outputDirectory = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(outputDirectory) && !Directory.Exists(outputDirectory))
                {
                    _logger.LogWarning($"Output directory does not exist, creating: {outputDirectory}");
                    Directory.CreateDirectory(outputDirectory);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError("Access denied to output directory", ex);
                throw new InvalidOperationException($"Access denied: Cannot write to directory '{Path.GetDirectoryName(outputPath)}'. Please check permissions.", ex);
            }
            catch (IOException ex)
            {
                _logger.LogError("I/O error accessing output directory", ex);
                throw new InvalidOperationException($"I/O error: Cannot access directory '{Path.GetDirectoryName(outputPath)}'. {ex.Message}", ex);
            }

            _logger.LogInformation($"Starting export to {outputPath}");

            // Stage 1: Parse Markdown
            ReportProgress(progress, 10, "Parsing Markdown...", ExportStage.Parsing);
            cancellationToken.ThrowIfCancellationRequested();

            MarkdownDocument document;
            try
            {
                document = _markdownParser.Parse(markdownContent);
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to parse Markdown content", ex);
                throw new InvalidOperationException($"Failed to parse Markdown content. The file may contain invalid syntax. {ex.Message}", ex);
            }

            var mermaidBlocks = _markdownParser.ExtractMermaidBlocks(document).ToList();
            var imageReferences = _markdownParser.ExtractImageReferences(document).ToList();

            _logger.LogInformation(
                $"Parsed document: {mermaidBlocks.Count} Mermaid blocks, {imageReferences.Count} images");

            // Stage 2: Render Mermaid diagrams
            ReportProgress(progress, 30, "Rendering Mermaid diagrams...", ExportStage.RenderingDiagrams);
            cancellationToken.ThrowIfCancellationRequested();

            await RenderMermaidDiagramsAsync(mermaidBlocks, cancellationToken);
            result.Statistics.MermaidDiagramsRendered = mermaidBlocks.Count(mb => mb.RenderedImagePath != null);
            
            // Log mermaid block details for debugging
            _logger.LogInformation($"Mermaid blocks after rendering: {mermaidBlocks.Count}");
            foreach (var mb in mermaidBlocks)
            {
                _logger.LogInformation($"  Block at line {mb.LineNumber}: RenderedImagePath={mb.RenderedImagePath ?? "null"}, ErrorMessage={mb.ErrorMessage ?? "null"}");
            }

            // Math expressions will be detected via Markdig AST nodes (MathBlock / MathInline)
            // during the document generation walk. No pre-rendering stage needed.
            _renderedMath = new List<RenderedMath>();

            // Stage 3: Resolve image paths
            ReportProgress(progress, 50, "Resolving image paths...", ExportStage.ResolvingImages);
            cancellationToken.ThrowIfCancellationRequested();

            ResolveImagePaths(imageReferences, markdownFilePath);
            result.Statistics.ImagesEmbedded = imageReferences.Count(ir => ir.ResolvedPath != null);

            // Stage 4: Generate Word document
            ReportProgress(progress, 70, "Generating Word document...", ExportStage.GeneratingDocument);
            cancellationToken.ThrowIfCancellationRequested();

            _logger.LogInformation("=== STAGE 4: About to enter Word document generation try block ===");
            
            try
            {
                _logger.LogInformation($"About to generate Word document with {mermaidBlocks.Count} Mermaid blocks");
                GenerateWordDocument(document, mermaidBlocks, imageReferences, outputPath);
                result.Statistics.TablesProcessed = _tablesProcessed;
                _logger.LogInformation("Word document generation completed successfully");
                
                // IMPORTANT: Clean up temporary files AFTER document generation completes
                // This ensures all images are embedded before we delete the temp files
                CleanupTemporaryFiles();
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError("Access denied when creating Word document", ex);
                throw new InvalidOperationException($"Access denied: Cannot write to file '{outputPath}'. The file may be open in another program or you may not have write permissions.", ex);
            }
            catch (IOException ex) when (ex.Message.Contains("disk") || ex.Message.Contains("space"))
            {
                _logger.LogError("Insufficient disk space", ex);
                throw new InvalidOperationException("Insufficient disk space to create the Word document. Please free up disk space and try again.", ex);
            }
            catch (IOException ex)
            {
                _logger.LogError("I/O error creating Word document", ex);
                throw new InvalidOperationException($"I/O error: Cannot create file '{outputPath}'. {ex.Message}", ex);
            }

            // Calculate output file size
            try
            {
                if (File.Exists(outputPath))
                {
                    result.Statistics.OutputFileSize = new FileInfo(outputPath).Length;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to get output file size", ex);
                // Non-critical error, continue
            }

            ReportProgress(progress, 100, "Export complete", ExportStage.Complete);

            result.Success = true;
            result.OutputPath = outputPath;
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;

            _logger.LogInformation(
                $"Export completed successfully in {result.Duration.TotalSeconds:F2} seconds");

            return result;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Export cancelled by user");
            result.Success = false;
            result.ErrorMessage = "Export was cancelled.";
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;
            throw;
        }
        catch (ArgumentException ex)
        {
            _logger.LogError("Invalid argument", ex);
            result.Success = false;
            result.ErrorMessage = ex.Message;
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;
            return result;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError("Operation failed", ex);
            result.Success = false;
            result.ErrorMessage = ex.Message;
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError("Unexpected error during export", ex);
            result.Success = false;
            result.ErrorMessage = $"An unexpected error occurred: {ex.Message}";
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;
            return result;
        }
        finally
        {
            // Clean up temporary files only if they weren't already cleaned up
            // (they are cleaned up after successful document generation)
            if (_temporaryFiles.Count > 0)
            {
                CleanupTemporaryFiles();
            }
        }
    }

    private async Task RenderMermaidDiagramsAsync(
        List<MermaidBlock> mermaidBlocks,
        CancellationToken cancellationToken)
    {
        foreach (var block in mermaidBlocks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var tempPath = Path.Combine(AppStoragePaths.Current.EnsureFolder(AppStoragePaths.Current.TempFolder), $"mermaid_{Guid.NewGuid()}.png");
                _temporaryFiles.Add(tempPath);

                var renderedPath = await _mermaidRenderer.RenderToImageAsync(
                    block.Code,
                    tempPath,
                    ImageFormat.PNG,
                    cancellationToken);

                block.RenderedImagePath = renderedPath;
                // The renderer may write somewhere other than the requested path; clean that up too.
                if (renderedPath != null && !string.Equals(renderedPath, tempPath, StringComparison.OrdinalIgnoreCase))
                {
                    _temporaryFiles.Add(renderedPath);
                }
                _logger.LogDebug($"Rendered Mermaid diagram to {renderedPath}");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("syntax") || ex.Message.Contains("render"))
            {
                // Mermaid syntax error - store error message for document generation
                _logger.LogWarning($"Mermaid syntax error at line {block.LineNumber}: {ex.Message}");
                block.ErrorMessage = $"Mermaid syntax error: {ex.Message}";
                // Continue with other diagrams
            }
            catch (OperationCanceledException)
            {
                // Re-throw cancellation
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to render Mermaid diagram at line {block.LineNumber}", ex);
                block.ErrorMessage = $"Failed to render diagram: {ex.Message}";
                // Continue with other diagrams - error will be handled in document generation
            }
        }
    }

    private void ResolveImagePaths(List<ImageReference> imageReferences, string markdownFilePath)
    {
        var markdownDirectory = Path.GetDirectoryName(markdownFilePath) ?? string.Empty;

        foreach (var imageRef in imageReferences)
        {
            try
            {
                // Skip URLs
                if (imageRef.OriginalPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    imageRef.OriginalPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.Log(LogLevel.Debug, $"Skipping URL image: {imageRef.OriginalPath}");
                    continue;
                }

                // Resolve relative paths
                string resolvedPath;
                if (Path.IsPathRooted(imageRef.OriginalPath))
                {
                    resolvedPath = imageRef.OriginalPath;
                }
                else
                {
                    resolvedPath = Path.Combine(markdownDirectory, imageRef.OriginalPath);
                    resolvedPath = Path.GetFullPath(resolvedPath);
                }

                // Validate file exists
                if (File.Exists(resolvedPath))
                {
                    imageRef.ResolvedPath = resolvedPath;
                    _logger.Log(LogLevel.Debug, $"Resolved image path: {resolvedPath}");
                }
                else
                {
                    _logger.Log(LogLevel.Warning, $"Image file not found: {resolvedPath}");
                }
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Warning, $"Failed to resolve image path: {imageRef.OriginalPath}", ex);
            }
        }
    }

    private void GenerateWordDocument(
        MarkdownDocument document,
        List<MermaidBlock> mermaidBlocks,
        List<ImageReference> imageReferences,
        string outputPath)
    {
        _tablesProcessed = 0;
        _wordGenerator.CreateDocument(outputPath);

        try
        {
            // Walk through the Markdown AST and generate Word content
            ProcessMarkdownBlocks(document, mermaidBlocks, imageReferences);

            _wordGenerator.Save();
        }
        finally
        {
            // Always dispose to release file locks
            _wordGenerator.Dispose();
        }
    }

    private void ProcessMarkdownBlocks(
        MarkdownDocument document,
        List<MermaidBlock> mermaidBlocks,
        List<ImageReference> imageReferences)
    {
        foreach (var block in document)
        {
            ProcessBlock(block, mermaidBlocks, imageReferences);
        }
    }

    private void ProcessBlock(
        Block block,
        List<MermaidBlock> mermaidBlocks,
        List<ImageReference> imageReferences)
    {
        switch (block)
        {
            case HeadingBlock heading:
                ProcessHeading(heading);
                break;

            case ParagraphBlock paragraph:
                ProcessParagraph(paragraph, imageReferences);
                break;

            case MathBlock mathBlock:
                ProcessMathBlock(mathBlock);
                break;

            case FencedCodeBlock codeBlock:
                ProcessCodeBlock(codeBlock, mermaidBlocks);
                break;

            case ListBlock list:
                ProcessList(list);
                break;

            case Markdig.Extensions.Tables.Table table:
                ProcessTable(table);
                break;

            case QuoteBlock quote:
                ProcessQuote(quote);
                break;

            case ContainerBlock container:
                // Process nested blocks
                foreach (var child in container)
                {
                    ProcessBlock(child, mermaidBlocks, imageReferences);
                }
                break;
        }
    }

    private void ProcessHeading(HeadingBlock heading)
    {
        var text = ExtractText(heading);
        _wordGenerator.AddHeading(text, heading.Level);
    }

    private void ProcessParagraph(ParagraphBlock paragraph, List<ImageReference> imageReferences)
    {
        // Check if paragraph contains images
        var hasImages = false;
        foreach (var inline in paragraph.Inline)
        {
            if (inline is Markdig.Syntax.Inlines.LinkInline link && link.IsImage)
            {
                hasImages = true;
                ProcessImage(link, imageReferences);
            }
        }

        if (hasImages)
        {
            return;
        }

        // Check if paragraph contains inline math; if so, route to math-aware processing
        if (paragraph.Inline != null && paragraph.Inline.OfType<MathInline>().Any())
        {
            ProcessParagraphWithMath(paragraph);
            return;
        }

        // Process as plain text
        var text = ExtractText(paragraph);
        if (!string.IsNullOrWhiteSpace(text))
        {
            _wordGenerator.AddParagraph(text, new ParagraphStyle());
        }
    }

    /// <summary>
    /// Processes a paragraph that may contain MathInline nodes, building interleaved
    /// text runs and OfficeMath elements preserving source order.
    /// </summary>
    /// <remarks>
    /// Walks the paragraph's inline elements in order:
    /// <list type="bullet">
    /// <item><c>LiteralInline</c> → <see cref="TextMathSegment"/></item>
    /// <item><c>MathInline</c> → <see cref="InlineMathSegment"/> with OMML (or null OMML on failure)</item>
    /// <item>Other inlines (CodeInline, EmphasisInline, LinkInline) → <see cref="TextMathSegment"/> using their text content</item>
    /// </list>
    /// On conversion failure (or if no converter is available), creates an <see cref="InlineMathSegment"/>
    /// with null OMML and the original LaTeX as fallback. Logs a warning on conversion failure.
    /// </remarks>
    private void ProcessParagraphWithMath(ParagraphBlock paragraph)
    {
        var segments = new List<MathParagraphSegment>();

        if (paragraph.Inline == null)
        {
            return;
        }

        foreach (var inline in paragraph.Inline)
        {
            switch (inline)
            {
                case MathInline mathInline:
                {
                    var latex = mathInline.Content.ToString();

                    if (_ommlConverter == null)
                    {
                        _logger.LogWarning($"OMML converter not available; emitting inline LaTeX as fallback: {latex}");
                        segments.Add(new InlineMathSegment(null, latex));
                        break;
                    }

                    var omml = _ommlConverter.ConvertToOmml(latex, displayMode: false);

                    if (omml != null)
                    {
                        segments.Add(new InlineMathSegment(omml, latex));
                    }
                    else
                    {
                        _logger.LogWarning($"Failed to convert inline math LaTeX to OMML, using fallback. LaTeX: {latex}");
                        segments.Add(new InlineMathSegment(null, latex));
                    }

                    break;
                }

                case LiteralInline literal:
                {
                    var text = literal.Content.ToString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        segments.Add(new TextMathSegment(text));
                    }
                    break;
                }

                case CodeInline codeInline:
                {
                    var text = codeInline.Content;
                    if (!string.IsNullOrEmpty(text))
                    {
                        segments.Add(new TextMathSegment(text));
                    }
                    break;
                }

                case EmphasisInline emphasisInline:
                {
                    var text = ExtractInlineText(emphasisInline);
                    if (!string.IsNullOrEmpty(text))
                    {
                        segments.Add(new TextMathSegment(text));
                    }
                    break;
                }

                case LinkInline linkInline:
                {
                    // Use the link's text content (not the URL)
                    var text = linkInline.FirstChild is LiteralInline linkLiteral
                        ? linkLiteral.Content.ToString()
                        : ExtractInlineText(linkInline);
                    if (!string.IsNullOrEmpty(text))
                    {
                        segments.Add(new TextMathSegment(text));
                    }
                    break;
                }

                default:
                {
                    // For any other inline type, try to extract text content
                    if (inline is ContainerInline container)
                    {
                        var text = ExtractInlineText(container);
                        if (!string.IsNullOrEmpty(text))
                        {
                            segments.Add(new TextMathSegment(text));
                        }
                    }
                    break;
                }
            }
        }

        if (segments.Count > 0)
        {
            _wordGenerator.AddParagraphWithMath(segments);
        }
    }

    /// <summary>
    /// Emits any math expressions that fall within the given paragraph's source span, using the
    /// images rendered in task 9.1 (or the literal LaTeX source as a fallback when a render failed).
    /// </summary>
    /// <remarks>
    /// Math expressions were extracted from the RAW markdown content with absolute
    /// <see cref="MathExpression.Start"/>/<see cref="MathExpression.Length"/> offsets into
    /// <see cref="_markdownContent"/>. Markdig exposes each block's source range via
    /// <c>paragraph.Span</c>, so we associate an expression with a paragraph when its opening
    /// delimiter falls inside the paragraph span.
    ///
    /// Behavior:
    /// <list type="bullet">
    /// <item>No math in span: returns <c>false</c> so the caller keeps the existing text behavior.</item>
    /// <item>The paragraph is entirely a single block expression: emits a centered image (Req 7.3),
    /// or the literal LaTeX source as a paragraph when the render failed (Req 8.1).</item>
    /// <item>Otherwise (inline math interleaved with text): builds ordered segments and emits them via
    /// <see cref="IWordDocumentGenerator.AddParagraphWithInlineImages"/> (Req 7.4), using a text-segment
    /// fallback for any expression that failed to render (Req 8.1).</item>
    /// </list>
    /// </remarks>
    /// <returns><c>true</c> if the paragraph contained math and was emitted here; otherwise <c>false</c>.</returns>
    private bool TryProcessParagraphMath(ParagraphBlock paragraph)
    {
        if (_renderedMath.Count == 0 || string.IsNullOrEmpty(_markdownContent))
        {
            return false;
        }

        var span = paragraph.Span;
        var spanStart = span.Start;
        var spanEnd = span.End; // inclusive

        // Defensive: ignore malformed/empty spans rather than risk an out-of-range slice.
        if (spanStart < 0 || spanEnd < spanStart || spanEnd >= _markdownContent.Length)
        {
            return false;
        }

        // Expressions whose opening delimiter falls within this paragraph's source span, in order.
        var mathInSpan = _renderedMath
            .Where(rm => rm.Expression.Start >= spanStart && rm.Expression.Start <= spanEnd)
            .OrderBy(rm => rm.Expression.Start)
            .ToList();

        if (mathInSpan.Count == 0)
        {
            return false; // No math here; let the caller use the normal text path.
        }

        // Case 1: the paragraph's non-whitespace content IS entirely a single block expression.
        // Emit it as its own standalone, horizontally centered image (treated as block).
        if (mathInSpan.Count == 1 && mathInSpan[0].Expression.Kind == MathKind.Block)
        {
            var expr = mathInSpan[0].Expression;
            var before = SafeSlice(spanStart, expr.Start - spanStart);
            var after = SafeSlice(expr.Start + expr.Length, (spanEnd + 1) - (expr.Start + expr.Length));

            if (string.IsNullOrWhiteSpace(before) && string.IsNullOrWhiteSpace(after))
            {
                EmitBlockMath(mathInSpan[0]);
                return true;
            }
        }

        // Case 2: inline math (possibly several, possibly mixed with surrounding text). Build an
        // ordered list of text + inline-image segments by slicing the raw markdown for the gaps.
        var segments = BuildParagraphSegments(spanStart, spanEnd, mathInSpan);
        _wordGenerator.AddParagraphWithInlineImages(segments, new ParagraphStyle());
        return true;
    }

    /// <summary>
    /// Emits a block math expression as a standalone, horizontally centered image (Req 7.3).
    /// When the expression failed to render (no image path) the original LaTeX source is emitted
    /// as a plain paragraph instead (Req 8.1).
    /// </summary>
    private void EmitBlockMath(RenderedMath rendered)
    {
        var expr = rendered.Expression;

        if (rendered.RenderedImagePath != null && File.Exists(rendered.RenderedImagePath))
        {
            try
            {
                _wordGenerator.AddImage(
                    rendered.RenderedImagePath,
                    new ImageOptions { Alignment = HorizontalAlignment.Center });
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to embed block math image: {rendered.RenderedImagePath}", ex);
                // Fall through to the literal-source fallback below.
            }
        }

        // Req 8.1 — failed render: emit the original LaTeX source as a paragraph.
        _wordGenerator.AddParagraph(expr.Latex, new ParagraphStyle());
    }

    /// <summary>
    /// Builds the ordered <see cref="ParagraphSegment"/> list for a paragraph that contains inline
    /// math. Walks the paragraph's source span emitting a <see cref="TextSegment"/> for each gap of
    /// surrounding text (sliced directly from the raw markdown) and an <see cref="InlineImageSegment"/>
    /// for each rendered expression, in source order. A failed expression falls back to a
    /// <see cref="TextSegment"/> carrying its original LaTeX source (Req 8.1).
    /// </summary>
    private List<ParagraphSegment> BuildParagraphSegments(int spanStart, int spanEnd, List<RenderedMath> mathInSpan)
    {
        var segments = new List<ParagraphSegment>();
        var cursor = spanStart;

        foreach (var rendered in mathInSpan)
        {
            var expr = rendered.Expression;

            // Surrounding (non-math) text between the cursor and this expression's opening delimiter.
            if (expr.Start > cursor)
            {
                var gap = SafeSlice(cursor, expr.Start - cursor);
                if (gap.Length > 0)
                {
                    segments.Add(new TextSegment(gap));
                }
            }

            // The expression itself: an inline image when rendered, otherwise the literal LaTeX source.
            if (rendered.RenderedImagePath != null && File.Exists(rendered.RenderedImagePath))
            {
                segments.Add(new InlineImageSegment(rendered.RenderedImagePath));
            }
            else
            {
                segments.Add(new TextSegment(expr.Latex));
            }

            // Advance past the full delimited expression span.
            cursor = System.Math.Max(cursor, expr.Start + expr.Length);
        }

        // Trailing surrounding text after the last expression.
        if (cursor <= spanEnd)
        {
            var tail = SafeSlice(cursor, (spanEnd + 1) - cursor);
            if (tail.Length > 0)
            {
                segments.Add(new TextSegment(tail));
            }
        }

        return segments;
    }

    /// <summary>
    /// Slices <see cref="_markdownContent"/> safely, clamping to its bounds and returning an empty
    /// string for non-positive or out-of-range ranges.
    /// </summary>
    private string SafeSlice(int start, int length)
    {
        if (start < 0 || length <= 0 || start >= _markdownContent.Length)
        {
            return string.Empty;
        }

        if (start + length > _markdownContent.Length)
        {
            length = _markdownContent.Length - start;
        }

        return _markdownContent.Substring(start, length);
    }

    private void ProcessImage(Markdig.Syntax.Inlines.LinkInline link, List<ImageReference> imageReferences)
    {
        var imageRef = imageReferences.FirstOrDefault(ir => ir.OriginalPath == link.Url);

        if (imageRef?.ResolvedPath != null && File.Exists(imageRef.ResolvedPath))
        {
            try
            {
                _wordGenerator.AddImage(imageRef.ResolvedPath, new ImageOptions());
            }
            catch (FileNotFoundException ex)
            {
                _logger.LogWarning($"Image file not found: {imageRef.ResolvedPath}", ex);
                _wordGenerator.AddParagraph($"[Image not found: {imageRef.OriginalPath}]", new ParagraphStyle());
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogWarning($"Access denied to image file: {imageRef.ResolvedPath}", ex);
                _wordGenerator.AddParagraph($"[Image access denied: {imageRef.OriginalPath}]", new ParagraphStyle());
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Failed to embed image: {imageRef.ResolvedPath}", ex);
                _wordGenerator.AddParagraph($"[Image error: {imageRef.OriginalPath} - {ex.Message}]", new ParagraphStyle());
            }
        }
        else
        {
            var altText = !string.IsNullOrEmpty(imageRef?.AltText) ? $" (alt: {imageRef.AltText})" : "";
            _wordGenerator.AddParagraph($"[Image not found: {link.Url}{altText}]", new ParagraphStyle());
            _logger.LogWarning($"Image file not found or could not be resolved: {link.Url}");
        }
    }

    private void ProcessCodeBlock(FencedCodeBlock codeBlock, List<MermaidBlock> mermaidBlocks)
    {
        var language = codeBlock.Info ?? string.Empty;

        if (language.Equals("mermaid", StringComparison.OrdinalIgnoreCase))
        {
            var codeBlockLineNumber = codeBlock.Line + 1; // Convert to 1-based
            _logger.LogInformation($"Processing Mermaid code block at line {codeBlockLineNumber}");
            
            // Find the corresponding rendered Mermaid block by matching line numbers
            // Both are now 1-based line numbers
            var mermaidBlock = mermaidBlocks.FirstOrDefault(mb => mb.LineNumber == codeBlockLineNumber);
            
            _logger.LogInformation($"Found mermaid block: {mermaidBlock != null}, RenderedImagePath: {mermaidBlock?.RenderedImagePath ?? "null"}");
            _logger.LogInformation($"Available mermaid blocks: {string.Join(", ", mermaidBlocks.Select(mb => $"Line {mb.LineNumber}"))}");
            
            if (mermaidBlock?.RenderedImagePath != null)
            {
                var fileExists = File.Exists(mermaidBlock.RenderedImagePath);
                _logger.LogInformation($"File exists check: {fileExists} for path: {mermaidBlock.RenderedImagePath}");
            }

            if (mermaidBlock?.RenderedImagePath != null && File.Exists(mermaidBlock.RenderedImagePath))
            {
                try
                {
                    _logger.LogInformation($"Attempting to add image: {mermaidBlock.RenderedImagePath}");
                    _wordGenerator.AddImage(mermaidBlock.RenderedImagePath, new ImageOptions());
                    _logger.LogInformation("Image added successfully");
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"Failed to embed Mermaid diagram: {ex.Message}", ex);
                    _wordGenerator.AddParagraph($"[Mermaid diagram error: {ex.Message}]", new ParagraphStyle());
                    // Include the original code for reference
                    _wordGenerator.AddCodeBlock(mermaidBlock.Code, "mermaid");
                }
            }
            else if (mermaidBlock?.ErrorMessage != null)
            {
                _logger.LogDebug($"Mermaid block has error message: {mermaidBlock.ErrorMessage}");
                // Display the specific error message
                _wordGenerator.AddParagraph($"[{mermaidBlock.ErrorMessage}]", new ParagraphStyle());
                // Include the original code for reference
                _wordGenerator.AddCodeBlock(mermaidBlock.Code, "mermaid");
            }
            else
            {
                _logger.LogWarning($"Mermaid diagram rendering failed - no rendered path or file doesn't exist");
                _wordGenerator.AddParagraph("[Mermaid diagram rendering failed]", new ParagraphStyle());
                // Try to include the original code if available
                if (mermaidBlock != null)
                {
                    _wordGenerator.AddCodeBlock(mermaidBlock.Code, "mermaid");
                }
            }
        }
        else
        {
            // Regular code block
            var code = ExtractCodeBlockText(codeBlock);
            _wordGenerator.AddCodeBlock(code, language);
        }
    }

    private void ProcessList(ListBlock list)
    {
        var listData = new ListData();
        ExtractListItems(list, listData.Items, 0);
        _wordGenerator.AddList(listData, list.IsOrdered);
    }

    private void ExtractListItems(ListBlock list, List<ListItem> items, int level)
    {
        foreach (var item in list)
        {
            if (item is ListItemBlock listItem)
            {
                var text = ExtractText(listItem);
                items.Add(new ListItem { Text = text, Level = level });

                // Check for nested lists
                foreach (var child in listItem)
                {
                    if (child is ListBlock nestedList)
                    {
                        ExtractListItems(nestedList, items, level + 1);
                    }
                }
            }
        }
    }

    private void ProcessTable(Markdig.Extensions.Tables.Table table)
    {
        var tableData = new TableData();

        foreach (var row in table)
        {
            if (row is Markdig.Extensions.Tables.TableRow tableRow)
            {
                var cells = new List<string>();
                foreach (var cell in tableRow)
                {
                    if (cell is Markdig.Extensions.Tables.TableCell tableCell)
                    {
                        cells.Add(ExtractText(tableCell));
                    }
                }

                if (tableRow.IsHeader)
                {
                    tableData.Headers = cells;
                }
                else
                {
                    tableData.Rows.Add(cells);
                }
            }
        }

        _wordGenerator.AddTable(tableData);
        _tablesProcessed++;
    }

    private void ProcessQuote(QuoteBlock quote)
    {
        var text = ExtractText(quote);
        _wordGenerator.AddBlockquote(text);
    }

    /// <summary>
    /// Processes a MathBlock AST node: converts to OMML and emits as a centered equation,
    /// or falls back to italic text on failure.
    /// </summary>
    private void ProcessMathBlock(MathBlock mathBlock)
    {
        var latex = mathBlock.Lines.ToString().Trim();

        if (string.IsNullOrWhiteSpace(latex))
        {
            return;
        }

        // If no OMML converter is available, fall back to italic text directly
        if (_ommlConverter == null)
        {
            _logger.LogWarning($"OMML converter not available; emitting LaTeX as italic fallback: {latex}");
            _wordGenerator.AddParagraph(latex, new ParagraphStyle { IsItalic = true });
            return;
        }

        var omml = _ommlConverter.ConvertToOmml(latex, displayMode: true);

        if (omml != null)
        {
            _wordGenerator.AddMathEquation(omml, displayMode: true);
        }
        else
        {
            _logger.LogWarning($"Failed to convert block math LaTeX to OMML, emitting italic fallback. LaTeX: {latex}");
            _wordGenerator.AddParagraph(latex, new ParagraphStyle { IsItalic = true });
        }
    }

    private string ExtractText(Block block)
    {
        if (block is LeafBlock leafBlock && leafBlock.Inline != null)
        {
            return ExtractInlineText(leafBlock.Inline);
        }

        if (block is ContainerBlock container)
        {
            var texts = new List<string>();
            foreach (var child in container)
            {
                texts.Add(ExtractText(child));
            }
            return string.Join(" ", texts.Where(t => !string.IsNullOrWhiteSpace(t)));
        }

        return string.Empty;
    }

    private string ExtractInlineText(Markdig.Syntax.Inlines.ContainerInline inline)
    {
        var texts = new List<string>();
        foreach (var child in inline)
        {
            if (child is Markdig.Syntax.Inlines.LiteralInline literal)
            {
                texts.Add(literal.Content.ToString());
            }
            else if (child is Markdig.Syntax.Inlines.CodeInline codeInline)
            {
                texts.Add(codeInline.Content);
            }
            else if (child is Markdig.Syntax.Inlines.ContainerInline container)
            {
                texts.Add(ExtractInlineText(container));
            }
        }
        return string.Join("", texts);
    }

    private string ExtractCodeBlockText(FencedCodeBlock codeBlock)
    {
        return codeBlock.Lines.ToString();
    }

    /// <summary>
    /// Normalizes non-standard bracket math delimiters to $$ format before parsing.
    /// Converts block math in the format:
    /// <code>
    /// [
    /// E = mc^2
    /// ]
    /// </code>
    /// To standard $$ delimiters:
    /// <code>
    /// $$
    /// E = mc^2
    /// $$
    /// </code>
    /// Only matches when the opening [ and closing ] are on their own lines.
    /// Standard $...$ or $$...$$ delimiters pass through unchanged.
    /// </summary>
    internal string NormalizeBracketMathDelimiters(string markdownContent)
    {
        if (string.IsNullOrEmpty(markdownContent))
            return markdownContent;

        return Regex.Replace(
            markdownContent,
            @"^\[\s*\n([\s\S]*?)\n\s*\]\s*$",
            "$$$$\n$1\n$$$$",
            RegexOptions.Multiline);
    }

    private void ReportProgress(
        IProgress<ExportProgress>? progress,
        int percentComplete,
        string operation,
        ExportStage stage)
    {
        progress?.Report(new ExportProgress
        {
            PercentComplete = percentComplete,
            CurrentOperation = operation,
            Stage = stage
        });
    }

    private void CleanupTemporaryFiles()
    {
        if (_temporaryFiles.Count == 0)
        {
            return;
        }

        _logger.LogDebug($"Cleaning up {_temporaryFiles.Count} temporary file(s)");

        foreach (var tempFile in _temporaryFiles)
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                    _logger.Log(LogLevel.Debug, $"Deleted temporary file: {tempFile}");
                }
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Warning, $"Failed to delete temporary file: {tempFile}", ex);
            }
        }

        _temporaryFiles.Clear();
    }

    /// <summary>
    /// Pairs a detected <see cref="MathExpression"/> with the result of rendering it to an
    /// image during export. Consumed by document generation (task 9.2) to emit the rendered
    /// image when available, or fall back to the literal LaTeX source text when rendering failed.
    /// </summary>
    public sealed class RenderedMath
    {
        public RenderedMath(MathExpression expression)
        {
            Expression = expression ?? throw new ArgumentNullException(nameof(expression));
        }

        /// <summary>The detected math expression (kind, inner LaTeX, source position).</summary>
        public MathExpression Expression { get; }

        /// <summary>
        /// The path to the rendered PNG image, or <c>null</c> when rendering failed and the
        /// literal LaTeX source should be used as a fallback.
        /// </summary>
        public string? RenderedImagePath { get; set; }

        /// <summary>
        /// A description of the rendering failure, or <c>null</c> when the expression rendered
        /// successfully.
        /// </summary>
        public string? ErrorMessage { get; set; }
    }
}
