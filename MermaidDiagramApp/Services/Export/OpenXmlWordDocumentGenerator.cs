using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MermaidDiagramApp.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using M = DocumentFormat.OpenXml.Math;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// Generates Word documents using the Open XML SDK.
/// </summary>
public class OpenXmlWordDocumentGenerator : IWordDocumentGenerator
{
    private WordprocessingDocument? _document;
    private Body? _body;
    private string? _outputPath;
    private int _imageCounter = 0;
    private int _listCounter = 0;

    /// <summary>
    /// Creates a new Word document at the specified path.
    /// </summary>
    public void CreateDocument(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path cannot be null or empty.", nameof(outputPath));

        _outputPath = outputPath;

        try
        {
            // Create the document
            _document = WordprocessingDocument.Create(outputPath, WordprocessingDocumentType.Document);

            // Add main document part
            var mainPart = _document.AddMainDocumentPart();
            mainPart.Document = new Document();
            _body = mainPart.Document.AppendChild(new Body());
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException($"Access denied when creating document at '{outputPath}'. The file may be open in another program or you may not have write permissions.", ex);
        }
        catch (IOException ex)
        {
            throw new IOException($"I/O error when creating document at '{outputPath}': {ex.Message}", ex);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to create Word document at '{outputPath}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Adds a heading to the document.
    /// </summary>
    public void AddHeading(string text, int level)
    {
        if (_body == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        if (level < 1 || level > 6)
            throw new ArgumentOutOfRangeException(nameof(level), "Heading level must be between 1 and 6.");

        var paragraph = new Paragraph();
        var paragraphProperties = new ParagraphProperties();
        var paragraphStyleId = new ParagraphStyleId { Val = $"Heading{level}" };
        paragraphProperties.AppendChild(paragraphStyleId);
        paragraph.AppendChild(paragraphProperties);

        var run = new Run();
        var runProperties = new RunProperties();
        runProperties.AppendChild(new Bold());
        runProperties.AppendChild(new FontSize { Val = GetHeadingFontSize(level).ToString() });
        run.AppendChild(runProperties);
        run.AppendChild(new Text(text));

        paragraph.AppendChild(run);
        _body.AppendChild(paragraph);
    }

    /// <summary>
    /// Adds a paragraph to the document with optional styling.
    /// </summary>
    public void AddParagraph(string text, ParagraphStyle style)
    {
        if (_body == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        var paragraph = new Paragraph();
        var run = new Run();
        var runProperties = new RunProperties();

        if (style.IsBold)
            runProperties.AppendChild(new Bold());

        if (style.IsItalic)
            runProperties.AppendChild(new Italic());

        if (style.IsCode)
        {
            runProperties.AppendChild(new RunFonts { Ascii = "Courier New", HighAnsi = "Courier New" });
            runProperties.AppendChild(new Shading
            {
                Val = ShadingPatternValues.Clear,
                Color = "auto",
                Fill = "F0F0F0"
            });
        }
        else if (!string.IsNullOrEmpty(style.FontFamily))
        {
            runProperties.AppendChild(new RunFonts { Ascii = style.FontFamily, HighAnsi = style.FontFamily });
        }

        if (style.FontSize > 0)
            runProperties.AppendChild(new FontSize { Val = (style.FontSize * 2).ToString() }); // Half-points

        run.AppendChild(runProperties);
        run.AppendChild(new Text(text) { Space = SpaceProcessingModeValues.Preserve });

        paragraph.AppendChild(run);
        _body.AppendChild(paragraph);
    }

    /// <summary>
    /// Adds an image to the document.
    /// </summary>
    public void AddImage(string imagePath, ImageOptions options)
    {
        if (_body == null || _document == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        if (string.IsNullOrWhiteSpace(imagePath))
            throw new ArgumentException("Image path cannot be null or empty.", nameof(imagePath));

        if (!File.Exists(imagePath))
            throw new FileNotFoundException($"Image file not found: {imagePath}", imagePath);

        try
        {
            var mainPart = _document.MainDocumentPart!;

            // Determine image part type
            var imagePartType = GetImagePartType(imagePath);
            var imagePart = mainPart.AddImagePart(imagePartType);

            // Load image data
            try
            {
                using (var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    imagePart.FeedData(stream);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new UnauthorizedAccessException($"Access denied when reading image file: {imagePath}", ex);
            }
            catch (IOException ex)
            {
                throw new IOException($"I/O error when reading image file: {imagePath}", ex);
            }

            // Get image dimensions
            var (width, height) = GetImageDimensions(imagePath);

            // Validate dimensions
            if (width <= 0 || height <= 0)
            {
                throw new InvalidOperationException($"Invalid image dimensions ({width}x{height}) for file: {imagePath}");
            }

            // Scale image if needed
            if (options.MaintainAspectRatio)
            {
                var scale = System.Math.Min(
                    (double)options.MaxWidth / width,
                    (double)options.MaxHeight / height
                );

                if (scale < 1.0)
                {
                    width = (int)(width * scale);
                    height = (int)(height * scale);
                }
            }
            else
            {
                width = System.Math.Min(width, options.MaxWidth);
                height = System.Math.Min(height, options.MaxHeight);
            }

            // Convert pixels to EMUs (English Metric Units)
            var widthEmus = width * 9525;
            var heightEmus = height * 9525;

            _imageCounter++;
            var relationshipId = mainPart.GetIdOfPart(imagePart);

            // Create the image element
            var element = CreateImageElement(relationshipId, widthEmus, heightEmus, $"Image{_imageCounter}");

            var paragraph = new Paragraph(new Run(element));

            // Apply alignment
            if (options.Alignment != HorizontalAlignment.Left)
            {
                var paragraphProperties = new ParagraphProperties();
                var justification = new Justification
                {
                    Val = options.Alignment == HorizontalAlignment.Center
                        ? JustificationValues.Center
                        : JustificationValues.Right
                };
                paragraphProperties.AppendChild(justification);
                paragraph.InsertAt(paragraphProperties, 0);
            }

            _body.AppendChild(paragraph);
        }
        catch (FileNotFoundException)
        {
            // Re-throw FileNotFoundException as-is
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            // Re-throw UnauthorizedAccessException as-is
            throw;
        }
        catch (IOException)
        {
            // Re-throw IOException as-is
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to add image to document: {imagePath}. {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Adds a paragraph composed of ordered text and inline image segments.
    /// Text segments are rendered as styled runs and image segments are embedded
    /// inline (as <see cref="Drawing"/> runs) within the same paragraph, preserving
    /// their source order. A missing or unreadable image path gracefully degrades to
    /// a literal text run instead of throwing.
    /// </summary>
    public void AddParagraphWithInlineImages(IReadOnlyList<ParagraphSegment> segments, ParagraphStyle style)
    {
        if (_body == null || _document == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        var paragraph = new Paragraph();

        if (segments != null)
        {
            foreach (var segment in segments)
            {
                switch (segment)
                {
                    case TextSegment textSegment:
                        paragraph.AppendChild(CreateStyledTextRun(textSegment.Text ?? string.Empty, style));
                        break;

                    case InlineImageSegment imageSegment:
                        paragraph.AppendChild(CreateInlineImageRun(imageSegment.ImagePath, style));
                        break;

                    // Unknown/None segment types are skipped safely.
                    default:
                        break;
                }
            }
        }

        _body.AppendChild(paragraph);
    }

    /// <summary>
    /// Adds a table to the document.
    /// </summary>
    public void AddTable(TableData tableData)
    {
        if (_body == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        var table = new Table();

        // Table properties
        var tableProperties = new TableProperties();
        var tableBorders = new TableBorders(
            new TopBorder { Val = BorderValues.Single, Size = 4 },
            new BottomBorder { Val = BorderValues.Single, Size = 4 },
            new LeftBorder { Val = BorderValues.Single, Size = 4 },
            new RightBorder { Val = BorderValues.Single, Size = 4 },
            new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 },
            new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 }
        );
        tableProperties.AppendChild(tableBorders);
        table.AppendChild(tableProperties);

        // Add header row if present
        if (tableData.HasHeaderRow && tableData.Headers.Count > 0)
        {
            var headerRow = new TableRow();
            foreach (var header in tableData.Headers)
            {
                var cell = CreateTableCell(header, true);
                headerRow.AppendChild(cell);
            }
            table.AppendChild(headerRow);
        }

        // Add data rows
        foreach (var row in tableData.Rows)
        {
            var tableRow = new TableRow();
            foreach (var cellText in row)
            {
                var cell = CreateTableCell(cellText, false);
                tableRow.AppendChild(cell);
            }
            table.AppendChild(tableRow);
        }

        _body.AppendChild(table);
    }

    /// <summary>
    /// Adds a list to the document.
    /// </summary>
    public void AddList(ListData listData, bool ordered)
    {
        if (_body == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        _listCounter++;
        var abstractNumId = _listCounter;
        var numId = _listCounter;

        // Create numbering definitions if they don't exist
        EnsureNumberingDefinitions(abstractNumId, numId, ordered);

        // Add list items
        foreach (var item in listData.Items)
        {
            AddListItem(item, numId, ordered);
        }
    }

    /// <summary>
    /// Adds a code block to the document.
    /// </summary>
    public void AddCodeBlock(string code, string language)
    {
        if (_body == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        var paragraph = new Paragraph();
        var paragraphProperties = new ParagraphProperties();

        // Add shading for code block background
        var shading = new Shading
        {
            Val = ShadingPatternValues.Clear,
            Color = "auto",
            Fill = "F5F5F5"
        };
        paragraphProperties.AppendChild(shading);

        // Add borders
        var paragraphBorders = new ParagraphBorders(
            new TopBorder { Val = BorderValues.Single, Size = 4, Color = "CCCCCC" },
            new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "CCCCCC" },
            new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "CCCCCC" },
            new RightBorder { Val = BorderValues.Single, Size = 4, Color = "CCCCCC" }
        );
        paragraphProperties.AppendChild(paragraphBorders);

        // Add spacing
        var spacingBetweenLines = new SpacingBetweenLines { Before = "100", After = "100" };
        paragraphProperties.AppendChild(spacingBetweenLines);

        paragraph.AppendChild(paragraphProperties);

        // Split code into lines and add each line
        var lines = code.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        for (int i = 0; i < lines.Length; i++)
        {
            var run = new Run();
            var runProperties = new RunProperties();
            runProperties.AppendChild(new RunFonts { Ascii = "Courier New", HighAnsi = "Courier New" });
            runProperties.AppendChild(new FontSize { Val = "20" }); // 10pt
            run.AppendChild(runProperties);
            run.AppendChild(new Text(lines[i]) { Space = SpaceProcessingModeValues.Preserve });

            paragraph.AppendChild(run);

            // Add line break except for the last line
            if (i < lines.Length - 1)
            {
                paragraph.AppendChild(new Run(new Break()));
            }
        }

        _body.AppendChild(paragraph);
    }

    /// <summary>
    /// Adds a blockquote to the document.
    /// </summary>
    public void AddBlockquote(string text)
    {
        if (_body == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        var paragraph = new Paragraph();
        var paragraphProperties = new ParagraphProperties();

        // Add left indentation for blockquote
        var indentation = new Indentation { Left = "720", Right = "720" }; // 0.5 inch on each side
        paragraphProperties.AppendChild(indentation);

        // Add left border for visual distinction
        var paragraphBorders = new ParagraphBorders(
            new LeftBorder { Val = BorderValues.Single, Size = 12, Color = "CCCCCC" }
        );
        paragraphProperties.AppendChild(paragraphBorders);

        // Add spacing
        var spacingBetweenLines = new SpacingBetweenLines { Before = "100", After = "100" };
        paragraphProperties.AppendChild(spacingBetweenLines);

        paragraph.AppendChild(paragraphProperties);

        // Add the text with italic styling
        var run = new Run();
        var runProperties = new RunProperties();
        runProperties.AppendChild(new Italic());
        runProperties.AppendChild(new Color { Val = "666666" }); // Gray text
        run.AppendChild(runProperties);
        run.AppendChild(new Text(text) { Space = SpaceProcessingModeValues.Preserve });

        paragraph.AppendChild(run);
        _body.AppendChild(paragraph);
    }

    /// <summary>
    /// Adds a native Office Math equation to the document by parsing OMML XML.
    /// </summary>
    /// <summary>
    /// Adds a paragraph containing interleaved text runs and inline OfficeMath elements.
    /// </summary>
    /// <param name="segments">Ordered segments: text strings and OMML XML strings.</param>
    public void AddParagraphWithMath(IReadOnlyList<MathParagraphSegment> segments)
    {
        if (_body == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        var paragraph = new Paragraph();

        if (segments != null)
        {
            foreach (var segment in segments)
            {
                switch (segment)
                {
                    case TextMathSegment textSegment:
                        var textRun = new Run();
                        textRun.AppendChild(new RunProperties());
                        textRun.AppendChild(new Text(textSegment.Text) { Space = SpaceProcessingModeValues.Preserve });
                        paragraph.AppendChild(textRun);
                        break;

                    case InlineMathSegment mathSegment:
                        if (mathSegment.OmmlXml != null)
                        {
                            try
                            {
                                var officeMath = ParseOmmlToOfficeMath(mathSegment.OmmlXml);
                                paragraph.AppendChild(officeMath);
                            }
                            catch
                            {
                                // XML parsing failed — fall back to italic text run
                                paragraph.AppendChild(CreateItalicFallbackRun(mathSegment.LatexFallback));
                            }
                        }
                        else
                        {
                            // No OMML available — emit LaTeX as italic fallback
                            paragraph.AppendChild(CreateItalicFallbackRun(mathSegment.LatexFallback));
                        }
                        break;

                    default:
                        break;
                }
            }
        }

        _body.AppendChild(paragraph);
    }

    /// <summary>
    /// Creates an italic text run for use as a math fallback.
    /// </summary>
    private static Run CreateItalicFallbackRun(string text)
    {
        var run = new Run();
        var runProperties = new RunProperties();
        runProperties.AppendChild(new Italic());
        run.AppendChild(runProperties);
        run.AppendChild(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    public void AddMathEquation(string ommlXml, bool displayMode)
    {
        if (_body == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        if (string.IsNullOrWhiteSpace(ommlXml))
            return;

        try
        {
            // Parse the OMML XML string into an OfficeMath element.
            // The converter output may be a raw <m:oMath> element or inner OMML content.
            // We wrap it in a proper <m:oMath> if it doesn't already start with one.
            var officeMath = ParseOmmlToOfficeMath(ommlXml);

            // Force eager parsing to detect invalid XML content now rather than at Save() time.
            // Accessing FirstChild triggers full XML deserialization of the InnerXml.
            _ = officeMath.FirstChild;

            if (displayMode)
            {
                // Block math: wrap in <m:oMathPara> inside a centered paragraph
                var paragraph = new Paragraph();

                var paragraphProperties = new ParagraphProperties();
                paragraphProperties.AppendChild(new Justification { Val = JustificationValues.Center });
                paragraph.AppendChild(paragraphProperties);

                var officeMathParagraph = new M.Paragraph();
                officeMathParagraph.AppendChild(officeMath);
                paragraph.AppendChild(officeMathParagraph);

                _body.AppendChild(paragraph);
            }
            else
            {
                // Inline math: insert <m:oMath> directly in a paragraph
                var paragraph = new Paragraph();
                paragraph.AppendChild(officeMath);
                _body.AppendChild(paragraph);
            }
        }
        catch (Exception ex)
        {
            // If OMML parsing/insertion fails, fall back to plain text run
            System.Diagnostics.Debug.WriteLine($"Failed to insert OMML equation: {ex.Message}");
            var fallbackText = SanitizeForXml(ommlXml.Length <= 100
                ? ommlXml
                : ommlXml.Substring(0, 100) + "...");
            _body.AppendChild(new Paragraph(new Run(new Text(fallbackText))));
        }
    }

    /// <summary>
    /// Sanitizes a string by removing characters that are invalid in XML 1.0.
    /// XML 1.0 allows: #x9 | #xA | #xD | [#x20-#xD7FF] | [#xE000-#xFFFD] | [#x10000-#x10FFFF]
    /// </summary>
    private static string SanitizeForXml(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        return new string(input.Where(c =>
            c == 0x9 || c == 0xA || c == 0xD ||
            (c >= 0x20 && c <= 0xD7FF) ||
            (c >= 0xE000 && c <= 0xFFFD)).ToArray());
    }

    /// <summary>
    /// Parses an OMML XML string into an OfficeMath element.
    /// Handles cases where the XML is a complete <m:oMath> element or just inner content.
    /// </summary>
    private M.OfficeMath ParseOmmlToOfficeMath(string ommlXml)
    {
        const string mathNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/math";

        // Wrap the OMML in a container element with the proper namespace for parsing
        var wrappedXml = $"<m:oMath xmlns:m=\"{mathNamespace}\">{ommlXml}</m:oMath>";

        // If the ommlXml already contains a complete <m:oMath> element, try to parse it directly first
        var trimmedXml = ommlXml.TrimStart();
        if (trimmedXml.StartsWith("<m:oMath", StringComparison.OrdinalIgnoreCase) ||
            trimmedXml.StartsWith("<oMath", StringComparison.OrdinalIgnoreCase))
        {
            // Add namespace declaration if not present
            var xmlToParse = ommlXml;
            if (!xmlToParse.Contains("xmlns:m="))
            {
                xmlToParse = xmlToParse.Replace("<m:oMath", $"<m:oMath xmlns:m=\"{mathNamespace}\"");
            }

            try
            {
                var officeMath = new M.OfficeMath(xmlToParse);
                return officeMath;
            }
            catch
            {
                // Fall through to wrapped parsing
            }
        }

        // Parse as wrapped content - the OMML content becomes children of the oMath element
        return new M.OfficeMath(wrappedXml);
    }

    /// <summary>
    /// Saves the document to disk.
    /// </summary>
    public void Save()
    {
        if (_document == null)
            throw new InvalidOperationException("Document not created. Call CreateDocument first.");

        try
        {
            _document.Save();
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException($"Access denied when saving document to '{_outputPath}'. The file may be open in another program.", ex);
        }
        catch (IOException ex)
        {
            throw new IOException($"I/O error when saving document to '{_outputPath}': {ex.Message}", ex);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to save Word document to '{_outputPath}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Disposes the document and releases resources.
    /// </summary>
    public void Dispose()
    {
        try
        {
            _document?.Dispose();
        }
        catch (Exception)
        {
            // Suppress exceptions during disposal to prevent masking original errors
        }
        finally
        {
            _document = null;
            _body = null;
        }
    }

    // Helper methods

    private string GetHeadingFontSize(int level)
    {
        return level switch
        {
            1 => "32", // 16pt
            2 => "26", // 13pt
            3 => "24", // 12pt
            4 => "22", // 11pt
            5 => "22", // 11pt
            6 => "22", // 11pt
            _ => "22"
        };
    }

    private PartTypeInfo GetImagePartType(string imagePath)
    {
        var extension = Path.GetExtension(imagePath).ToLowerInvariant();
        return extension switch
        {
            ".png" => ImagePartType.Png,
            ".jpg" or ".jpeg" => ImagePartType.Jpeg,
            ".gif" => ImagePartType.Gif,
            ".bmp" => ImagePartType.Bmp,
            ".tif" or ".tiff" => ImagePartType.Tiff,
            _ => ImagePartType.Png
        };
    }

    private (int width, int height) GetImageDimensions(string imagePath)
    {
        try
        {
            using var image = System.Drawing.Image.FromFile(imagePath);
            return (image.Width, image.Height);
        }
        catch
        {
            // Default dimensions if we can't read the image
            return (600, 400);
        }
    }

    private Run CreateStyledTextRun(string text, ParagraphStyle style)
    {
        var run = new Run();
        var runProperties = new RunProperties();

        if (style.IsBold)
            runProperties.AppendChild(new Bold());

        if (style.IsItalic)
            runProperties.AppendChild(new Italic());

        if (style.IsCode)
        {
            runProperties.AppendChild(new RunFonts { Ascii = "Courier New", HighAnsi = "Courier New" });
            runProperties.AppendChild(new Shading
            {
                Val = ShadingPatternValues.Clear,
                Color = "auto",
                Fill = "F0F0F0"
            });
        }
        else if (!string.IsNullOrEmpty(style.FontFamily))
        {
            runProperties.AppendChild(new RunFonts { Ascii = style.FontFamily, HighAnsi = style.FontFamily });
        }

        if (style.FontSize > 0)
            runProperties.AppendChild(new FontSize { Val = (style.FontSize * 2).ToString() }); // Half-points

        run.AppendChild(runProperties);
        // Preserve spacing so the gap between text and inline images is retained.
        run.AppendChild(new Text(text) { Space = SpaceProcessingModeValues.Preserve });

        return run;
    }

    private Run CreateInlineImageRun(string imagePath, ParagraphStyle style)
    {
        // Fallback (Req 8.1): a missing/empty path degrades to literal text rather than throwing.
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return CreateStyledTextRun(imagePath ?? string.Empty, style);
        }

        try
        {
            var mainPart = _document!.MainDocumentPart!;

            // Add the image part and feed the file data.
            var imagePartType = GetImagePartType(imagePath);
            var imagePart = mainPart.AddImagePart(imagePartType);
            using (var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                imagePart.FeedData(stream);
            }

            // Embed inline math images at their intrinsic size (px -> EMU).
            var (width, height) = GetImageDimensions(imagePath);
            if (width <= 0 || height <= 0)
            {
                throw new InvalidOperationException($"Invalid image dimensions ({width}x{height}) for file: {imagePath}");
            }

            var widthEmus = width * 9525L;
            var heightEmus = height * 9525L;

            _imageCounter++;
            var relationshipId = mainPart.GetIdOfPart(imagePart);

            var element = CreateImageElement(relationshipId, widthEmus, heightEmus, $"Image{_imageCounter}");
            return new Run(element);
        }
        catch (Exception)
        {
            // Fallback (Req 8.1): if embedding fails, degrade to literal text rather than throwing.
            return CreateStyledTextRun(imagePath, style);
        }
    }

    private Drawing CreateImageElement(string relationshipId, long widthEmus, long heightEmus, string imageName)
    {
        var element = new Drawing(
            new DW.Inline(
                new DW.Extent { Cx = widthEmus, Cy = heightEmus },
                new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
                new DW.DocProperties { Id = (uint)_imageCounter, Name = imageName },
                new DW.NonVisualGraphicFrameDrawingProperties(
                    new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = 0U, Name = imageName },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relationshipId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = widthEmus, Cy = heightEmus }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }))
                    )
                    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" })
            )
            {
                DistanceFromTop = 0U,
                DistanceFromBottom = 0U,
                DistanceFromLeft = 0U,
                DistanceFromRight = 0U
            });

        return element;
    }

    private TableCell CreateTableCell(string text, bool isHeader)
    {
        var cell = new TableCell();

        var paragraph = new Paragraph();
        var run = new Run();
        var runProperties = new RunProperties();

        if (isHeader)
        {
            runProperties.AppendChild(new Bold());
        }

        run.AppendChild(runProperties);
        run.AppendChild(new Text(text));
        paragraph.AppendChild(run);
        cell.AppendChild(paragraph);

        // Cell properties
        var cellProperties = new TableCellProperties();
        var cellShading = new Shading
        {
            Val = ShadingPatternValues.Clear,
            Color = "auto",
            Fill = isHeader ? "D9D9D9" : "FFFFFF"
        };
        cellProperties.AppendChild(cellShading);
        cell.AppendChild(cellProperties);

        return cell;
    }

    private void AddListItem(ListItem item, int numId, bool ordered)
    {
        var paragraph = new Paragraph();
        var paragraphProperties = new ParagraphProperties();

        var numberingProperties = new NumberingProperties();
        numberingProperties.AppendChild(new NumberingLevelReference { Val = item.Level });
        numberingProperties.AppendChild(new NumberingId { Val = numId });
        paragraphProperties.AppendChild(numberingProperties);

        // Indentation is handled by the numbering definition's PreviousParagraphProperties,
        // so we don't set explicit indentation here to avoid conflicts.

        paragraph.AppendChild(paragraphProperties);

        var run = new Run(new Text(item.Text));
        paragraph.AppendChild(run);

        _body!.AppendChild(paragraph);

        // Add nested items
        foreach (var nestedItem in item.NestedItems)
        {
            AddListItem(nestedItem, numId, ordered);
        }
    }

    private void EnsureNumberingDefinitions(int abstractNumId, int numId, bool ordered)
    {
        if (_document?.MainDocumentPart == null)
            return;

        var numberingPart = _document.MainDocumentPart.NumberingDefinitionsPart;
        if (numberingPart == null)
        {
            numberingPart = _document.MainDocumentPart.AddNewPart<NumberingDefinitionsPart>();
            numberingPart.Numbering = new Numbering();
        }

        var numbering = numberingPart.Numbering;

        // Create abstract numbering definition
        var abstractNum = new AbstractNum { AbstractNumberId = abstractNumId };

        // Unique Nsid prevents Word from merging separate list definitions
        var nsidValue = string.Format("{0:X8}", 10000 + abstractNumId);
        abstractNum.AppendChild(new Nsid { Val = nsidValue });
        abstractNum.AppendChild(new MultiLevelType { Val = MultiLevelValues.HybridMultilevel });

        for (int i = 0; i < 9; i++)
        {
            var level = new Level { LevelIndex = i };
            level.AppendChild(new StartNumberingValue { Val = 1 });

            if (ordered)
            {
                level.AppendChild(new NumberingFormat { Val = NumberFormatValues.Decimal });
                level.AppendChild(new LevelText { Val = $"%{i + 1}." });
            }
            else
            {
                level.AppendChild(new NumberingFormat { Val = NumberFormatValues.Bullet });
                level.AppendChild(new LevelText { Val = "\uF0B7" });
                // Use Symbol font which maps F0B7 to the standard bullet character
                var numberingSymbolRunProperties = new NumberingSymbolRunProperties();
                numberingSymbolRunProperties.AppendChild(new RunFonts { Ascii = "Symbol", HighAnsi = "Symbol", Hint = FontTypeHintValues.Default });
                level.AppendChild(numberingSymbolRunProperties);
            }

            level.AppendChild(new LevelJustification { Val = LevelJustificationValues.Left });

            var previousParagraphProperties = new PreviousParagraphProperties();
            previousParagraphProperties.AppendChild(new Indentation
            {
                Left = ((i + 1) * 720).ToString(),
                Hanging = "360"
            });
            level.AppendChild(previousParagraphProperties);

            abstractNum.AppendChild(level);
        }

        // Insert AbstractNum before any NumberingInstance elements (OpenXML schema requirement)
        var firstNumberingInstance = numbering.Elements<NumberingInstance>().FirstOrDefault();
        if (firstNumberingInstance != null)
        {
            numbering.InsertBefore(abstractNum, firstNumberingInstance);
        }
        else
        {
            numbering.AppendChild(abstractNum);
        }

        // Create numbering instance
        var numberingInstance = new NumberingInstance { NumberID = numId };
        numberingInstance.AppendChild(new AbstractNumId { Val = abstractNumId });

        // Only add LevelOverride for ordered lists to force restart at 1
        if (ordered)
        {
            for (int i = 0; i < 9; i++)
            {
                var levelOverride = new LevelOverride { LevelIndex = i };
                levelOverride.AppendChild(new StartOverrideNumberingValue { Val = 1 });
                numberingInstance.AppendChild(levelOverride);
            }
        }

        numbering.AppendChild(numberingInstance);
    }
}
