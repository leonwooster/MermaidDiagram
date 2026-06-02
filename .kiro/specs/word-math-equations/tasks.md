# Implementation Plan: Word Math Equations

## Overview

This plan implements native Office Math (OMML) equation rendering in the Markdown-to-Word export pipeline. The work involves: adding new data types for mixed math/text paragraphs, updating the Export Service to use AST-based math detection with a bracket normalizer, updating the Word Generator to emit proper OfficeMath elements, implementing graceful fallback on conversion failure, removing legacy regex stripping and image-based math rendering, and adding property-based and unit tests.

## Tasks

- [ ] 1. Define new data types and update interfaces
  - [ ] 1.1 Create `MathParagraphSegment` record hierarchy
    - Create `MathParagraphSegment` abstract record, `TextMathSegment` record, and `InlineMathSegment` record in the Models directory
    - These types represent segments in a paragraph that mixes text and inline math
    - _Requirements: 2.2, 2.3_

  - [ ] 1.2 Add `AddParagraphWithMath` method to `IWordDocumentGenerator` interface
    - Add `void AddParagraphWithMath(IReadOnlyList<MathParagraphSegment> segments)` to the interface
    - This enables the Word Generator to render paragraphs with interleaved text and inline math
    - _Requirements: 2.2, 2.3_

- [ ] 2. Implement bracket normalization and AST-based math detection
  - [ ] 2.1 Implement `NormalizeBracketMathDelimiters` in `MarkdownToWordExportService`
    - Add a private method using the multiline regex pattern `^\[\s*\n([\s\S]*?)\n\s*\]\s*$` to convert `[\n...\n]` to `$$\n...\n$$`
    - Call this method at the start of the export pipeline before Markdig parsing
    - _Requirements: 5.1, 5.2, 5.3_

  - [ ] 2.2 Remove legacy regex-based math delimiter stripping
    - Remove the three `Regex.Replace` calls that strip `$$`, `$`, and bracket delimiters from `ExportToWordAsync`
    - Remove references to `IMathExpressionExtractor` / `MathExpressionExtractor` and `IMathImageRenderer` if they are no longer used elsewhere
    - _Requirements: 6.3_

  - [ ] 2.3 Verify Markdig pipeline uses `UseAdvancedExtensions()` for Mathematics extension
    - Confirm that the `MarkdigMarkdownParser` already configures the pipeline with `UseAdvancedExtensions()` so that `MathBlock` and `MathInline` nodes are produced
    - Add an assertion or smoke test to verify the extension is active
    - _Requirements: 6.1_

  - [ ]* 2.4 Write property test for bracket normalization round-trip
    - **Property 6: Bracket normalization round-trip**
    - For any LaTeX string, wrapping in `[\n{latex}\n]` and normalizing SHALL produce `$$\n{latex}\n$$` with identical LaTeX content
    - **Validates: Requirements 5.1, 5.2**

  - [ ]* 2.5 Write property test for standard delimiters pass-through
    - **Property 7: Standard delimiters pass through normalization unchanged**
    - For any Markdown using only standard `$...$` or `$$...$$` delimiters, the normalizer SHALL produce identical output
    - **Validates: Requirements 5.3**

- [ ] 3. Implement block math processing in Export Service
  - [ ] 3.1 Add `ProcessMathBlock` method to `MarkdownToWordExportService`
    - When the AST walk encounters a `MathBlock` node, extract LaTeX content from `mathBlock.Lines`
    - Pass LaTeX to `LatexToOmmlConverter.ConvertToOmml(latex, displayMode: true)`
    - On success: call `Word_Generator.AddMathEquation(omml, displayMode: true)`
    - On failure: log warning with LaTeX + error, emit italic fallback text run
    - _Requirements: 1.1, 1.2, 1.3, 4.1, 4.2, 4.4, 4.5_

  - [ ] 3.2 Wire `MathBlock` case into the AST walk (`ProcessBlock` method)
    - Add a case for `Markdig.Extensions.Mathematics.MathBlock` in the block processing switch/dispatch
    - Route to the new `ProcessMathBlock` method
    - _Requirements: 6.2_

  - [ ]* 3.3 Write property test for math node extraction preserves LaTeX content
    - **Property 1: Math node extraction preserves LaTeX content**
    - For any Markdown with math expressions, the LaTeX string passed to the converter SHALL be identical to the content between delimiters
    - **Validates: Requirements 1.1, 2.1**

  - [ ]* 3.4 Write property test for display mode routing by node type
    - **Property 2: Display mode routing by node type**
    - For any MathBlock node, `AddMathEquation` SHALL be called with `displayMode = true`; for MathInline, math is inserted inline
    - **Validates: Requirements 1.2, 1.3, 2.3**

- [ ] 4. Checkpoint - Ensure block math export works
  - Ensure all tests pass, ask the user if questions arise.

