# Design Document: LaTeX Math Rendering

## Overview

This feature adds LaTeX math rendering to two surfaces of the Mermaid Diagram Editor:

1. **Live preview** — math expressions in Markdown render as formatted output in the WebView2 preview (`UnifiedRenderer.html`), using a locally bundled **KaTeX** engine driven by the **markdown-it-katex/texmath** auto-render approach.
2. **Word export** — math expressions are detected during export, rendered to PNG images through the existing WebView2 rendering path, and embedded into the `.docx` via the existing OpenXML generator — exactly mirroring how Mermaid diagrams are already exported.

The design deliberately reuses the two proven pipelines already in the codebase:

- The preview pipeline (`renderMarkdown` JS function in `UnifiedRenderer.html`) renders Markdown to HTML and then post-processes it (e.g., Mermaid blocks). Math typesetting slots in as another post-processing pass.
- The export pipeline (`MarkdownToWordExportService` + `WebView2MermaidImageRenderer` + `OpenXmlWordDocumentGenerator`) extracts blocks, renders them to images in WebView2, and embeds them. Math reuses this block-extract → render-to-image → embed flow.

### Why KaTeX (engine choice)

| Option | Pros | Cons | Decision |
|---|---|---|---|
| **KaTeX** | Synchronous, fast, self-contained, easy to bundle offline (one JS + one CSS + fonts), screenshot-friendly | Slightly smaller LaTeX coverage than MathJax | **Chosen** — matches the offline/MSIX bundling model already used for mermaid.min.js, and synchronous rendering integrates cleanly into the existing render pipeline |
| MathJax v3 | Largest LaTeX coverage | Heavier, async typeset promises, larger bundle | Rejected — heavier and async complicates the render-complete signaling |

### Why images for Word export (not OMML)

Word's native math format is OMML (Office Math Markup Language). Converting LaTeX → OMML is complex and lossy, and there is no maintained .NET LaTeX→OMML converter in the current dependency set. The codebase **already** renders Mermaid diagrams to PNG and embeds them via `OpenXmlWordDocumentGenerator.AddImage`. Rendering math to images reuses that infrastructure, guarantees visual parity with the preview, and avoids a fragile new conversion path. The accepted tradeoff: math in the exported `.docx` is a picture (not editable/selectable as text).

## Architecture

### Preview Pipeline (Requirements 1–6, 9)

```mermaid
graph TD
    A[Editor text changed] --> B[MainWindow.UpdatePreview]
    B --> C[MarkdownRenderer.GenerateRenderScript]
    C --> D[window.renderMarkdown in UnifiedRenderer.html]
    D --> E[markdown-it renders HTML]
    E --> F[Resolve images]
    F --> G[Render embedded Mermaid blocks]
    G --> H[NEW: renderMathInContainer]
    H --> I[KaTeX auto-render over container]
    I --> J[renderComplete message to host]
```

### Export Pipeline (Requirements 7–8)

```mermaid
graph TD
    A[ExportToWordAsync] --> B[MarkdigMarkdownParser.Parse]
    B --> C[ExtractMermaidBlocks - existing]
    B --> D[NEW: ExtractMathBlocks]
    C --> E[Render Mermaid to PNG - existing]
    D --> F[NEW: Render each Math expr to PNG via WebView2]
    E --> G[ProcessMarkdownBlocks]
    F --> G
    G --> H{Block type}
    H -->|Math block| I[NEW: AddImage centered]
    H -->|Paragraph w/ inline math| J[NEW: AddParagraphWithInlineImages]
    H -->|Other| K[Existing handlers]
    I --> L[Save .docx]
    J --> L
    K --> L
```

### Component Map

| Layer | File | Change |
|---|---|---|
| Preview assets | `Assets/katex.min.js`, `Assets/katex.min.css`, `Assets/katex-fonts/*` | **New** — bundled Offline_Assets |
| Preview renderer | `Assets/UnifiedRenderer.html` | **Edit** — load KaTeX, add `renderMathInContainer`, call it after Markdown/Mermaid render; add a math render mode for export |
| Math detection (shared) | `Services/Math/MathExpressionExtractor.cs` | **New** — pure C# delimiter scanner used by export |
| Math model | `Services/Math/MathExpression.cs` | **New** — record describing one expression (source, kind, position) |
| Math image renderer | `Services/Export/IMathImageRenderer.cs`, `WebView2MathImageRenderer.cs` | **New** — render a LaTeX string to PNG via WebView2 |
| Export orchestration | `Services/Export/MarkdownToWordExportService.cs` | **Edit** — extract math, render to images, embed |
| Word generator | `Services/Export/IWordDocumentGenerator.cs`, `OpenXmlWordDocumentGenerator.cs` | **Edit** — add inline-image-in-paragraph support |
| DI | `App.xaml.cs` | **Edit** — register `IMathImageRenderer` |
| Version display | `Assets/katex-version.txt`, `MainWindow.Export.cs` (About dialog), `MainWindow.xaml` (About dialog) | **New/Edit** — bundle a version marker and show "KaTeX Version: x.y.z" in the About dialog |

