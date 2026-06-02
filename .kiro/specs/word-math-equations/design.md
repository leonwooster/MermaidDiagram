# Design Document: Word Math Equations

## Overview

This design introduces native Office Math (OMML) equation rendering into the existing Markdown-to-Word export pipeline. The current implementation strips math delimiters and emits raw LaTeX as plain text — unreadable in the exported Word document. After this change, both block (`$$...$$`) and inline (`$...$`) math expressions will appear as properly formatted, editable equations in Word's equation editor.

The solution replaces the regex-based delimiter stripping with AST-based math detection using Markdig's Mathematics extension (`MathBlock` / `MathInline` nodes), and routes detected expressions through an existing `LatexToOmmlConverter` (LaTeX → MathML → OMML pipeline) before inserting them into the document via OpenXML SDK.

### Key Design Decisions

1. **AST-first detection** — Math is detected by node type in the Markdig AST rather than regex on raw content. This is more reliable and consistent with how other block types (headings, code blocks, images) are already handled.

2. **Pre-parse delimiter normalization** — Non-standard `[\n...\n]` bracket delimiters are normalized to `$$...$$` *before* Markdig parsing, so the Mathematics extension can produce the correct AST nodes. This keeps the normalizer simple (a single regex pass) and avoids custom Markdig extensions.

3. **Graceful fallback** — Any failure in the LaTeX → MathML → OMML pipeline falls back to emitting the original LaTeX source as italic text. The export never aborts due to a math conversion failure.

4. **No preview changes** — The WebView2 live preview continues to use KaTeX + markdown-it-texmath. The Markdig pipeline changes apply only to the server-side export path.

## Architecture

```mermaid
flowchart TD
    subgraph "Export Pipeline"
        A[Raw Markdown] --> B[Bracket Normalizer]
        B --> C[Markdig Parser<br/>UseAdvancedExtensions]
        C --> D[AST Walk]
        D -->|MathBlock node| E[LatexToOmmlConverter]
        D -->|MathInline node| E
        D -->|Other nodes| F[Existing handlers]
        E -->|Success| G[Word_Generator.AddMathEquation]
        E -->|Failure| H[Fallback: italic text run]
        G --> I[.docx output]
        H --> I
        F --> I
    end

    subgraph "LatexToOmmlConverter Pipeline"
        J[LaTeX string] --> K[LatexToMathML library]
        K --> L[MathML XML]
        L --> M[MML2OMML.xsl Transform]
        M --> N[OMML XML fragment]
    end
```

### Component Interaction Sequence (Block Math)

```mermaid
sequenceDiagram
    participant ES as ExportService
    participant MP as MarkdigParser
    participant LC as LatexToOmmlConverter
    participant WG as WordGenerator

    ES->>ES: Normalize bracket delimiters → $$
    ES->>MP: Parse(normalizedMarkdown)
    MP-->>ES: MarkdownDocument AST
    ES->>ES: Walk AST nodes
    Note over ES: Encounter MathBlock node
    ES->>LC: ConvertToOmml(latex, displayMode=true)
    alt Conversion succeeds
        LC-->>ES: OMML XML string
        ES->>WG: AddMathEquation(omml, displayMode=true)
    else Conversion fails
        LC-->>ES: null
        ES->>ES: Log warning with LaTeX + error
        ES->>WG: AddParagraph(latex, italic style)
    end
```

## Components and Interfaces

### Modified Components

#### 1. MarkdownToWordExportService (Export_Service)

**Changes:**
- Remove the three regex-based math delimiter stripping calls at the top of `ExportToWordAsync`
- Add a single pre-parse normalization step that converts `[\n...\n]` brackets to `$$...$$`
- Add `MathBlock` and `MathInline` case handling in `ProcessBlock` (for block math) and `ProcessParagraph` (for inline math)
- Inject `LatexToOmmlConverter` (already present as optional dependency)

**New method signatures:**
```csharp
/// <summary>
/// Normalizes non-standard bracket math delimiters to $$ format before parsing.
/// </summary>
private string NormalizeBracketMathDelimiters(string markdownContent);

/// <summary>
/// Processes a MathBlock AST node: converts to OMML and emits as centered equation,
/// or falls back to italic text on failure.
/// </summary>
private void ProcessMathBlock(Markdig.Extensions.Mathematics.MathBlock mathBlock);

/// <summary>
/// Processes a paragraph that may contain MathInline nodes, building interleaved
/// text runs and OfficeMath elements.
/// </summary>
private void ProcessParagraphWithMath(ParagraphBlock paragraph);
```

#### 2. OpenXmlWordDocumentGenerator (Word_Generator)