- [ ] 5. Implement inline math processing in Export Service
  - [ ] 5.1 Add `ProcessParagraphWithMath` method to `MarkdownToWordExportService`
    - Walk the paragraph's inline elements; for each `MathInline` node, extract LaTeX from `.Content`
    - Convert to OMML via the converter; build a list of `MathParagraphSegment` objects preserving source order
    - On conversion failure: create `InlineMathSegment` with null OMML and the LaTeX as fallback
    - Call `Word_Generator.AddParagraphWithMath(segments)`
    - _Requirements: 2.1, 2.2, 2.3, 4.1, 4.2, 4.4, 4.5_

  - [ ] 5.2 Wire inline math detection into paragraph processing
    - Before calling the existing text-only paragraph path, check if the paragraph contains any `MathInline` nodes
    - If yes: route to `ProcessParagraphWithMath`
    - If no: use existing text-only path unchanged
    - _Requirements: 2.4, 6.2_

  - [ ]* 5.3 Write property test for paragraph source order preservation
    - **Property 3: Paragraph source order preservation**
    - For any paragraph with N text segments and M inline math expressions, the output SHALL have N + M segments in the same source order
    - **Validates: Requirements 2.2**

- [ ] 6. Implement Word Generator math rendering
  - [ ] 6.1 Update `AddMathEquation` in `OpenXmlWordDocumentGenerator` for block math
    - Parse the OMML XML string into an `OfficeMath` element
    - Wrap in `<m:oMathPara>` inside a centered paragraph (`<w:jc w:val="center"/>`)
    - Handle XML parsing failures gracefully: emit plain text fallback run
    - _Requirements: 1.3, 1.4, 4.3_

  - [ ] 6.2 Implement `AddParagraphWithMath` in `OpenXmlWordDocumentGenerator`
    - Iterate over `MathParagraphSegment` list: emit `<w:r><w:t>` for `TextMathSegment`, emit `<m:oMath>` for `InlineMathSegment` with valid OMML, emit italic `<w:r>` for fallback
    - _Requirements: 2.2, 2.3, 4.3_

  - [ ]* 6.3 Write property test for generator fallback on malformed OMML
    - **Property 8: Generator fallback on malformed OMML**
    - For any invalid OMML XML string, `AddMathEquation` SHALL emit a plain text fallback without throwing
    - **Validates: Requirements 4.3**

- [ ] 7. Checkpoint - Ensure inline math and generator work end-to-end
  - Ensure all tests pass, ask the user if questions arise.

- [ ] 8. Conversion pipeline validation and fallback
  - [ ] 8.1 Write unit tests for LaTeX to OMML conversion of supported constructs
    - Test fractions (`\frac{a}{b}`), roots (`\sqrt{x}`, `\sqrt[n]{x}`), superscripts/subscripts, Greek letters, n-ary operators (`\sum`, `\prod`, `\int`), matrices
    - _Requirements: 3.1, 3.2, 3.3, 3.4, 3.5, 3.6_

  - [ ]* 8.2 Write property test for conversion pipeline produces valid OMML
    - **Property 4: Conversion pipeline produces valid OMML for supported constructs**
    - For any valid LaTeX with fractions, roots, superscripts, subscripts, or n-ary operators, the converter SHALL produce a non-null, non-empty OMML string
    - **Validates: Requirements 3.1, 3.2, 3.3, 3.5, 3.6**

  - [ ]* 8.3 Write property test for conversion failure fallback
    - **Property 5: Conversion failure always falls back to italic LaTeX text**
    - For any LaTeX where conversion fails, the Export Service SHALL emit italic text and SHALL NOT abort the export
    - **Validates: Requirements 4.1, 4.2, 4.5**

- [ ] 9. Integration testing and final wiring
  - [ ] 9.1 Write integration test for end-to-end Word export with math
    - Export a Markdown document containing block math, inline math, mixed paragraphs, and intentionally invalid LaTeX
    - Verify the .docx is produced, contains OfficeMath elements, italic fallback runs, and passes OpenXML SDK validation
    - _Requirements: 1.1, 1.2, 1.3, 2.1, 2.2, 2.3, 4.1, 4.2, 4.3, 4.5_

  - [ ] 9.2 Write unit test verifying preview rendering isolation
    - Confirm that no changes affect WebView2 preview rendering pipeline
    - Verify KaTeX + markdown-it-texmath continue to be used for preview
    - _Requirements: 7.1, 7.2, 7.3_

- [ ] 10. Final checkpoint - Full validation
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation
- Property tests validate universal correctness properties from the design document
- Unit tests validate specific examples and edge cases
- The `LatexToOmmlConverter` already exists — no new implementation needed for the converter itself
- The Markdig pipeline already produces `MathBlock` and `MathInline` nodes — only the export service needs to handle them
- FsCheck.Xunit 3.3 is already available in the test project

## Task Dependency Graph

```json
{
  "waves": [
    { "id": 0, "tasks": ["1.1"] },
    { "id": 1, "tasks": ["1.2", "2.1", "2.2", "2.3"] },
    { "id": 2, "tasks": ["2.4", "2.5", "3.1"] },
    { "id": 3, "tasks": ["3.2", "3.3", "3.4", "5.1"] },
    { "id": 4, "tasks": ["5.2", "5.3", "6.1"] },
    { "id": 5, "tasks": ["6.2", "6.3", "8.1"] },
    { "id": 6, "tasks": ["8.2", "8.3", "9.2"] },
    { "id": 7, "tasks": ["9.1"] }
  ]
}
```
