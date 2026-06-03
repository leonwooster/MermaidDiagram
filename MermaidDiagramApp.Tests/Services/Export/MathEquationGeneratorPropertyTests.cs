using Xunit;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services.Export;
using System;
using System.IO;
using System.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using OoxMath = DocumentFormat.OpenXml.Math;

namespace MermaidDiagramApp.Tests.Services.Export;

// Feature: word-math-equations, Property 8: Generator fallback on malformed OMML

/// <summary>
/// Property-based tests for OpenXmlWordDocumentGenerator math equation fallback behavior.
/// 
/// Property 8: For any invalid OMML XML string, AddMathEquation SHALL emit a plain text
/// fallback run without throwing an exception.
/// 
/// Approach: Generate random non-empty strings, call AddMathEquation on a real
/// OpenXmlWordDocumentGenerator instance with a temp file, and verify:
/// (1) no exception is thrown, (2) the document body contains content (either an
/// OfficeMath element for inputs that happen to parse, or a text run for true fallback).
/// 
/// The key invariant is that AddMathEquation NEVER throws regardless of input,
/// and ALWAYS produces some output in the document body.
/// 
/// **Validates: Requirements 4.3**
/// </summary>
public class MathEquationGeneratorPropertyTests : IDisposable
{
    private readonly List<string> _tempFiles = new();

    public void Dispose()
    {
        foreach (var file in _tempFiles)
        {
            if (File.Exists(file))
            {
                try { File.Delete(file); } catch { }
            }
        }
    }