**Changes:**
- Update `AddMathEquation` implementation to properly construct `OfficeMath` elements from OMML XML
- Add `AddParagraphWithMath` method for paragraphs containing interleaved text and inline math

**New method signatures:**
```csharp
/// <summary>
/// Adds a paragraph containing interleaved text runs and inline OfficeMath elements.
/// </summary>
/// <param name="segments">Ordered segments: text strings and OMML XML strings.</param>
void AddParagraphWithMath(IReadOnlyList<MathParagraphSegment> segments);
```

#### 3. MarkdigMarkdownParser

**No changes required.** The pipeline already uses `UseAdvancedExtensions()` which includes the Mathematics extension. The `MathBlock` and `MathInline` nodes are already produced in the AST — the export service simply hasn't been handling them.

### New Data Types

```csharp
/// <summary>
/// Represents a segment in a paragraph that mixes text and inline math.
/// </summary>
public abstract record MathParagraphSegment;

/// <summary>
/// A plain text segment within a math-aware paragraph.
/// </summary>
public sealed record TextMathSegment(string Text) : MathParagraphSegment;

/// <summary>
/// An inline math segment containing OMML XML to be inserted as an OfficeMath element.
/// When OmmlXml is null, the LatexFallback should be emitted as italic text.
/// </summary>
public sealed record InlineMathSegment(string? OmmlXml, string LatexFallback) : MathParagraphSegment;
```

### Existing Components Used As-Is

| Component | Role |
|-----------|------|
| `LatexToOmmlConverter` | LaTeX → MathML → OMML pipeline (already implemented) |
| `LatexToMathML.LatexMathToMathMLConverter` | Third-party library for LaTeX → MathML |
| `MML2OMML.xsl` | Microsoft's official XSLT for MathML → OMML |
| `ILogger` | Logging warnings on conversion failures |

### Components to Remove

| Component | Reason |
|-----------|--------|
| `IMathExpressionExtractor` / `MathExpressionExtractor` | Replaced by Markdig AST-based detection. The regex scanner is no longer needed. |
| `IMathImageRenderer` / WebView2-based math rendering | Replaced by native OMML insertion. No image rendering needed for math. |
| Regex stripping in `ExportToWordAsync` | The three `Regex.Replace` calls that strip `$$`, `$`, and bracket delimiters are removed. |

## Data Models

### AST Node Types (from Markdig)

```csharp
// Markdig.Extensions.Mathematics.MathBlock
// - Inherits from LeafBlock
// - Content accessible via .Lines (StringLineGroup)
// - Represents $$...$$ block math

// Markdig.Extensions.Mathematics.MathInline
// - Inherits from LeafInline
// - Content accessible via .Content (StringSlice)
// - Represents $...$ inline math
```

### OMML Document Structure

When `displayMode = true`, the equation is wrapped in a centered paragraph:
```xml
<w:p>
  <w:pPr><w:jc w:val="center"/></w:pPr>
  <m:oMathPara>
    <m:oMath>
      <!-- OMML content from converter -->
    </m:oMath>
  </m:oMathPara>
</w:p>
```

When inline, the `<m:oMath>` element is inserted directly within the paragraph alongside text runs:
```xml
<w:p>
  <w:r><w:t>The equation </w:t></w:r>
  <m:oMath><!-- OMML content --></m:oMath>
  <w:r><w:t> shows that...</w:t></w:r>
</w:p>
```

### Bracket Normalization Regex

```
Pattern: ^\[\s*\n([\s\S]*?)\n\s*\]\s*$
Flags:   Multiline
Replace: $$\n$1\n$$
```

This converts:
```
[
E = mc^2
]
```
To:
```
$$
E = mc^2
$$
```

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Math node extraction preserves LaTeX content

*For any* Markdown document containing math expressions (block or inline) with arbitrary LaTeX content, when the Export_Service processes the corresponding `MathBlock` or `MathInline` AST node, the LaTeX string passed to the OMML_Converter SHALL be identical to the content between the math delimiters in the source.

**Validates: Requirements 1.1, 2.1**

### Property 2: Display mode routing by node type

*For any* math expression in a Markdown document, if the AST node is a `MathBlock`, the Export_Service SHALL call `AddMathEquation` with `displayMode = true`, and if the node is a `MathInline`, the math SHALL be inserted inline within the current paragraph (not as a separate centered block).

**Validates: Requirements 1.2, 1.3, 2.3**

### Property 3: Paragraph source order preservation

*For any* paragraph containing a mix of N text segments and M inline math expressions, the Export_Service SHALL produce a Word paragraph with exactly N + M segments in the same order as they appear in the source.

**Validates: Requirements 2.2**

### Property 4: Conversion pipeline produces valid OMML for supported constructs

