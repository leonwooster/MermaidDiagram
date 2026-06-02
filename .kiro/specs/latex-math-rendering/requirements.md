# Requirements Document

## Introduction

This feature adds LaTeX mathematical notation rendering to the Mermaid Diagram Editor across two surfaces: the live Markdown preview (WebView2) and the Markdown-to-Word export. Users authoring technical documentation frequently include mathematical expressions using LaTeX syntax (e.g., `$E = mc^2$` for inline math and `$$...$$` for display math). Currently both the preview and the Word export render this notation as raw text.

The feature integrates a client-side math typesetting engine (KaTeX) bundled locally into the existing `UnifiedRenderer.html` pipeline so math expressions render as formatted output in the preview. For Word export, math expressions are rendered to images through the existing WebView2 rendering path and embedded into the generated `.docx`, mirroring how Mermaid diagrams are already exported. The feature supports a comprehensive set of math delimiters and coexists with Markdown formatting and embedded Mermaid diagrams.

## Glossary

- **Math_Renderer**: The client-side JavaScript library (KaTeX) bundled in the application Assets that converts LaTeX notation strings into formatted HTML/CSS math output in the preview.
- **Inline_Math**: A LaTeX expression embedded within a line of text, rendered on the same baseline as surrounding text. Delimited by `$...$` or `\(...\)`.
- **Block_Math**: A LaTeX expression displayed on its own centered line as a standalone block. Delimited by `$$...$$` or `\[...\]`.
- **Math_Expression**: Any Inline_Math or Block_Math expression in the document.
- **Math_Delimiter**: A supported character sequence marking the start and end of a Math_Expression. Inline delimiters are `$...$` and `\(...\)`; block delimiters are `$$...$$` and `\[...\]`.
- **Unified_Renderer**: The bundled `Assets/UnifiedRenderer.html` page loaded in WebView2 that renders Markdown (via markdown-it) and Mermaid diagrams.
- **Markdown_Preview**: The rendered output shown in the WebView2 preview pane for Markdown and MarkdownWithMermaid content types.
- **Word_Export_Service**: The `MarkdownToWordExportService` that parses Markdown (via Markdig) and produces a Word `.docx` document.
- **Markdown_Parser**: The `MarkdigMarkdownParser` used by the Word_Export_Service to parse Markdown into a structured document.
- **Word_Document_Generator**: The `OpenXmlWordDocumentGenerator` that writes content (paragraphs, images, tables, etc.) into the `.docx` file.
- **Math_Image**: A raster (PNG) image of a rendered Math_Expression produced through the WebView2 rendering path for embedding into a Word document.
- **Render_Error_Placeholder**: The visible inline indicator shown in place of a Math_Expression that cannot be parsed.
- **Offline_Asset**: A JavaScript, CSS, or font resource bundled in the application package and served via the `https://appassets/` virtual host, requiring no network access.

## Requirements

### Requirement 1: Inline Math Rendering in Preview

**User Story:** As a technical writer, I want inline LaTeX expressions to render as formatted math within my text in the preview, so that mathematical notation appears correctly inline with my prose.

#### Acceptance Criteria

1. WHEN the Markdown_Preview renders content containing an Inline_Math expression delimited by `$...$`, THE Unified_Renderer SHALL display the expression as formatted mathematical output on the same text baseline as the surrounding text.
2. WHEN the Markdown_Preview renders content containing an Inline_Math expression delimited by `\(...\)`, THE Unified_Renderer SHALL display the expression as formatted mathematical output on the same text baseline as the surrounding text.
3. WHERE a single line contains multiple Inline_Math expressions, THE Unified_Renderer SHALL render each expression independently.
4. WHEN an Inline_Math expression contains valid LaTeX notation, THE Unified_Renderer SHALL render the formatted math without altering the surrounding non-math text.

### Requirement 2: Block Math Rendering in Preview

**User Story:** As a technical writer, I want block LaTeX expressions to render as centered standalone math blocks in the preview, so that important equations are visually emphasized.

#### Acceptance Criteria

1. WHEN the Markdown_Preview renders content containing a Block_Math expression delimited by `$$...$$`, THE Unified_Renderer SHALL display the expression as a formatted, horizontally centered standalone block.
2. WHEN the Markdown_Preview renders content containing a Block_Math expression delimited by `\[...\]`, THE Unified_Renderer SHALL display the expression as a formatted, horizontally centered standalone block.
3. WHEN a Block_Math expression spans multiple lines within its delimiters, THE Unified_Renderer SHALL render the complete expression as a single math block.

### Requirement 3: Comprehensive Delimiter Handling and Escaping

**User Story:** As a technical writer, I want the editor to correctly distinguish math delimiters from literal dollar signs and code, so that currency amounts and code samples are not mistaken for math.

#### Acceptance Criteria