### Version Detection Scope (display-only, matching markdown-it)

The app has two existing tiers of dependency version handling:

- **Mermaid.js** — a full `MermaidUpdateService` (npm registry check, `mermaid-version.txt`, in-app update InfoBar, version-driven `MermaidLinter`). This weight exists because Mermaid's syntax changes across versions.
- **markdown-it** — display only: the About dialog shows the version queried at runtime, with a hardcoded fallback. No update service.

KaTeX follows the **markdown-it tier**: display-only. KaTeX is stable and there is no syntax-compatibility linter that would need version-gated behavior, so a full update service is intentionally **out of scope** (it would be over-engineering). The design adds:

1. A bundled `Assets/katex-version.txt` containing the bundled KaTeX version string (e.g., `0.16.9`), mirroring `mermaid-version.txt`.
2. A new `KatexVersionTextBlock` line in the About dialog. `MainWindow.Export.cs` populates it by first attempting a runtime query (`window.katex && window.katex.version`) and falling back to reading `katex-version.txt` (mirroring the markdown-it display logic that falls back to a known version string).

No npm/network update check, no update InfoBar, no linter integration for KaTeX.

## Components and Interfaces

### 1. Preview: KaTeX integration in `UnifiedRenderer.html`

**Asset loading** — extend `loadLibraries()` to also load KaTeX and the auto-render extension locally (with CDN fallback, matching the existing pattern), and inject the KaTeX CSS `<link>`:

```javascript
await Promise.all([
    loadScript('mermaid.min.js', '...'),
    loadScript('markdown-it.min.js', '...'),
    loadScript('highlight.min.js', '...'),
    loadScript('katex.min.js', 'https://cdn.jsdelivr.net/npm/katex@0.16.9/dist/katex.min.js'),
    loadScript('katex-auto-render.min.js', 'https://cdn.jsdelivr.net/npm/katex@0.16.9/dist/contrib/auto-render.min.js')
]);
loadStylesheet('katex.min.css', 'https://cdn.jsdelivr.net/npm/katex@0.16.9/dist/katex.min.css');
```

**Math typesetting pass** — a new function invoked after Markdown HTML (and Mermaid) are in the DOM:

```javascript
window.renderMathInContainer = function(container) {
    if (typeof renderMathInElement === 'undefined') return; // KaTeX not loaded
    renderMathInElement(container, {
        delimiters: [
            { left: '$$', right: '$$', display: true },
            { left: '\\[', right: '\\]', display: true },
            { left: '$',  right: '$',  display: false },
            { left: '\\(', right: '\\)', display: false }
        ],
        ignoredTags: ['script', 'noscript', 'style', 'textarea', 'pre', 'code'],
        throwOnError: false,        // Req 5.2 — keep rendering the rest
        errorColor: '#cc0000'       // Req 5.3 — visually distinct error
    });
};
```

Key points that satisfy requirements:
- `ignoredTags` includes `pre` and `code` → dollar signs inside code blocks/spans stay literal (Req 3.1).
- `throwOnError: false` → a bad expression renders a red error placeholder in place and rendering continues (Req 5.1–5.3).
- `display: true/false` distinguishes block vs inline by delimiter (Req 1, 2, 3.4).
- The `\$` escape is handled by markdown-it before KaTeX sees the text, so escaped dollars remain literal (Req 3.2). The KaTeX auto-render walks text nodes and ignores unmatched `$`, so a lone `$100` with no closing delimiter is left as-is (Req 3.3).

**Call sites** — invoke `renderMathInContainer(container)` at the end of `renderMarkdown` (after the embedded-Mermaid loop) and at the end of the pure-Mermaid path is not needed (diagrams have no prose). A guard checks whether the content contains any candidate delimiter before calling, so delimiter-free documents do no extra work (Req 9.1).

**Export render mode** — add `window.renderMathForExport(latex, displayMode, theme)` that renders a single expression into a known element and stores its bounding output, analogous to `renderMermaidForExport`. It uses `katex.render(latex, el, { displayMode, throwOnError: false })`. The host captures it via screenshot (see below).

### 2. Shared math detection: `MathExpressionExtractor`

A pure, unit-testable C# scanner (no WebView dependency) used by the export path. The preview path relies on KaTeX's own auto-render scanner, but export needs to know positions to interleave images with text.

