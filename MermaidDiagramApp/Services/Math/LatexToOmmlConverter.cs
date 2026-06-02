using System;
using System.IO;
using System.Xml;
using System.Xml.Xsl;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services.Math;

/// <summary>
/// Converts LaTeX math expressions to Office Math Markup Language (OMML) elements
/// that can be inserted directly into Word documents via OpenXML SDK.
/// 
/// Pipeline: LaTeX → MathML (via LatexToMathML library) → OMML (via Microsoft's MML2OMML.xsl)
/// </summary>
public class LatexToOmmlConverter
{
    private readonly XslCompiledTransform _mml2OmmlTransform;
    private readonly ILogger _logger;

    public LatexToOmmlConverter(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _mml2OmmlTransform = new XslCompiledTransform();

        // Load the MML2OMML.xsl stylesheet from the bundled Assets folder.
        var xslPath = Path.Combine(AppEnvironment.AssetsPath, "MML2OMML.xsl");
        if (File.Exists(xslPath))
        {
            try
            {
                var settings = new XsltSettings(enableDocumentFunction: true, enableScript: false);
                _mml2OmmlTransform.Load(xslPath, settings, new XmlUrlResolver());
                _logger.LogInformation($"Loaded MML2OMML.xsl from {xslPath}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to load MML2OMML.xsl: {ex.Message}", ex);
            }
        }
        else
        {
            _logger.LogWarning($"MML2OMML.xsl not found at {xslPath}. Math equations will fall back to text.");
        }
    }

    /// <summary>
    /// Converts a LaTeX expression to an OMML XML string suitable for insertion
    /// into a Word document's paragraph as an OfficeMath element.
    /// </summary>
    /// <param name="latex">The LaTeX expression (without delimiters).</param>
    /// <param name="displayMode">True for block/display math, false for inline.</param>
    /// <returns>The OMML XML string, or null if conversion failed.</returns>
    public string? ConvertToOmml(string latex, bool displayMode)
    {
        if (string.IsNullOrWhiteSpace(latex))
        {
            return null;
        }

        try
        {
            // Step 1: LaTeX → MathML
            string mathml;
            try
            {
                var converter = new LatexToMathML.LatexMathToMathMLConverter();
                converter.Convert(latex);
                mathml = converter.Output;
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"LaTeX to MathML conversion failed for: {latex}. Error: {ex.Message}");
                return null;
            }

            if (string.IsNullOrWhiteSpace(mathml))
            {
                _logger.LogWarning($"LaTeX to MathML produced empty output for: {latex}");
                return null;
            }

            // Step 2: MathML → OMML via XSL transform
            string omml;
            try
            {
                using var mathmlReader = XmlReader.Create(new StringReader(mathml));
                using var ommlWriter = new StringWriter();
                using var xmlWriter = XmlWriter.Create(ommlWriter, new XmlWriterSettings
                {
                    OmitXmlDeclaration = true,
                    ConformanceLevel = ConformanceLevel.Fragment
                });

                _mml2OmmlTransform.Transform(mathmlReader, xmlWriter);
                omml = ommlWriter.ToString();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"MathML to OMML transform failed for: {latex}. Error: {ex.Message}");
                return null;
            }

            if (string.IsNullOrWhiteSpace(omml))
            {
                _logger.LogWarning($"MathML to OMML produced empty output for: {latex}");
                return null;
            }

            return omml;
        }
        catch (Exception ex)
        {
            _logger.LogError($"Unexpected error converting LaTeX to OMML: {ex.Message}", ex);
            return null;
        }
    }
}
