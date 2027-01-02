# Microsoft Store listing: Mermaid Diagram

Copy each section into the matching Partner Center field (**Store listings → English (United States)**). Character
limits are Partner Center's; the `StoreKitTests` keep the short description, keywords and captions within them.
See [PARTNER_CENTER_CHECKLIST.md](PARTNER_CENTER_CHECKLIST.md) for the full submission flow.

## Product name

Mermaid Diagram

## Short description

Offline Mermaid & Markdown editor with visual diff, linting, workspace links and PowerPoint export.

## Description

Mermaid Diagram is a fast, offline-first desktop editor for Mermaid diagrams and Markdown documents. Write diagrams as
text, see them render live, and keep your architecture docs correct, reviewable and easy to share.

**Key features**

1. **Live preview** – type Mermaid or Markdown on the left and watch flowcharts, sequence, class, state, ER, Gantt,
   mindmap and more render instantly on the right, with light and dark themes.
2. **Visual diff & history** – compare any two versions of a diagram from git history or local versions, side by side
   with synchronized pan and zoom or as a single overlay with added, removed and changed elements highlighted.
3. **Architecture linter & health score** – find dependency cycles, orphan nodes, overloaded subgraphs and edge
   crossing hotspots, with a 0–100 health score, A–F grade and one-click safe fixes.
4. **Multi-file workspaces** – open a folder of Markdown and Mermaid files, link diagrams with `[[wiki links]]` and
   named diagram ids, and see broken links and cycles across the whole workspace.
5. **PowerPoint export** – turn walkthroughs and slide decks into native .pptx files with crisp vector images,
   callouts and speaker notes.
6. **Wiki round-trip** – publish diagrams to Confluence, Notion or Jira and pull edits back without losing anything.
7. **Animated walkthroughs & presentations** – step through a diagram with spotlight zoom and speaker notes.
8. **Visual canvas editing** – rename, connect, restyle and move elements directly on the preview; every change is
   written back to the source as one undo step.
9. **AI Diagram Copilot (optional)** – bring your own key for OpenAI, Anthropic or Gemini, use a local model, or the
   built-in offline rules.
10. **Export everywhere** – SVG, PNG, PDF, Word, HTML, draw.io and PlantUML interop, plus a free command-line tool for
    CI/CD pipelines (available separately, open source).

**Offline-first and private.** Mermaid Diagram has no telemetry, no analytics, no ads and no account. Your documents
stay on your PC. The app only connects to a service when you use a feature that needs it (for example an AI provider
or a wiki you configure yourself), and any keys or tokens you enter are encrypted with Windows DPAPI for your Windows
account.

**Editions.** This is the Microsoft Store edition: it updates through the Store and keeps its data in the app's
private folder. A standalone installer and portable zip are also available from the project's GitHub page. Native
(executable) plugins are disabled in the Store edition; web plugins work in both.

## What's new in 2.1.0

- **Visual Git Diff & Diagram History** – compare commits or local versions side by side (synchronized pan/zoom) or as an overlay, and export a PR review with images.
- **Multi-file workspaces** – `[[wiki links]]`, named diagram ids, broken-link and cycle checks across a folder, and a one-click workspace export (HTML, index, SVG/PNG).
- **Architecture Linter & Layout Health** – 19 rules, a 0–100 health score with A–F grade, `.mermaidlint.json` config and safe one-click fixes.
- **Native PowerPoint & wiki round-trip** – walkthroughs to .pptx with vector images, callouts and notes; lossless Confluence, Notion and Jira round-trip.
- **Headless CLI for CI/CD** – `mermaid-diagram-cli` validates, lints (SARIF), diffs and exports diagrams in pipelines (available separately).

## Product features

Partner Center "Product features" (up to 20 entries, 200 characters each):

- Live preview of Mermaid diagrams and Markdown documents as you type
- Visual diff of diagram versions: side-by-side with synced pan/zoom or overlay
- Diagram history from git commits and automatic local versions
- Architecture linter with 19 rules, a health score and safe one-click fixes
- Multi-file workspaces with wiki links, diagram ids and broken-link checks
- Native PowerPoint export with vector images, callouts and speaker notes
- Lossless round-trip with Confluence, Notion and Jira
- Animated walkthroughs and presentation mode with speaker notes
- Visual canvas editing that writes changes back to the source
- Optional AI Copilot: bring your own key, local models or offline rules
- Export to SVG, PNG, PDF, Word, HTML and draw.io
- Works offline: no telemetry, no account, no ads
- Light and dark themes, theme presets and custom styles
- Command palette and keyboard shortcuts for every feature

## Search keywords

Up to 7 terms:

1. mermaid
2. diagram
3. markdown
4. flowchart
5. uml
6. architecture
7. drawio

## Category

- **Category:** Developer tools
- **Subcategory:** none

## Pricing and availability

- **Price:** Free
- **In-app purchases:** none
- **Markets:** all
- **Visibility:** public

## System requirements

| | Minimum | Recommended |
|---|---|---|
| OS | Windows 10 version 1809 (build 17763) or later, x64 or ARM64 | Windows 11 |
| Runtime | Microsoft Edge WebView2 Runtime (Evergreen; included with Windows 11) | |
| Memory | 2 GB | 4 GB RAM |
| Disk | 300 MB | |
| Optional | Git for Windows (for git diagram history) | |

## Copyright and trademark

© 2027 Mermaid Diagram contributors. Mermaid is a trademark of its respective owners; this app is not affiliated with
or endorsed by the Mermaid project.

## Support and privacy

- **Support contact:** https://github.com/leonwooster/MermaidDiagram/issues
- **Privacy policy URL:** https://github.com/leonwooster/MermaidDiagram/blob/main/docs/PRIVACY.md
  (a self-contained HTML copy for GitHub Pages is in `store/privacy-policy.html`)

## Screenshot captions

One caption per screenshot (≤ 200 characters). File names and scenes are in
[screenshots/README.md](screenshots/README.md).

| Shot | Caption |
|---|---|
| 01-editor-live-preview | Write Mermaid or Markdown on the left and see the diagram render live on the right. |
| 02-visual-diff-overlay | Visual diff overlay: added, removed and changed elements highlighted in one view, with a legend. |
| 03-side-by-side-changes | Side-by-side diff with synchronized pan and zoom, plus a list of every structural change. |
| 04-linter-problems | Architecture linter: problems, preview hotspots and a health score with grade. |
| 05-workspace-links | Workspace links: wiki links across documents, broken-link badges and cycle checks. |
| 06-walkthrough-pptx | Export a walkthrough to native PowerPoint with vector images, callouts and speaker notes. |
| 07-wiki-round-trip | Round-trip diagrams with Confluence, Notion or Jira and see exactly what changed. |
| 08-markdown-math | Markdown documents with diagrams and math, exported to Word, PDF or HTML. |
