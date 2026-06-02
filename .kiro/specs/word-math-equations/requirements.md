# Requirements Document

## Introduction

This feature enables native Office Math (OMML) equation rendering in the Markdown-to-Word export pipeline. Currently, math delimiters are stripped and raw LaTeX text is emitted into the Word document, which is unreadable to end users. After this feature, math expressions will appear as properly formatted, editable equations in Word's equation editor — matching the live preview experience.

## Glossary

- **Export_Service**: The `MarkdownToWordExportService` class that orchestrates Markdown-to-Word export by walking the Markdig AST and delegating to the Word document generator.
- **Word_Generator**: The `OpenXmlWordDocumentGenerator` class that produces the .docx file using OpenXML SDK, implementing `IWordDocumentGenerator`.
- **OMML_Converter**: The `LatexToOmmlConverter` class that converts LaTeX strings to OMML XML via the LaTeX → MathML → OMML pipeline.
- **Markdig_Pipeline**: The Markdig Markdown parsing pipeline configured with `UseAdvancedExtensions()`, which includes the Mathematics extension.
- **MathBlock_Node**: A Markdig AST node (`Markdig.Extensions.Mathematics.MathBlock`) representing a block-level math expression delimited by `$$...$$`.
- **MathInline_Node**: A Markdig AST node (`Markdig.Extensions.Mathematics.MathInline`) representing an inline math expression delimited by `$...$`.
- **OMML**: Office Math Markup Language — the XML format used by Word to represent editable equations.
- **MathML**: An XML standard for describing mathematical notation, used as an intermediate format between LaTeX and OMML.
- **MML2OMML_Transform**: Microsoft's official XSLT stylesheet (`MML2OMML.xsl`) that converts MathML to OMML.
- **Bracket_Normalization**: The pre-processing step that converts the non-standard `[\n...\n]` block math delimiter format to standard `$$...$$` delimiters before Markdig parsing.

## Requirements

### Requirement 1: Block Math Export as Native Equations

**User Story:** As a document author, I want block math expressions to appear as native centered equations in the exported Word document, so that they are properly formatted and editable in Word's equation editor.

#### Acceptance Criteria

1. WHEN the Export_Service encounters a MathBlock_Node in the Markdig AST, THE Export_Service SHALL extract the LaTeX content from the node and pass it to the OMML_Converter.
2. WHEN the OMML_Converter returns valid OMML XML for a block math expression, THE Export_Service SHALL call the Word_Generator's `AddMathEquation` method with `displayMode` set to true.
3. WHEN a block math equation is inserted with `displayMode` set to true, THE Word_Generator SHALL render the equation as a horizontally centered standalone paragraph.
4. THE Word_Generator SHALL produce OMML output that is editable in Word's built-in equation editor.

### Requirement 2: Inline Math Export as Native Equations

**User Story:** As a document author, I want inline math expressions to appear as native inline equations within their surrounding paragraph text, so that formulas flow naturally within sentences.

#### Acceptance Criteria

1. WHEN the Export_Service encounters a MathInline_Node within a paragraph, THE Export_Service SHALL extract the LaTeX content from the node and pass it to the OMML_Converter.
2. WHEN a paragraph contains a mix of text runs and MathInline_Nodes, THE Export_Service SHALL build the paragraph with interleaved text runs and OfficeMath runs preserving source order.
3. WHEN the OMML_Converter returns valid OMML XML for an inline math expression, THE Export_Service SHALL insert the OfficeMath element inline within the current paragraph (not as a separate centered block).
4. WHEN a paragraph contains only text and no MathInline_Nodes, THE Export_Service SHALL emit the paragraph using the existing text-only path without modification.

### Requirement 3: LaTeX to OMML Conversion Pipeline

**User Story:** As a document author, I want common LaTeX math commands to convert correctly to Word equations, so that my formulas render accurately.

#### Acceptance Criteria

