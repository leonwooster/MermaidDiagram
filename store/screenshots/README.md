# Store screenshots: shot list

Microsoft Store desktop screenshots must be **real app screenshots**. Capture them with
`pwsh scripts\capture-store-screenshots.ps1` (Windows, PowerShell 7). It opens the sample workspace in
[`scenes/`](scenes/), sizes the window client area to exactly **1920×1080**, and saves `NN-<id>.png` here.
Optional marketing frames (README, website, hero art; not for the Store) come from
`node scripts/generate-store-screenshots.mjs` into `generated/`.

Captions for Partner Center are in [../STORE_LISTING.md](../STORE_LISTING.md) (Screenshot captions).

## Rules

- 8 shots, each **1920×1080 PNG**, under 50 MB, a mix of light and dark themes.
- No personal data, no real tokens, no real URLs: use `example.atlassian.net` and the sample files only.
- Display scaling 100 %, title bar visible, no other windows or notifications in the shot.
- Before shot 2 and 3, run `pwsh store\screenshots\scenes\make-history.ps1` once (creates a throwaway local git
  repository with 3 commits; no remotes).

## Shots

| # | Id (file name) | Theme | Sample file | Window state and steps |
|---|---|---|---|---|
| 1 | `01-editor-live-preview` | Light | `scenes/architecture.md` | Editor left, live preview right, Files sidebar open. Caret in the first diagram. |
| 2 | `02-visual-diff-overlay` | Dark | `scenes/payments.mmd` | `Ctrl+Shift+G`, Before = first commit, After = working copy, mode **Overlay**, legend visible. |
| 3 | `03-side-by-side-changes` | Light | `scenes/payments.mmd` | Same comparison in **Side-by-Side**; Insights Dock (`Ctrl+Shift+Q`) on the **Changes** tab. |
| 4 | `04-linter-problems` | Light | `scenes/architecture.md` | `Shift+F7`: Problems tab with ARCH001/ARCH005 rows, preview hotspots, status bar health chip. |
| 5 | `05-workspace-links` | Dark | `scenes/checkout.md` | `Alt+F7`: Links tab showing the broken link; the Files view shows the broken-link badge and the `[[payments#checkout-flow]]` wiki link in the preview. |
| 6 | `06-walkthrough-pptx` | Light | `scenes/architecture.md` | File ▸ Export ▸ Walkthrough as PowerPoint… dialog (and, if available, the opened deck thumbnail). |
| 7 | `07-wiki-round-trip` | Light | `scenes/payments.mmd` | Publish drawer ▸ Round-trip ▸ Pull & compare against a profile for `example.atlassian.net` (Jira) showing the sync state. |
| 8 | `08-markdown-math` | Light | `scenes/checkout.md` | Markdown document with a mermaid diagram and a math block, preview scrolled to both. |
