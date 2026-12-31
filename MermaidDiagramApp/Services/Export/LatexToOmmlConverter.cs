using System;
using System.IO;
using System.Xml;
using System.Xml.Xsl;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// Converts LaTeX math expressions to OMML (Office Math Markup Language) for insertion
/// into Word documents as native, editable equations.
/// Pipeline: LaTeX → MathML (via LatexToMathML library) → OMML (via Microsoft's MML2OMML.xsl).
/// </summary>
public class LatexToOmmlConverter
{
    /// <summary>
    /// The compiled MML2OMML.xsl. Compiling the (large) stylesheet is expensive, so it happens on
    /// the first equation conversion — i.e. only when a document with math is exported to Word —
    /// rather than when the export pipeline is created.
    /// </summary>
    private readonly Lazy<XslCompiledTransform> _mml2omml;
    private readonly ILogger _logger;

    public LatexToOmmlConverter(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var xslPath = Path.Combine(AppEnvironment.AssetsPath, "MML2OMML.xsl");

        if (!File.Exists(xslPath))
        {
            _logger.LogError($"MML2OMML.xsl not found at: {xslPath}");
            throw new FileNotFoundException("MML2OMML.xsl stylesheet not found. Math export to Word will not work.", xslPath);
        }

        _mml2omml = new Lazy<XslCompiledTransform>(() =>
        {
            var transform = new XslCompiledTransform();
            transform.Load(xslPath, new XsltSettings(true, true), new XmlUrlResolver());
            _logger.LogInformation("LatexToOmmlConverter loaded MML2OMML.xsl");
            return transform;
        }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Protected constructor for testing. Does not load the XSL stylesheet,
    /// allowing subclasses to override <see cref="ConvertToOmml"/> without
    /// requiring the MML2OMML.xsl file.
    /// </summary>
    protected LatexToOmmlConverter(ILogger logger, bool skipXslLoad)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _mml2omml = new Lazy<XslCompiledTransform>(() => new XslCompiledTransform());
    }

    /// <summary>
    /// Converts a LaTeX math expression to OMML XML suitable for insertion into a Word document.
    /// Returns null if conversion fails (caller should fall back to literal text).
    /// </summary>
    /// <param name="latex">The LaTeX expression (delimiters already stripped).</param>
    /// <param name="displayMode">True for block/display math, false for inline.</param>
    /// <returns>The OMML XML string, or null on failure.</returns>
    public virtual string? ConvertToOmml(string latex, bool displayMode)
    {
        if (string.IsNullOrWhiteSpace(latex))
        {
            return null;
        }

        try
        {
            // Step 1: LaTeX → MathML (using built-in parser)
            var parser = new SimpleLatexToMathMlParser();
            var mathml = parser.Convert(latex);

            if (string.IsNullOrWhiteSpace(mathml))
            {
                _logger.LogWarning($"LaTeX to MathML parser produced empty output for: {latex}");
                return null;
            }

            // Step 2: MathML → OMML via XSL transform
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

            _mml2omml.Value.Transform(xmlReader, xmlWriter);
            var omml = outputWriter.ToString();

            if (string.IsNullOrWhiteSpace(omml))
            {
                _logger.LogWarning($"MML2OMML transform produced empty output for: {latex}");
                return null;
            }

            return omml;
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Failed to convert LaTeX to OMML: {ex.Message}. LaTeX: {latex}");
            return null;
        }
    }
}