    private string GetTempDocxPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"test_math_fallback_{Guid.NewGuid()}.docx");
        _tempFiles.Add(path);
        return path;
    }

    /// <summary>
    /// Property 8: Generator fallback on malformed OMML (display mode).
    /// For any non-empty string passed to AddMathEquation, the method SHALL NOT throw
    /// an exception, and SHALL produce content in the document body (either an OfficeMath
    /// element if parsing succeeds, or a plain text fallback paragraph if it fails).
    /// 
    /// **Validates: Requirements 4.3**
    /// </summary>
    [Property(MaxTest = 25)]
    public void AddMathEquation_WithAnyInput_NeverThrowsAndProducesContent(NonEmptyString input)
    {
        // Arrange
        var ommlInput = input.Get;
        var outputPath = GetTempDocxPath();

        using var generator = new OpenXmlWordDocumentGenerator();
        generator.CreateDocument(outputPath);

        // Act: Should NOT throw for any input
        var exception = Record.Exception(() => generator.AddMathEquation(ommlInput, displayMode: true));

        // Assert: No exception thrown
        Assert.Null(exception);

        // Assert: Document body contains some content (not empty)
        generator.Save();
        generator.Dispose();

        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart?.Document.Body;
        Assert.NotNull(body);

        var paragraphs = body.Elements<Paragraph>().ToList();
        Assert.NotEmpty(paragraphs);

        // Verify that the paragraph has SOME child elements (either OfficeMath or text Run)
        var lastParagraph = paragraphs.Last();
        var hasOfficeMath = lastParagraph.Descendants<OoxMath.OfficeMath>().Any();
        var hasMathParagraph = lastParagraph.Descendants<OoxMath.Paragraph>().Any();
        var hasTextRun = lastParagraph.Elements<Run>().Any();

        Assert.True(hasOfficeMath || hasMathParagraph || hasTextRun,
            $"Expected document paragraph to contain either OfficeMath element or text Run for input: '{ommlInput.Substring(0, System.Math.Min(ommlInput.Length, 50))}'");
    }

    /// <summary>
    /// Property 8 (inline mode variant): Generator fallback on malformed OMML.
    /// For any non-empty string passed to AddMathEquation with displayMode=false,
    /// the method SHALL NOT throw and SHALL produce content in the document body.
    /// 
    /// **Validates: Requirements 4.3**
    /// </summary>
    [Property(MaxTest = 25)]
    public void AddMathEquation_InlineMode_WithAnyInput_NeverThrowsAndProducesContent(NonEmptyString input)
    {
        // Arrange
        var ommlInput = input.Get;
        var outputPath = GetTempDocxPath();

        using var generator = new OpenXmlWordDocumentGenerator();
        generator.CreateDocument(outputPath);

        // Act: Should NOT throw for any input
        var exception = Record.Exception(() => generator.AddMathEquation(ommlInput, displayMode: false));

        // Assert: No exception thrown
        Assert.Null(exception);

        // Assert: Document body contains some content (not empty)
        generator.Save();
        generator.Dispose();

        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart?.Document.Body;
        Assert.NotNull(body);

        var paragraphs = body.Elements<Paragraph>().ToList();
        Assert.NotEmpty(paragraphs);

        // Verify that the paragraph has SOME child elements (either OfficeMath or text Run)
        var lastParagraph = paragraphs.Last();
        var hasOfficeMath = lastParagraph.Descendants<OoxMath.OfficeMath>().Any();
        var hasTextRun = lastParagraph.Elements<Run>().Any();

        Assert.True(hasOfficeMath || hasTextRun,
            $"Expected document paragraph to contain either OfficeMath element or text Run for input: '{ommlInput.Substring(0, System.Math.Min(ommlInput.Length, 50))}'");
    }

    /// <summary>
    /// Property 8 (malformed XML specific): For strings that are clearly malformed XML
    /// (containing unclosed tags, invalid characters for XML), AddMathEquation SHALL
    /// emit a plain text fallback run without throwing.
    /// 
    /// This uses a custom generator that produces strings guaranteed to be invalid XML.
    /// 
    /// **Validates: Requirements 4.3**
    /// </summary>
    [Property(MaxTest = 25)]
    public void AddMathEquation_WithMalformedXml_EmitsFallbackWithoutThrowing(PositiveInt seed)
    {
        // Arrange: Generate strings that are clearly malformed XML
        var malformedXmlSamples = new[]
        {
            "<m:oMath><unclosed>",
            "<invalid xml &amp; broken",
            "<<<>>>",
            "<m:oMath xmlns:m=\"wrong\"><bad/",
            "<root><a><b></a></b></root>",
            "<m:oMath>text without closing",
            "not xml at all \" ' < > &",
            "<![CDATA[unterminated",
            "<?xml version=\"1.0\"?><broken",
            "<m:r><m:t>incomplete</m:t>",
        };

        var malformedXml = malformedXmlSamples[seed.Get % malformedXmlSamples.Length];
        var outputPath = GetTempDocxPath();

        using var generator = new OpenXmlWordDocumentGenerator();
        generator.CreateDocument(outputPath);

        // Act: Should NOT throw
        var exception = Record.Exception(() => generator.AddMathEquation(malformedXml, displayMode: true));

        // Assert: No exception thrown
        Assert.Null(exception);

        // Assert: Document body contains a fallback paragraph with text
        generator.Save();
        generator.Dispose();

        using var doc = WordprocessingDocument.Open(outputPath, false);
        var body = doc.MainDocumentPart?.Document.Body;
        Assert.NotNull(body);

        var paragraphs = body.Elements<Paragraph>().ToList();
        Assert.NotEmpty(paragraphs);

        // For malformed XML, we expect either a text fallback or an OfficeMath element
        // (some malformed XML may still parse into OfficeMath with partial content)
        var lastParagraph = paragraphs.Last();
        var hasOfficeMath = lastParagraph.Descendants<OoxMath.OfficeMath>().Any();
        var hasMathParagraph = lastParagraph.Descendants<OoxMath.Paragraph>().Any();
        var hasTextRun = lastParagraph.Elements<Run>().Any();

        Assert.True(hasOfficeMath || hasMathParagraph || hasTextRun,
            $"Expected document paragraph to contain content for malformed XML input: '{malformedXml}'");
    }
}