```csharp
namespace MermaidDiagramApp.Services.Math;

public enum MathKind { Inline, Block }

public sealed record MathExpression(
    MathKind Kind,
    string Latex,        // inner LaTeX, delimiters stripped
    int Start,           // index into the source string of the opening delimiter
    int Length);         // total length including delimiters

public interface IMathExpressionExtractor
{
    /// <summary>Finds all math expressions in raw Markdown source, skipping
    /// fenced code blocks, inline code spans, and escaped \$ sequences.</summary>
    IReadOnlyList<MathExpression> Extract(string markdown);
}
```

Scanner rules (mirrors the KaTeX delimiter set and Req 3):
- Recognizes `$$...$$`, `\[...\]` as Block; `$...$`, `\(...\)` as Inline.
- Skips content inside fenced code blocks (```` ``` ````) and inline code spans (`` ` ``).
- Treats `\$` as a literal and never as a delimiter.
- A `$` not closed by another `$` on… the matching rules: `$$`/`\[` scan to the matching closer (may span lines); `$`/`\(` scan to closer on a reasonable boundary; unmatched openers are emitted as literal text (not expressions).

### 3. Export image rendering: `IMathImageRenderer`

```csharp
namespace MermaidDiagramApp.Services.Export;

public interface IMathImageRenderer
{
    /// <summary>Renders a single LaTeX expression to a PNG file via WebView2 + screenshot.</summary>
    Task<string> RenderToImageAsync(
        string latex,
        bool displayMode,
        string outputPath,
        CancellationToken cancellationToken);
}
```

`WebView2MathImageRenderer` mirrors `WebView2MermaidImageRenderer`:
1. Calls `window.renderMathForExport(latex, displayMode, 'light')` in the shared export WebView.
2. Waits for render, then captures the KaTeX output element to PNG (KaTeX emits HTML+CSS, not SVG, so the **screenshot** path is used directly — same `CapturePreviewAsync` mechanism already used as the Mermaid foreignObject fallback).
3. Returns the output path; throws on failure so the orchestrator can fall back to literal text.

### 4. Export orchestration changes: `MarkdownToWordExportService`

- Add `IMathExpressionExtractor` and `IMathImageRenderer` as constructor dependencies.
- After parsing, run the extractor on the **raw markdown content** to get math expressions with positions.
- New stage between "Render Mermaid" and "Generate document": render each `MathExpression` to a temp PNG (tracked in `_temporaryFiles` for cleanup — Req 7.5). On failure, record the failure and keep the LaTeX source for fallback (Req 8).
- During `ProcessParagraph`, detect inline math within the paragraph's source span and emit a mixed run of text + inline images via a new generator method. Block math (its own paragraph) emits a centered image.

### 5. Word generator changes: `IWordDocumentGenerator`

Add one method for inline image runs (block math reuses existing `AddImage` with centered options):

```csharp
/// <summary>Adds a paragraph composed of ordered text and inline image segments.</summary>
void AddParagraphWithInlineImages(IReadOnlyList<ParagraphSegment> segments, ParagraphStyle style);
```

```csharp
public abstract record ParagraphSegment;
public sealed record TextSegment(string Text) : ParagraphSegment;
public sealed record InlineImageSegment(string ImagePath) : ParagraphSegment;
```

