using System.IO;
using System.Xml;
using System.Xml.Xsl;
using Xunit;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;
using Moq;

namespace MermaidDiagramApp.Tests.Services.Math;

/// <summary>
/// Unit tests for the LaTeX to OMML conversion pipeline verifying that supported
/// mathematical constructs produce valid OMML output.
/// 
/// The conversion pipeline is: LaTeX → MathML → OMML (via MML2OMML.xsl XSLT transform).
/// 
/// These tests validate the MathML → OMML XSLT transform stage with hand-crafted MathML
/// representations of each supported LaTeX construct (fractions, roots, superscripts,
/// subscripts, Greek letters, n-ary operators, matrices). This verifies that the OMML
/// conversion produces correct, non-empty output for all supported mathematical structures.
/// 
/// Additionally, tests verify the converter's error handling for edge cases (empty input,
/// null input, invalid LaTeX).
/// 
/// Requirements validated: 3.1, 3.2, 3.3, 3.4, 3.5, 3.6
/// </summary>
public class LatexToOmmlConverterTests
{
    private readonly LatexToOmmlConverter _converter;
    private readonly Mock<ILogger> _mockLogger;
    private readonly XslCompiledTransform _xslt;

    public LatexToOmmlConverterTests()
    {
        _mockLogger = new Mock<ILogger>();
        _converter = new LatexToOmmlConverter(_mockLogger.Object);

        // Load the XSLT for direct MathML → OMML testing
        _xslt = new XslCompiledTransform();
        var xslPath = Path.Combine(AppEnvironment.AssetsPath, "MML2OMML.xsl");
        _xslt.Load(xslPath, new XsltSettings(true, true), new XmlUrlResolver());
    }