*For any* valid LaTeX expression containing fractions, roots, superscripts, subscripts, or n-ary operators, the OMML_Converter SHALL produce a non-null, non-empty OMML XML string.

**Validates: Requirements 3.1, 3.2, 3.3, 3.5, 3.6**

### Property 5: Conversion failure always falls back to italic LaTeX text

*For any* LaTeX expression where the conversion pipeline fails (at either the MathML or OMML stage), the Export_Service SHALL emit the original LaTeX source as an italic text run, and SHALL NOT abort the export.

**Validates: Requirements 4.1, 4.2, 4.5**

### Property 6: Bracket normalization round-trip

*For any* LaTeX string, wrapping it in the non-standard bracket format (`[\n{latex}\n]`) and applying the normalizer SHALL produce `$$\n{latex}\n$$` with the LaTeX content byte-for-byte identical to the original.

**Validates: Requirements 5.1, 5.2**

### Property 7: Standard delimiters pass through normalization unchanged

*For any* Markdown content using only standard `$...$` or `$$...$$` delimiters, the bracket normalizer SHALL produce output identical to the input.

**Validates: Requirements 5.3**

### Property 8: Generator fallback on malformed OMML

*For any* string passed to `AddMathEquation` that is not valid OMML XML, the Word_Generator SHALL emit a plain text fallback run containing the input (or a prefix thereof) without throwing an exception.

**Validates: Requirements 4.3**

## Error Handling

### Conversion Pipeline Failures

| Stage | Error Source | Handling |
|-------|-------------|----------|
| LaTeX → MathML | `LatexToMathML.LatexMathToMathMLConverter.Convert()` throws | `ConvertToOmml` returns `null`; Export_Service logs warning with LaTeX + exception message, emits italic fallback |
| MathML → OMML | `XslCompiledTransform.Transform()` throws | `ConvertToOmml` returns `null`; same fallback as above |
| OMML → Document | `AddMathEquation` fails to parse XML fragment | Word_Generator catches exception internally, emits plain text run, logs debug message |

### Normalization Edge Cases

| Scenario | Handling |
|----------|----------|
| Nested brackets `[...[...]...]` | Only the outermost matching pair on their own lines is normalized |
| Empty bracket block `[\n\n]` | Produces `$$\n\n$$` which Markdig will parse as an empty MathBlock |
| Bracket in inline context `[x]` | NOT on its own line, so not matched by the multiline regex — passed through unchanged |

### Export Continuation Guarantee

The export service processes all AST nodes sequentially. A failure in any single math node's conversion:
1. Logs the warning (LaTeX content + error details)
2. Emits the fallback text
3. Continues to the next node

No exception propagates from math processing to the top-level `ExportToWordAsync` — only `OperationCanceledException` can abort the export.

## Testing Strategy

### Property-Based Testing (FsCheck.Xunit)

This feature is well-suited for property-based testing because:
- The conversion pipeline is a pure function (LaTeX → OMML) with a large input space
- The normalization is a text transformation with clear invariants
- Paragraph ordering and fallback behavior should hold universally across all inputs

**Library:** FsCheck.Xunit 3.3 (already in the test project)
**Minimum iterations:** 100 per property (configured via `[Property(MaxTest = 100)]`)

Each property test is tagged with a comment referencing the design document property:
```
// Feature: word-math-equations, Property N: {property_text}
```

### Unit Tests (xUnit)

Unit tests cover:
- **Greek letter mapping** (Req 3.4): Each of ~24 Greek letters maps to the correct Unicode character — finite set, example-based
- **Markdig pipeline configuration** (Req 6.1): Smoke test that `UseAdvancedExtensions()` produces `MathBlock`/`MathInline` nodes
- **Text-only paragraphs unchanged** (Req 2.4): Example-based verification that paragraphs without math use the existing path
- **Preview isolation** (Req 7.1–7.3): Smoke tests / code review verification

### Integration Tests

- End-to-end export of a Markdown document containing block math, inline math, mixed paragraphs, and intentionally invalid LaTeX — verify the .docx is produced, contains OfficeMath elements, and fallback italic runs
- Verify the exported .docx opens without corruption in OpenXML SDK validation

### Test File Organization

```
MermaidDiagramApp.Tests/
  Services/
    Math/
      LatexToOmmlConverterTests.cs           # Unit: Greek letters, specific constructs
      LatexToOmmlConverterPropertyTests.cs   # PBT: Properties 4, 6, 7
    Export/
      MathEquationExportPropertyTests.cs     # PBT: Properties 1, 2, 3, 5, 8
      MathEquationExportTests.cs             # Unit: smoke tests, examples
      MathEquationIntegrationTests.cs        # Integration: end-to-end .docx validation
```
