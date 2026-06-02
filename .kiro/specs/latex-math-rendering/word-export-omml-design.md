# Design Addendum: Word Export with Native OMML Equations

## Problem

The current Word export shows math expressions as raw LaTeX text (e.g., `\left(\frac{1}{2}\right)^2`) which is unreadable to end users. The WebView2 screenshot approach failed because the shared preview WebView captures the entire viewport rather than isolating the math element.

## Solution: LaTeX → MathML → OMML Pipeline

Convert LaTeX math to Word's native **Office Math Markup Language (OMML)** format. This produces real, editable, properly formatted equations in Word — identical to what you'd create with Word's built-in equation editor.

### Pipeline

```
LaTeX source → LatexToMathML (NuGet) → MathML XML → MML2OMML.xsl (XSLT) → OMML XML → OpenXML SDK → Word document
```

### Components

| Step | Tool | Input | Output |
|---|---|---|---|
| 1. Parse LaTeX | `LatexToMathML` NuGet 1.0.0.1 | `\frac{1}{2}` | `<math xmlns="..."><mfrac>...</mfrac></math>` |
| 2. Transform to OMML | `MML2OMML.xsl` (Microsoft's XSL, bundled) | MathML XML | OMML XML (`<m:oMath>...</m:oMath>`) |
| 3. Insert into document | OpenXML SDK (already referenced) | OMML XML string | Native Word equation in the paragraph |

### New Dependencies

- **NuGet**: `LatexToMathML` 1.0.0.1 (.NET Standard 2.0, pure C#, no native deps)
- **Bundled asset**: `MML2OMML.xsl` — Microsoft's official MathML-to-OMML stylesheet (ships with Office, ~50KB, redistributable)

### Architecture Changes

```mermaid
graph TD
    A[MarkdownToWordExportService] --> B[Normalize brackets to $$]
    B --> C[MathExpressionExtractor finds expressions]
    C --> D[NEW: ILatexToOmmlConverter]
    D --> E[LatexToMathML: LaTeX → MathML]
    E --> F[XslCompiledTransform: MathML → OMML]
    F --> G[Parse OMML XML string]
    G --> H[OpenXmlWordDocumentGenerator.AddMathEquation]
    H --> I[Insert OfficeMath element into paragraph/body]
```

### New Interface

```csharp
namespace MermaidDiagramApp.Services.Export;

public interface ILatexToOmmlConverter
{
    /// <summary>
    /// Converts a LaTeX math expression to an OMML (Office Math) XML element
    /// suitable for insertion into a Word document via OpenXML SDK.
    /// Returns null if conversion fails (caller falls back to literal text).
    /// </summary>
    string? ConvertToOmml(string latex, bool displayMode);
}
```

### Implementation: `LatexToOmmlConverter`

```csharp
public class LatexToOmmlConverter : ILatexToOmmlConverter
{
    private readonly XslCompiledTransform _mml2omml;

    public LatexToOmmlConverter()
    {
        _mml2omml = new XslCompiledTransform();
        var xslPath = Path.Combine(AppEnvironment.AssetsPath, "MML2OMML.xsl");
        _mml2omml.Load(xslPath);
    }

    public string? ConvertToOmml(string latex, bool displayMode)
    {
        // Step 1: LaTeX → MathML using LatexToMathML library
        var mathml = LatexToMathMLConverter.Convert(latex);

        // Step 2: MathML → OMML using Microsoft's XSL transform
        using var input = new StringReader(mathml);
        using var xmlReader = XmlReader.Create(input);
        using var output = new StringWriter();
        _mml2omml.Transform(xmlReader, null, output);

        return output.ToString();
    }
}
```

### Word Generator Change

Add to `IWordDocumentGenerator`:
```csharp
void AddMathEquation(string ommlXml, bool displayMode);
```

`OpenXmlWordDocumentGenerator` implementation:
- Parse the OMML XML string into an `OfficeMath` element
- For block (display) math: append as its own `Paragraph` containing the `OfficeMath`
- For inline math: append the `OfficeMath` element within the current paragraph's runs

### Export Service Change

In `ProcessParagraph` (or the math emission path), instead of emitting text:
- Call `_ommlConverter.ConvertToOmml(expression.Latex, displayMode)`
- If successful: call `_wordGenerator.AddMathEquation(omml, displayMode)`
- If conversion fails: fall back to literal LaTeX text (existing behavior)

### Fallback Strategy

The `LatexToMathML` library handles common LaTeX math but may not support every command. When conversion fails:
1. Log the failure with the LaTeX source
2. Emit the LaTeX as plain text (current behavior)
3. Continue with the rest of the document

This graceful degradation means the export never fails — it just shows raw LaTeX for unsupported expressions.

## Tasks

1. Add `LatexToMathML` NuGet package to the project
2. Bundle `MML2OMML.xsl` in Assets (obtain from Office installation or the meTypeset GitHub repo)
3. Create `ILatexToOmmlConverter` interface and `LatexToOmmlConverter` implementation
4. Add `AddMathEquation(string ommlXml, bool displayMode)` to `IWordDocumentGenerator` and implement in `OpenXmlWordDocumentGenerator`
5. Wire the converter into `MarkdownToWordExportService` — replace the text-substitution approach with OMML insertion
6. Register in DI, construct in `MainWindow.MarkdownToWord.cs`
7. Test with the math workbook file
8. Republish portable build

## Expected Result

The exported Word document will show properly formatted equations:
- `\frac{1}{2}` → displays as a proper fraction with horizontal bar
- `\left(\frac{1}{2}\right)^2` → displays as (½)² with proper sizing
- `\sqrt{64}` → displays with a proper radical sign
- All equations are editable in Word's equation editor