1. THE OMML_Converter SHALL convert LaTeX fractions (`\frac{a}{b}`) to the corresponding OMML fraction structure.
2. THE OMML_Converter SHALL convert LaTeX square roots (`\sqrt{x}`) and nth roots (`\sqrt[n]{x}`) to the corresponding OMML radical structure.
3. THE OMML_Converter SHALL convert LaTeX superscripts (`x^2`) and subscripts (`x_i`) to the corresponding OMML superscript and subscript structures.
4. THE OMML_Converter SHALL convert LaTeX Greek letters (`\alpha`, `\beta`, `\gamma`, etc.) to the corresponding Unicode characters in OMML.
5. THE OMML_Converter SHALL convert LaTeX summation (`\sum`), product (`\prod`), and integral (`\int`) operators with limits to the corresponding OMML n-ary structures.
6. THE OMML_Converter SHALL convert LaTeX matrices and arrays (`\begin{matrix}...\end{matrix}`) to the corresponding OMML matrix structure.

### Requirement 4: Graceful Fallback on Conversion Failure

**User Story:** As a document author, I want the export to complete even when a math expression cannot be converted, so that a single malformed equation does not abort the entire document export.

#### Acceptance Criteria

1. IF the OMML_Converter fails to convert a LaTeX expression to MathML, THEN THE Export_Service SHALL emit the original LaTeX source text as an italic run in the Word document.
2. IF the MML2OMML_Transform fails to transform MathML to OMML, THEN THE Export_Service SHALL emit the original LaTeX source text as an italic run in the Word document.
3. IF the Word_Generator fails to insert an OMML element into the document, THEN THE Word_Generator SHALL emit the original LaTeX source text as a plain text run and continue processing.
4. WHEN a conversion failure occurs, THE Export_Service SHALL log a warning containing the failed LaTeX expression and the error details.
5. WHEN one or more math expressions fail to convert, THE Export_Service SHALL continue processing all remaining blocks in the document without aborting.

### Requirement 5: Non-Standard Delimiter Normalization

**User Story:** As a document author who uses the `[\n...\n]` bracket format for block math, I want my equations to export correctly, so that I do not need to change my existing documents.

#### Acceptance Criteria

1. WHEN the markdown content contains block math in the non-standard format (opening `[` on its own line, LaTeX content, closing `]` on its own line), THE Export_Service SHALL normalize these delimiters to `$$...$$` format before passing the content to the Markdig_Pipeline.
2. WHEN the normalization is applied, THE Export_Service SHALL preserve the LaTeX content between the delimiters without modification.
3. WHEN the markdown content contains standard `$...$` or `$$...$$` delimiters, THE Export_Service SHALL pass them to the Markdig_Pipeline without modification.

### Requirement 6: AST-Based Math Detection

**User Story:** As a developer, I want math detection to use Markdig's Mathematics extension AST nodes rather than regex on raw content, so that detection is reliable and consistent with the parser's understanding of the document structure.

#### Acceptance Criteria

1. THE Markdig_Pipeline SHALL be configured with the Mathematics extension enabled (via `UseAdvancedExtensions()`) so that `$...$` and `$$...$$` delimiters produce MathInline_Node and MathBlock_Node AST nodes.
2. WHEN walking the AST, THE Export_Service SHALL detect math expressions by matching on MathBlock_Node and MathInline_Node types rather than applying regex patterns to paragraph text content.
3. THE Export_Service SHALL remove the existing regex-based math delimiter stripping logic that currently emits raw LaTeX as plain text.

### Requirement 7: Preview Rendering Isolation

**User Story:** As a document author, I want the live preview math rendering (KaTeX) to continue working unchanged after this feature is implemented, so that my editing experience is not disrupted.

#### Acceptance Criteria

1. THE Export_Service changes SHALL be limited to the Word export code path and SHALL NOT modify the WebView2 preview rendering pipeline.
2. WHILE the live preview is active, THE preview renderer SHALL continue to use KaTeX and markdown-it-texmath for math rendering independent of the Word export pipeline.
3. THE Markdig_Pipeline configuration changes SHALL only affect the server-side export parsing and SHALL NOT alter the client-side JavaScript rendering.