`OpenXmlWordDocumentGenerator` implements this by appending `Run`s — text runs for `TextSegment`, and an inline `Drawing` run for `InlineImageSegment` (reusing the existing image-embedding helper, sized to the math image's intrinsic dimensions).

### DI Registration (`App.xaml.cs`)

```csharp
services.AddSingleton<IMathExpressionExtractor, MathExpressionExtractor>();
// IMathImageRenderer is constructed with the export WebView wrapper, same as the Mermaid renderer
```

The math image renderer is created alongside the existing `WebView2MermaidImageRenderer` in `MainWindow.MarkdownToWord.cs` `InitializeMarkdownToWordExport()`, sharing the same `CoreWebView2Wrapper`.

## Data Models

| Type | Purpose |
|---|---|
| `MathKind` (enum) | `Inline` or `Block` |
| `MathExpression` (record) | One detected expression: kind, inner LaTeX, source position |
| `ParagraphSegment` / `TextSegment` / `InlineImageSegment` | Ordered content for a mixed text+image paragraph in Word |

No persisted models or settings changes. No new file formats.

## Correctness Properties

*A property is a characteristic that should hold across all valid executions, serving as a machine-verifiable bridge between the spec and the implementation.*

### Property 1: Code-fenced and escaped dollars are never math
*For any* Markdown string, every `$` that appears inside a fenced code block, inside an inline code span, or immediately preceded by a backslash (`\$`) MUST NOT be emitted as part of a `MathExpression` by `MathExpressionExtractor`.
**Validates: Requirements 3.1, 3.2**

### Property 2: Delimiter classification is correct
*For any* well-formed math expression, `MathExpressionExtractor` MUST classify `$$...$$` and `\[...\]` as `Block` and `$...$` and `\(...\)` as `Inline`.
**Validates: Requirements 1.1, 1.2, 2.1, 2.2, 3.4**

### Property 3: Extraction preserves non-math text
*For any* Markdown string, concatenating the non-math spans and the original delimited substrings (in source order, using each `MathExpression`'s Start/Length) MUST reproduce the original input exactly (no characters lost or duplicated).
**Validates: Requirements 1.4, 4.2**

### Property 4: Unmatched opening delimiter is not an expression
*For any* string containing an opening delimiter with no valid matching closer, `MathExpressionExtractor` MUST NOT emit a `MathExpression` for it (it remains literal text).
**Validates: Requirements 3.3**

### Property 5: Delimiter-free input yields no expressions and no work
*For any* Markdown string containing none of the four delimiter pairs, `MathExpressionExtractor.Extract` MUST return an empty list.
**Validates: Requirements 9.1**

### Property 6: Export degrades gracefully on render failure
*For any* set of math expressions where a subset fail to render to images, the export MUST still produce a Word document, and each failed expression MUST be represented by its original LaTeX source text.
**Validates: Requirements 8.1, 8.2**

### Property 7: Temporary math images are always cleaned up
*For any* export run (success or failure), after completion the service MUST have requested deletion of every temporary Math_Image file it created.
**Validates: Requirements 7.5**

## Error Handling

| Scenario | Behavior | Requirement |
|---|---|---|
| KaTeX fails to load locally | CDN fallback (existing `loadScript` pattern); if both fail, Markdown still renders, math stays literal | 6.2 |
| Invalid LaTeX in preview | KaTeX `throwOnError:false` renders red error placeholder, rest of doc unaffected | 5.1–5.3 |
| Invalid LaTeX in export | `WebView2MathImageRenderer` throws; orchestrator inserts literal LaTeX source; logs source; continues | 8.1–8.3 |
| Math image temp file write fails | Treated as render failure → literal fallback | 8.1 |
| No math in document | Extractor returns empty; preview skips KaTeX pass | 9.1 |

All export-time math failures are caught per-expression inside the new render stage (mirroring `RenderMermaidDiagramsAsync`), never aborting the whole export.

## Testing Strategy

### Property-Based Tests (FsCheck.Xunit, MaxTest = 100)

Target the pure `MathExpressionExtractor` (no WebView dependency), which is where the subtle correctness lives:

| Test file | Properties |
|---|---|
| `MermaidDiagramApp.Tests/Services/Math/MathExpressionExtractorPropertyTests.cs` | Property 1 (code/escape exclusion), 2 (classification), 3 (round-trip preservation), 4 (unmatched delimiter), 5 (delimiter-free) |
| `MermaidDiagramApp.Tests/Services/Export/MathExportPropertyTests.cs` | Property 6 (graceful degradation, using a mock `IMathImageRenderer` that fails for chosen inputs), Property 7 (temp-file cleanup, using a recording temp-file tracker) |

Tag format: `Feature: latex-math-rendering, Property {N}: {title}`.

### Unit Tests (xUnit + Moq)

- `MathExpressionExtractor`: example-based cases — single inline, single block, mixed, multiline block, `$100 and $200` currency, `` `$x$` `` inline code, fenced code block with `$$`, `\(`/`\[` forms, adjacent expressions.
- `WebView2MathImageRenderer`: constructor null-guards; success returns path; WebView throw surfaces as failure (mock `IWebView2Wrapper`).
- `OpenXmlWordDocumentGenerator.AddParagraphWithInlineImages`: produces a paragraph with interleaved text and drawing runs in order; missing image path falls back to text segment.
- `MarkdownToWordExportService`: with mocked dependencies, a document with one block + one inline expression calls the renderer twice and embeds two images; a failing expression yields literal text and a still-successful result.

### Manual / Integration Verification

- Preview: a Markdown doc mixing headings, a table, `$E=mc^2$`, a `$$\int$$` block, a `$$`-in-code-fence, and a Mermaid diagram renders all correctly.
- Export the same doc and confirm the `.docx` shows centered block math, inline math within the paragraph, literal `$$` inside the code block, and the Mermaid diagram.

### PBT Library

FsCheck.Xunit 3.3 is already referenced by the test project (per tech steering). Custom generators will produce: random LaTeX-like tokens, random delimiter wrappings, and random surrounding text/code-fence contexts to exercise the extractor.