    /// <summary>
    /// Transforms MathML to OMML using the MML2OMML.xsl stylesheet — the same
    /// transform used by LatexToOmmlConverter in production.
    /// </summary>
    private string TransformMathMlToOmml(string mathml)
    {
        using var inputReader = new StringReader(mathml);
        using var xmlReader = XmlReader.Create(inputReader, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null
        });
        using var outputWriter = new StringWriter();
        using var xmlWriter = XmlWriter.Create(outputWriter, new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            ConformanceLevel = ConformanceLevel.Fragment
        });

        _xslt.Transform(xmlReader, xmlWriter);
        return outputWriter.ToString();
    }

    // =========================================================================
    // Requirement 3.1: Fractions (\frac{a}{b})
    // =========================================================================

    [Fact]
    public void Transform_Fraction_ProducesOmmlWithFractionElement()
    {
        // MathML equivalent of \frac{a}{b}
        var mathml = "<math xmlns='http://www.w3.org/1998/Math/MathML'><mfrac><mi>a</mi><mi>b</mi></mfrac></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:f>", omml);
        Assert.Contains("<m:num>", omml);
        Assert.Contains("<m:den>", omml);
    }

    [Fact]
    public void Transform_NestedFraction_ProducesOmmlWithNestedFractions()
    {
        // MathML equivalent of \frac{1}{\frac{2}{3}}
        var mathml = "<math xmlns='http://www.w3.org/1998/Math/MathML'><mfrac><mn>1</mn><mfrac><mn>2</mn><mn>3</mn></mfrac></mfrac></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:f>", omml);
    }

    [Fact]
    public void Transform_FractionWithExpression_ProducesNonEmptyOmml()
    {
        // MathML equivalent of \frac{x+1}{x-1}
        var mathml = @"<math xmlns='http://www.w3.org/1998/Math/MathML'>
            <mfrac>
                <mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow>
                <mrow><mi>x</mi><mo>-</mo><mn>1</mn></mrow>
            </mfrac></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:f>", omml);
    }

    // =========================================================================
    // Requirement 3.2: Square roots (\sqrt{x}) and nth roots (\sqrt[n]{x})
    // =========================================================================

    [Fact]
    public void Transform_SquareRoot_ProducesOmmlWithRadicalElement()
    {
        // MathML equivalent of \sqrt{x}
        var mathml = "<math xmlns='http://www.w3.org/1998/Math/MathML'><msqrt><mi>x</mi></msqrt></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:rad>", omml);
    }

    [Fact]
    public void Transform_NthRoot_ProducesOmmlWithRadicalAndDegree()
    {
        // MathML equivalent of \sqrt[n]{x}
        var mathml = "<math xmlns='http://www.w3.org/1998/Math/MathML'><mroot><mi>x</mi><mi>n</mi></mroot></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:rad>", omml);
        Assert.Contains("<m:deg>", omml);
    }

    [Fact]
    public void Transform_CubeRoot_ProducesOmmlWithRadicalAndDegree()
    {
        // MathML equivalent of \sqrt[3]{x+1}
        var mathml = @"<math xmlns='http://www.w3.org/1998/Math/MathML'>
            <mroot><mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow><mn>3</mn></mroot></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:rad>", omml);
        Assert.Contains("<m:deg>", omml);
    }

    // =========================================================================
    // Requirement 3.3: Superscripts (x^2) and Subscripts (x_i)
    // =========================================================================

    [Fact]
    public void Transform_Superscript_ProducesOmmlWithSuperscriptElement()
    {
        // MathML equivalent of x^2
        var mathml = "<math xmlns='http://www.w3.org/1998/Math/MathML'><msup><mi>x</mi><mn>2</mn></msup></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:sSup>", omml);
    }

    [Fact]
    public void Transform_Subscript_ProducesOmmlWithSubscriptElement()
    {
        // MathML equivalent of x_i
        var mathml = "<math xmlns='http://www.w3.org/1998/Math/MathML'><msub><mi>x</mi><mi>i</mi></msub></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:sSub>", omml);
    }

    [Fact]
    public void Transform_SuperscriptAndSubscript_ProducesOmmlWithSubSupElement()
    {
        // MathML equivalent of x_i^2
        var mathml = "<math xmlns='http://www.w3.org/1998/Math/MathML'><msubsup><mi>x</mi><mi>i</mi><mn>2</mn></msubsup></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:sSubSup>", omml);
    }

    // =========================================================================
    // Requirement 3.4: Greek Letters
    // =========================================================================

    [Theory]
    [InlineData("\u03B1")]  // alpha (α)
    [InlineData("\u03B2")]  // beta (β)
    [InlineData("\u03B3")]  // gamma (γ)
    [InlineData("\u03B4")]  // delta (δ)
    [InlineData("\u03C0")]  // pi (π)
    [InlineData("\u03C3")]  // sigma (σ)
    [InlineData("\u03C9")]  // omega (ω)
    [InlineData("\u03B8")]  // theta (θ)
    [InlineData("\u03BB")]  // lambda (λ)
    [InlineData("\u03BC")]  // mu (μ)
    [InlineData("\u03B6")]  // zeta (ζ)
    [InlineData("\u03B7")]  // eta (η)
    [InlineData("\u03D5")]  // phi (ϕ)
    [InlineData("\u03F5")]  // epsilon (ϵ)
    public void Transform_GreekLetter_ProducesOmmlContainingUnicodeCharacter(string greekChar)
    {
        // MathML for a Greek letter identifier
        var mathml = $"<math xmlns='http://www.w3.org/1998/Math/MathML'><mi>{greekChar}</mi></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains(greekChar, omml);
    }

    [Theory]
    [InlineData("\u0393")]  // Gamma (Γ)
    [InlineData("\u0394")]  // Delta (Δ)
    [InlineData("\u03A3")]  // Sigma (Σ)
    [InlineData("\u03A0")]  // Pi (Π)
    [InlineData("\u03A9")]  // Omega (Ω)
    public void Transform_UppercaseGreekLetter_ProducesOmmlContainingUnicodeCharacter(string greekChar)
    {
        var mathml = $"<math xmlns='http://www.w3.org/1998/Math/MathML'><mi>{greekChar}</mi></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains(greekChar, omml);
    }

    // =========================================================================
    // Requirement 3.5: N-ary Operators (sum, product, integral)
    // =========================================================================

    [Fact]
    public void Transform_Summation_ProducesOmmlWithNaryElement()
    {
        // MathML equivalent of \sum_{i=0}^{n} i
        var mathml = @"<math xmlns='http://www.w3.org/1998/Math/MathML'>
            <munderover><mo>&#x2211;</mo><mrow><mi>i</mi><mo>=</mo><mn>0</mn></mrow><mi>n</mi></munderover>
            <mi>i</mi></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:nary>", omml);
    }

    [Fact]
    public void Transform_Product_ProducesOmmlWithNaryElement()
    {
        // MathML equivalent of \prod_{i=1}^{n} i
        var mathml = @"<math xmlns='http://www.w3.org/1998/Math/MathML'>
            <munderover><mo>&#x220F;</mo><mrow><mi>i</mi><mo>=</mo><mn>1</mn></mrow><mi>n</mi></munderover>
            <mi>i</mi></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:nary>", omml);
    }

    [Fact]
    public void Transform_Integral_ProducesOmmlWithNaryElement()
    {
        // MathML equivalent of \int_{0}^{1} x dx
        var mathml = @"<math xmlns='http://www.w3.org/1998/Math/MathML'>
            <msubsup><mo>&#x222B;</mo><mn>0</mn><mn>1</mn></msubsup>
            <mi>x</mi><mspace width='0.16667em'/><mi>d</mi><mi>x</mi></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:nary>", omml);
    }

    [Fact]
    public void Transform_SummationWithoutLimits_ProducesNonEmptyOmml()
    {
        // MathML equivalent of \sum x_i (no underover, just operator)
        var mathml = @"<math xmlns='http://www.w3.org/1998/Math/MathML'>
            <mo>&#x2211;</mo><msub><mi>x</mi><mi>i</mi></msub></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
    }

    // =========================================================================
    // Requirement 3.6: Matrices
    // =========================================================================

    [Fact]
    public void Transform_Matrix_ProducesOmmlWithMatrixElement()
    {
        // MathML equivalent of \begin{matrix} a & b \\ c & d \end{matrix}
        var mathml = @"<math xmlns='http://www.w3.org/1998/Math/MathML'>
            <mtable>
                <mtr><mtd><mi>a</mi></mtd><mtd><mi>b</mi></mtd></mtr>
                <mtr><mtd><mi>c</mi></mtd><mtd><mi>d</mi></mtd></mtr>
            </mtable></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:m>", omml);
        Assert.Contains("<m:mr>", omml);
    }

    [Fact]
    public void Transform_ParenthesizedMatrix_ProducesOmmlWithMatrixElement()
    {
        // MathML equivalent of \begin{pmatrix} 1 & 0 \\ 0 & 1 \end{pmatrix}
        var mathml = @"<math xmlns='http://www.w3.org/1998/Math/MathML'>
            <mrow><mo>(</mo>
            <mtable>
                <mtr><mtd><mn>1</mn></mtd><mtd><mn>0</mn></mtd></mtr>
                <mtr><mtd><mn>0</mn></mtd><mtd><mn>1</mn></mtd></mtr>
            </mtable>
            <mo>)</mo></mrow></math>";

        var omml = TransformMathMlToOmml(mathml);

        Assert.NotNull(omml);
        Assert.NotEmpty(omml);
        Assert.Contains("<m:m>", omml);
    }

    // =========================================================================
    // Converter error handling (edge cases)
    // =========================================================================

    [Fact]
    public void ConvertToOmml_EmptyInput_ReturnsNull()
    {
        var result = _converter.ConvertToOmml("", displayMode: true);
        Assert.Null(result);
    }

    [Fact]
    public void ConvertToOmml_WhitespaceInput_ReturnsNull()
    {
        var result = _converter.ConvertToOmml("   ", displayMode: true);
        Assert.Null(result);
    }

    [Fact]
    public void ConvertToOmml_NullInput_ReturnsNull()
    {
        var result = _converter.ConvertToOmml(null!, displayMode: true);
        Assert.Null(result);
    }

    [Fact]
    public void ConvertToOmml_InvalidLatex_DoesNotThrow()
    {
        var exception = Record.Exception(() => _converter.ConvertToOmml(@"\invalidcommand{}{}", displayMode: true));
        Assert.Null(exception);
    }

    [Fact]
    public void ConvertToOmml_DisplayModeTrue_HandlesEmptyInput()
    {
        var result = _converter.ConvertToOmml("", displayMode: true);
        Assert.Null(result);
    }

    [Fact]
    public void ConvertToOmml_DisplayModeFalse_HandlesEmptyInput()
    {
        var result = _converter.ConvertToOmml("", displayMode: false);
        Assert.Null(result);
    }
}