1. IF a dollar sign appears inside a fenced code block or an inline code span, THEN THE Unified_Renderer SHALL render it as literal text and SHALL NOT treat it as a Math_Delimiter.
2. IF a dollar sign is escaped as `\$`, THEN THE Unified_Renderer SHALL render a literal dollar sign and SHALL NOT treat it as a Math_Delimiter.
3. WHERE a `$` is immediately followed by a digit and no closing `$` forms a valid inline expression on the same line, THE Unified_Renderer SHALL render the `$` as literal text rather than starting a Math_Expression.
4. WHEN both inline and block delimiters appear in the same document, THE Unified_Renderer SHALL classify each Math_Expression according to its delimiter type.

### Requirement 4: Coexistence with Markdown and Mermaid in Preview

**User Story:** As a technical writer, I want math rendering to work alongside standard Markdown formatting and embedded Mermaid diagrams, so that a single document can contain prose, math, and diagrams together.

#### Acceptance Criteria

1. WHEN a document contains Markdown formatting, Math_Expressions, and Mermaid code blocks together, THE Unified_Renderer SHALL render all three correctly without one interfering with another.
2. WHILE rendering Math_Expressions, THE Unified_Renderer SHALL NOT alter the rendering of existing Markdown elements including headings, lists, tables, code blocks, links, and images.
3. WHEN the Markdown_Preview re-renders after an editor change, THE Unified_Renderer SHALL re-typeset all Math_Expressions as part of the existing render pipeline.

### Requirement 5: Invalid LaTeX Handling in Preview

**User Story:** As a technical writer, I want clear feedback when a math expression has invalid syntax, so that I can identify and fix the error without the preview breaking.

#### Acceptance Criteria

1. IF a Math_Expression contains LaTeX that the Math_Renderer cannot parse, THEN THE Unified_Renderer SHALL display a Render_Error_Placeholder in place of that expression.
2. IF a single Math_Expression fails to render, THEN THE Unified_Renderer SHALL continue rendering the remainder of the document without interruption.
3. WHEN a Render_Error_Placeholder is displayed, THE Unified_Renderer SHALL visually distinguish it from successfully rendered math.

### Requirement 6: Offline Asset Bundling

**User Story:** As a user of a packaged desktop application, I want math rendering to work without an internet connection, so that the feature is reliable in any environment.

#### Acceptance Criteria

1. THE Math_Renderer library and its required stylesheet SHALL be bundled as Offline_Assets in the application Assets folder.
2. WHEN the Unified_Renderer loads the Math_Renderer, THE application SHALL serve the library and stylesheet through the `https://appassets/` virtual host without any network request.
3. THE Math_Renderer fonts required for math glyph rendering SHALL be bundled as Offline_Assets and served through the `https://appassets/` virtual host.

### Requirement 7: Math Rendering in Word Export

**User Story:** As a technical writer, I want LaTeX math expressions to appear as formatted math in my exported Word document, so that the exported document matches what I see in the preview.

#### Acceptance Criteria

1. WHEN the Word_Export_Service exports a document containing Math_Expressions, THE Markdown_Parser SHALL identify each Inline_Math and Block_Math expression in the source content.
2. WHEN a Math_Expression is identified during export, THE Word_Export_Service SHALL render it to a Math_Image through the WebView2 rendering path.
3. WHEN a Block_Math expression has been rendered to a Math_Image, THE Word_Document_Generator SHALL embed the image as a standalone, horizontally centered element at the corresponding position in the document.
4. WHEN an Inline_Math expression has been rendered to a Math_Image, THE Word_Document_Generator SHALL embed the image inline within the surrounding paragraph text at the corresponding position.
5. WHEN the export process completes, THE Word_Export_Service SHALL delete all temporary Math_Image files it created.

### Requirement 8: Invalid LaTeX Handling in Word Export

**User Story:** As a technical writer, I want the export to handle invalid math expressions gracefully, so that one bad expression does not abort the entire export.

#### Acceptance Criteria

1. IF a Math_Expression cannot be rendered to a Math_Image during export, THEN THE Word_Document_Generator SHALL insert the original LaTeX source text in place of the failed expression.
2. IF a Math_Expression fails to render during export, THEN THE Word_Export_Service SHALL continue exporting the remainder of the document and SHALL produce a Word document.
3. IF a Math_Expression fails to render during export, THEN THE Word_Export_Service SHALL log the failure including the offending LaTeX source.

### Requirement 9: Performance and Render Latency

**User Story:** As a user editing a document with math expressions, I want the preview to update quickly, so that math rendering does not noticeably slow down the live preview.

#### Acceptance Criteria

1. WHERE a document contains no Math_Expressions, THE Unified_Renderer SHALL incur no additional math-typesetting work on the document body.
2. WHEN the Markdown_Preview re-renders content containing Math_Expressions, THE Unified_Renderer SHALL complete math typesetting within the existing render pipeline without requiring a separate user action.
