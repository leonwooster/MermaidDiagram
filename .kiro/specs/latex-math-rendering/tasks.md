# Implementation Plan: LaTeX Math Rendering

## Overview

Adds LaTeX math rendering to the live preview (KaTeX bundled in `UnifiedRenderer.html`) and to Word export (detect expressions → render to PNG via WebView2 → embed via OpenXML). The pure `MathExpressionExtractor` carries the subtle correctness logic and is covered by property-based tests. Work is ordered so the testable C# core lands first, then preview integration, then export integration, then version display.

## Tasks

- [x] 1. Create math model and extractor core (pure C#, no WebView)
  - [x] 1.1 Create `MermaidDiagramApp/Services/Math/MathExpression.cs`
    - Define `MathKind` enum (`Inline`, `Block`)
    - Define `MathExpression` record (`Kind`, `Latex`, `Start`, `Length`)
    - Define `IMathExpressionExtractor` interface with `IReadOnlyList<MathExpression> Extract(string markdown)`
    - _Requirements: 1.1, 1.2, 2.1, 2.2_
  - [x] 1.2 Create `MermaidDiagramApp/Services/Math/MathExpressionExtractor.cs`
    - Scan for `$$...$$` and `\[...\]` (Block), `$...$` and `\(...\)` (Inline)
    - Skip fenced code blocks (```` ``` ````) and inline code spans (`` ` ``)
    - Treat `\$` as literal; never emit an expression for an unmatched opening delimiter
    - Strip delimiters into `Latex`; record `Start`/`Length` covering the full delimited span
    - _Requirements: 1.1, 1.2, 2.1, 2.2, 2.3, 3.1, 3.2, 3.3, 3.4, 9.1_

- [x] 2. Property tests for the extractor (Properties 1–5)
  - [x] 2.1 Create `MermaidDiagramApp.Tests/Services/Math/MathExpressionExtractorPropertyTests.cs`
    - **Property 1: Code-fenced and escaped dollars are never math** — `$` inside fenced/inline code or preceded by `\` is never part of a `MathExpression`. **Validates: Requirements 3.1, 3.2**
    - **Property 2: Delimiter classification is correct** — `$$`/`\[` → Block, `$`/`\(` → Inline. **Validates: Requirements 1.1, 1.2, 2.1, 2.2, 3.4**
    - **Property 3: Extraction preserves non-math text** — non-math spans + delimited substrings reproduce the input exactly. **Validates: Requirements 1.4, 4.2**
    - **Property 4: Unmatched opening delimiter is not an expression** — an opener with no valid closer yields no expression. **Validates: Requirements 3.3**
    - **Property 5: Delimiter-free input yields no expressions** — input with none of the four pairs returns empty. **Validates: Requirements 9.1**
    - Tag: `Feature: latex-math-rendering, Property {N}: {title}`, MaxTest = 100
  - [x] 2.2 Write unit tests for `MathExpressionExtractor` edge cases
    - Create `MermaidDiagramApp.Tests/Services/Math/MathExpressionExtractorTests.cs`
    - Cases: single inline, single block, multiline block, mixed inline+block, `$100 and $200` currency, `` `$x$` `` inline code, fenced block containing `$$`, `\(`/`\[` forms, adjacent expressions
    - _Requirements: 1.1, 1.2, 2.1, 2.2, 3.1, 3.2, 3.3, 3.4_

- [x] 3. Register extractor in DI
  - [x] 3.1 Register `IMathExpressionExtractor` / `MathExpressionExtractor` as singleton in `App.xaml.cs` `ConfigureServices()`
    - Place alongside the other service registrations
    - _Requirements: 7.1_

- [x] 4. Checkpoint — build and run extractor tests
  - Ensure the solution builds (`-p:Platform=x64`) and all Math extractor tests pass. Ask the user if questions arise.

- [x] 5. Bundle KaTeX offline assets
  - [x] 5.1 Add `Assets/katex.min.js`, `Assets/katex.min.css`, `Assets/katex-auto-render.min.js`, and the KaTeX fonts folder `Assets/katex-fonts/` to the project
    - Mark as Content / copy-to-output so they ship in the MSIX package and are served via `https://appassets/`
    - Add `Assets/katex-version.txt` containing the bundled version string (e.g., `0.16.9`)
    - _Requirements: 5.1, 5.2, 5.3_

- [x] 6. Integrate KaTeX into the preview renderer
  - [x] 6.1 Load KaTeX in `Assets/UnifiedRenderer.html`
    - Extend `loadLibraries()` to load `katex.min.js` and `katex-auto-render.min.js` (local-first, CDN fallback using existing `loadScript`)
    - Inject the `katex.min.css` stylesheet (add a `loadStylesheet` helper mirroring `loadScript` fallback behavior)
    - _Requirements: 5.1, 5.2, 6.2_
  - [x] 6.2 Add `window.renderMathInContainer(container)` and call it in `renderMarkdown`
    - Configure delimiters for all four pairs with `display` true/false; `ignoredTags` including `pre`/`code`; `throwOnError: false`; distinct `errorColor`
    - Call it after the embedded-Mermaid loop completes; guard with a quick delimiter presence check so delimiter-free documents skip the pass
    - _Requirements: 1.1, 1.2, 1.3, 1.4, 2.1, 2.2, 2.3, 3.1, 3.2, 3.3, 3.4, 4.1, 4.2, 4.3, 5.1, 5.2, 5.3, 9.1, 9.2_

- [x] 7. Math image renderer for export
  - [x] 7.1 Add `window.renderMathForExport(latex, displayMode, theme)` to `Assets/UnifiedRenderer.html`
    - Render one expression with `katex.render(latex, el, { displayMode, throwOnError: false })` into a known element for screenshot capture
    - _Requirements: 7.2_
  - [x] 7.2 Create `MermaidDiagramApp/Services/Export/IMathImageRenderer.cs`
    - `Task<string> RenderToImageAsync(string latex, bool displayMode, string outputPath, CancellationToken ct)`
    - _Requirements: 7.2_
  - [x] 7.3 Create `MermaidDiagramApp/Services/Export/WebView2MathImageRenderer.cs`
    - Mirror `WebView2MermaidImageRenderer`: invoke `renderMathForExport`, wait, capture the KaTeX element to PNG via `CapturePreviewAsync`
    - Throw on failure so the orchestrator can fall back to literal text
    - _Requirements: 7.2, 8.1, 8.3_
  - [x] 7.4 Write unit tests for `WebView2MathImageRenderer`
    - Create `MermaidDiagramApp.Tests/Services/Export/WebView2MathImageRendererTests.cs`
    - Constructor null-guards; WebView throw surfaces as failure (mock `IWebView2Wrapper`)
    - _Requirements: 7.2, 8.1_

- [x] 8. Word generator: inline image-in-paragraph support
  - [x] 8.1 Add `ParagraphSegment` model and `AddParagraphWithInlineImages` to the generator
    - Define `ParagraphSegment` / `TextSegment` / `InlineImageSegment` (e.g., in `Services/Export/ParagraphSegment.cs`)
    - Add `void AddParagraphWithInlineImages(IReadOnlyList<ParagraphSegment> segments, ParagraphStyle style)` to `IWordDocumentGenerator`
    - _Requirements: 7.4_
  - [x] 8.2 Implement `AddParagraphWithInlineImages` in `OpenXmlWordDocumentGenerator.cs`
    - Append ordered `Run`s: text runs for `TextSegment`, inline `Drawing` run for `InlineImageSegment` (reuse existing image-embedding helper, size to image dimensions)
    - Missing/invalid image path falls back to a text segment
    - _Requirements: 7.4, 8.1_
  - [x] 8.3 Write unit tests for `AddParagraphWithInlineImages`
    - Add to `MermaidDiagramApp.Tests/Services/Export/OpenXmlWordDocumentGeneratorTests.cs`
    - Interleaved text+drawing runs preserved in order; missing image path falls back to text
    - _Requirements: 7.4, 8.1_

- [x] 9. Wire math into the Word export orchestration
  - [x] 9.1 Add math dependencies and render stage to `MarkdownToWordExportService.cs`
    - Inject `IMathExpressionExtractor` and `IMathImageRenderer`
    - Run extractor on the raw markdown content; add a render stage that renders each `MathExpression` to a temp PNG tracked in `_temporaryFiles`
    - On per-expression failure: record failure, keep LaTeX source for fallback, log the source; continue (mirror `RenderMermaidDiagramsAsync`)
    - _Requirements: 7.1, 7.2, 7.5, 8.1, 8.2, 8.3_
  - [x] 9.2 Emit math during document generation
    - Block math → centered `AddImage`; paragraph containing inline math → `AddParagraphWithInlineImages` interleaving text and inline images by source position
    - Failed expression → its original LaTeX source as text
    - _Requirements: 7.3, 7.4, 8.1_
  - [x] 9.3 Construct `WebView2MathImageRenderer` in `MainWindow.MarkdownToWord.cs` `InitializeMarkdownToWordExport()`
    - Share the existing `CoreWebView2Wrapper` used by the Mermaid renderer; pass into the export service
    - _Requirements: 7.2_

- [x] 10. Property tests for export behavior (Properties 6–7)
  - [x] 10.1 Create `MermaidDiagramApp.Tests/Services/Export/MathExportPropertyTests.cs`
    - **Property 6: Export degrades gracefully on render failure** — with a mock `IMathImageRenderer` failing for a subset, export still produces a document and failed expressions appear as their LaTeX source. **Validates: Requirements 8.1, 8.2**
    - **Property 7: Temporary math images are always cleaned up** — using a recording temp-file tracker, every created Math_Image is requested for deletion on success and failure. **Validates: Requirements 7.5**
    - Tag: `Feature: latex-math-rendering, Property {N}: {title}`, MaxTest = 100
  - [x] 10.2 Write unit tests for export orchestration
    - One block + one inline expression → renderer called twice, two images embedded
    - A failing expression → literal LaTeX text and a still-successful export result
    - _Requirements: 7.1, 7.2, 7.3, 7.4, 8.1, 8.2_

- [x] 11. KaTeX version display in About dialog
  - [x] 11.1 Add `KatexVersionTextBlock` to the About dialog in `MainWindow.xaml`
    - Place alongside the existing Mermaid and markdown-it version lines
    - _Requirements: 5.1_
  - [x] 11.2 Populate the KaTeX version in `MainWindow.Export.cs` About handler
    - Try runtime query `window.katex && window.katex.version`; fall back to reading `Assets/katex-version.txt` (mirror the markdown-it display/fallback logic)
    - _Requirements: 5.1_

- [x] 12. Checkpoint — full build and all tests
  - Build the solution (`-p:Platform=x64`) and run the test project. Ensure all Math extractor, image renderer, generator, and export property/unit tests pass. Ask the user if questions arise.

## Notes

- Each task references specific requirements for traceability.
- Property tests validate the universal correctness properties from the design; unit tests cover specific examples and edge cases.
- The pure `MathExpressionExtractor` (Tasks 1–4) is built and verified before any WebView/UI work so the subtle delimiter logic is locked down early.
- The design uses C# and the existing JS renderer throughout, so no language selection was needed.

## Task Dependency Graph

```json
{
  "waves": [
    { "wave": 1, "tasks": ["1"] },
    { "wave": 2, "tasks": ["2", "3"] },
    { "wave": 3, "tasks": ["4"] },
    { "wave": 4, "tasks": ["5", "7"] },
    { "wave": 5, "tasks": ["6", "8"] },
    { "wave": 6, "tasks": ["9", "11"] },
    { "wave": 7, "tasks": ["10"] },
    { "wave": 8, "tasks": ["12"] }
  ],
  "dependencies": {
    "1": [],
    "2": ["1"],
    "3": ["1"],
    "4": ["2", "3"],
    "5": ["4"],
    "6": ["5"],
    "7": ["5", "1"],
    "8": ["7"],
    "9": ["7", "8", "3"],
    "10": ["9"],
    "11": ["6"],
    "12": ["9", "10", "11"]
  }
}
```

```mermaid
graph TD
    T1[1. Model + extractor] --> T2[2. Extractor tests]
    T1 --> T3[3. DI registration]
    T2 --> T4[4. Checkpoint: build + extractor tests]
    T3 --> T4
    T4 --> T5[5. Bundle KaTeX assets]
    T5 --> T6[6. Preview KaTeX integration]
    T5 --> T7[7. Math image renderer]
    T1 --> T7
    T7 --> T8[8. Word generator inline images]
    T7 --> T9[9. Export orchestration]
    T8 --> T9
    T3 --> T9
    T9 --> T10[10. Export property tests]
    T6 --> T11[11. KaTeX version display]
    T9 --> T12[12. Checkpoint: full build + all tests]
    T10 --> T12
    T11 --> T12
```
