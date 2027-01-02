# Mermaid Diagram Editor - Scrum Project Plan

## Project Overview
**Product Name:** WinUI3 Mermaid Diagram Editor  
**Duration:** 5 Sprints (10 weeks)  
**Sprint Length:** 2 weeks each  
**Team Size:** 1-2 developers  

## Product Vision
Create a modern Windows desktop application using WinUI3 that allows users to write, edit, and preview Mermaid diagrams in real-time with professional export capabilities, **with primary focus on UML diagram types**.

## Documentation

- **[Software Design Document](./docs/SOFTWARE_DESIGN.md)**: Details the application's architecture, components, and key design decisions.
- **[User Guide](./docs/USER_GUIDE.md)**: Provides instructions on how to use the application's features.

## What's new in 2.1.0

- **Visual Git Diff & Diagram History** – the History bar (`Ctrl+Shift+G`) compares commits, branches, tags and **Local Versions** (saved automatically on every save, or with **Save version**; works outside git too) in **Side-by-Side** or **Overlay** mode with synchronized pan/zoom and Added / Removed / Modified filters. The new **Changes** tab lists every node, edge and subgraph change; **Export PR Review…** writes Markdown with a metrics table, change tables and PNG visual diffs.
- **Insights Dock** (`Ctrl+Shift+Q`) – a collapsible panel under the preview with **Problems**, **Links** and **Changes** tabs.
- **Architecture Linter & Layout Health** – **Tools > Linter > Lint & Health** (`Shift+F7`) finds cycles, orphan nodes, dense subgraphs, high fan-in/fan-out, edge-crossing hotspots, naming issues and more (19 rules), shows a health grade (`Health B · 84` in the status bar) and preview hotspots, and offers one-undo **Fix all safe**. Configure it per repository with `.mermaidlint.json`.
- **Multi-File Docs Workspace** – `[[wiki links]]`, `%% @id` diagram anchors, backlinks, broken-link and cycle checks across a folder (**Tools > Check Workspace Links**, `Alt+F7`), and **File > Export Workspace…** (SVG/PNG, `INDEX.md`, a self-contained HTML bundle, PowerPoint).
- **PowerPoint & Wiki round-trip** – **File > Export > Walkthrough as PowerPoint…** (SVG with PNG fallback, callouts, step badges, speaker notes). **Jira Cloud** joins Confluence, Notion and GitHub as a publish target, and **File > Wiki Round-Trip** exports, imports and pull-compares diagrams losslessly through a one-line `%% mdd-wiki` header.
- **`mermaid-diagram-cli`** – a cross-platform command-line tool (`validate`, `lint`, `diff`, `workspace-check`, `batch-export`, `version`) with text, JSON and SARIF 2.1.0 output and exit codes 0 / 1 / 2 for CI. Templates for GitHub Actions, Bitbucket and Azure Pipelines are in `examples/ci/`; the Microsoft Store submission kit is in `store/`.

## What's new in 2.0.2

- **No more blank band above the menu bar** – 2.0.1 showed an empty white strip (about 60 pixels) at the top of the window. Hidden notification bars (Mermaid and app updates, plugin permission requests, draw.io status) still reserved their spacing while closed. Closed notification bars now take no space anywhere in the app (main window, dialogs and panels), and look the same as before when they appear.

## What's new in 2.0.1

- **Startup crash fix** – 2.0.0 could close immediately on launch (`Microsoft.UI.Xaml.dll`, `0xc000027b` / `0x802b000a`): controls with an initial selection or checked state raised their change handlers while the main window was still being built. Every such handler now waits until the window is ready.
- **Better crash logs** – unhandled exceptions (UI thread, background threads and unobserved tasks) and startup failures are written to `Data\Logs\app.log` with the exception type, HRESULT, message, inner exceptions and stack trace, and the log is flushed before the app exits.

## What's new in 2.0.0

- **AI Diagram Copilot v2** – answers now **stream live** into the Copilot panel (turn it off with **Stream responses** in the Copilot settings), and **Cancel** / `Esc` stops a stream within one chunk. Two new providers need no API key: **LM Studio (local)** (its local server, `http://localhost:1234/v1`) and **Offline (built-in rules)**, which uses deterministic rules inside the app so no data leaves this PC. Review proposals **unified** or **side by side**, accept or reject **individual hunks**, and use the new **Clean up layout** refactor preset. Every AI action is also in **Tools > AI Actions** and the Command Palette.
- **Codebase & Schema Importer** – **Tools > Generate from Folder…** now also reads `.sln`/`.slnx`/`.csproj` project graphs and **OpenAPI 3** specs (JSON or YAML) into API sequence and endpoint diagrams, can import a **single file**, and embeds a `%% mermaid-import:` line so **Tools > Refresh Imported Diagram** regenerates the diagram in one undoable step. An info bar tells you when the imported sources changed.
- **Animated Walkthroughs** – `%% @step` / `%% @note` lines turn any diagram into a guided, step-by-step reveal with spotlight zoom and speaker notes. **View > Start Walkthrough** (`Alt+F5`) plays it (an automatic walkthrough is generated when there are no steps), **Tools > Generate Walkthrough Steps** writes steps into the source, and **File > Export** saves an **interactive walkthrough HTML** (strict CSP, works offline) or a **PNG sequence**. Presentation Mode gains speaker notes (`<!-- notes: … -->`, `N` to toggle) and step-by-step fragments.
- **Plugin Marketplace** – the Plugin Manager (`Ctrl+Shift+X`) has a **Marketplace** tab to browse, install and update plugins from the online catalog (fetched only when you open the tab; cached in `marketplace-cache.json`; every download is checked against its SHA-256). The Microsoft Store edition shows **Get plugin…** instead of downloading. Two new bundled plugins: **PlantUML Interop** (`plantuml-interop`: open, import and export `.puml`) and **Cloud Architecture Icons** (`cloud-icons`: AWS, Azure and Google Cloud icon packs for `%% @icon`).
- **Hybrid Visual Canvas Editing** – with Canvas Edit on, double-click (or `F2`) any node, edge label, subgraph, state, entity or class to rename it in place; right-click for a context menu (add connected node, change shape, move to subgraph, edge style, delete); drag a node onto a subgraph to move it. Every change is written back to the source as one undo step, and canvas undo/redo is tracked per tab. State diagrams are now editable on the canvas too.

## What's new in 1.9.0

- **Plugins & Plugin Manager** – extend the editor with **web plugins** (JavaScript that runs in a sandboxed frame with no network access, in both editions) and, in the standalone edition, **native plugins** (separate programs that talk to the app over JSON-RPC). A plugin can add importers, exporters, linters, themes, icon packs and commands, and declares every permission up front. **Tools > Plugins…** (`Ctrl+Shift+X`, or the toolbar button) opens the Plugin Manager: search and filter, enable or disable, review permissions (high-risk ones are marked), install from a folder or a `.zip` after a review, reload, reset data and uninstall. A plugin that gains a permission in an update is disabled until you review it again. Plugin state is kept in `plugins-state.json`, native plugin secrets in the DPAPI-encrypted `plugin-secrets.dat`. Writing a plugin: [Plugin SDK](./docs/PLUGIN_SDK.md).
- **Command Palette** – **View > Command Palette…** (`Ctrl+Shift+P`, or type `>` in Quick Open) runs any menu command or plugin command by name, with recent commands first.
- **Two-way draw.io** – a bundled draw.io plugin exports flowchart, sequence, ER, class and state diagrams as **draw.io Diagram (.drawio)** or **Editable SVG for draw.io (.drawio.svg)** (**File > Export**), imports `.drawio` / `.drawio.svg` files into a new tab (**File > Import**, drag and drop, or Open with), and round-trips through draw.io: **Tools > draw.io > Open in draw.io** opens the diagram in draw.io Desktop and **Re-import** brings your changes back as one undoable edit. Open in draw.io (web) and Copy as draw.io XML work without the desktop app.
- **Microsoft Store edition** – the app can now be installed from the Microsoft Store (MSIX). The Store keeps it up to date (Help shows **Updates from the Microsoft Store…**), its data lives in the app's private `LocalState` folder, web plugins work and native plugins are turned off. The About dialog names the edition. The standalone installer and portable build are unchanged and keep their `Data` folder. Building and submitting the package: [Microsoft Store submission](./docs/MICROSOFT-STORE-SUBMISSION.md); privacy: [PRIVACY.md](./docs/PRIVACY.md).

New in `Data\settings.json`: `Plugins.*`, `CommandPalette.Recent` and `Drawio.*`. New files next to it: `plugins-state.json`, `plugin-secrets.dat`, `plugins\` and `plugin-data\`. `session.json` is unchanged.

## What's new in 1.8.0

- **Interactive sub-diagram drill-down & architecture zoom** – link a node to a child diagram with a Mermaid `click Pay "services/payments.mmd"` line, a `%% @link Pay -> services/payments.mmd "Payments"` comment or a `subdiagrams:` map in the front matter. Linked nodes get a small drill badge in the preview; click the badge, double-click the node or use **Drill In** in the Diagram Inspector to zoom into the child file, which opens in its own tab. A breadcrumb bar above the preview shows the trail (`System Overview › Payments Service › Ledger Flow`); `Alt+Left` / `Alt+Right` go back and forward and `Alt+Up` goes to the parent (**View > Sub-Diagrams**). Cycles jump back to the ancestor, and trails nest up to 12 levels. **Tools > Create & Link Sub-Diagram…** creates a starter `.mmd` file (it never overwrites one) and adds the `click` line as one undo step.
- **Visual Style Inspector & Smart Layout presets** – **View > Visual Style Inspector** (`Ctrl+Shift+L`) opens the new Tool Drawer on the right on its **Style** tab. It edits the fill, stroke, width, dash, text colour, weight, corners and icon of the node, edge, subgraph or class you clicked, shows where each value comes from ("from class critical") and writes plain Mermaid `style`, `classDef`, `class` or `linkStyle` lines as one undo step. **Tools > Smart Layout** (and a Layout pill in the preview) applies **Compact**, **Balanced**, **Spacious**, **Swimlane**, **ELK Hierarchical**, **Dagre TB** or **Dagre LR** to a flowchart by editing only the layout keys of its front matter `config:` or `%%{init}%%` block. ELK isn't bundled, so the ELK preset is previewed with the built-in layout.
- **Custom icon & shape packs** – **View > Icon & Shape Packs** (`Ctrl+Shift+K`) opens the drawer's **Icons** tab: 51 original built-in icons in **AWS**, **GCP**, **Azure**, **Kubernetes** and **System** packs, six architecture macros, search and pack filters. Insert a node with an icon, an `architecture-beta` service or an icon on the selected node. The link is stored as a portable `%% @icon lambda1 aws:lambda` comment, and the preview draws the icon on the node, in copies and exports too. **Add Local Folder Pack…** loads your own folder of SVGs and `.mmd` macros, with an optional `pack.json`. Every SVG is sanitized, and folders load when first needed.
- **Direct publish sync to Confluence, GitHub PRs and Notion** – **File > Publish & Sync…** (`Ctrl+Shift+U`) opens the drawer's **Publish** tab. Set up targets for **Confluence Cloud** or **Server/DC** (a managed section with the rendered SVG or PNG attachment and the source), a **GitHub pull request** (one updatable comment with a ```` ```mermaid ```` block) or a **Notion** page (a callout and a code block). **Dry Run** lists the exact HTTP calls and bodies without touching the network. **Publish Now** / **Re-Sync** updates the same section each time, and a badge shows **Up to date**, **Out of sync (edited)** or **Publish failed** in the panel. Files with a publish state also show **Synced**, **Out of sync** or **Publish failed** in the status bar. Tokens are encrypted with Windows DPAPI in `Data\publish-secrets.dat`; `Data\publish-targets.json` holds only targets and sync state.
- **LAN collaborative co-editing & commentable HTML snapshots** – **Tools > LAN Co-Edit…** (`Ctrl+Shift+H`) hosts the active document for up to 8 guests (this computer only by default, or your LAN, with an optional PIN and a room code like `K7M-Q2P`) or joins a session. Edits merge line by line, read-only viewers are supported and peer cursors show in the gutter and the preview. When the host ends the session, a guest's tab becomes an ordinary unsaved untitled tab with a **Rejoin** button. **File > Export Commentable HTML Snapshot…** writes one diagram as a single offline HTML file. Reviewers pin numbered comments on it in any current browser, resolve them, export them as JSON or save a copy with comments. An optional passphrase encrypts the snapshot with AES-GCM (PBKDF2, 600,000 iterations), and a lost passphrase can't be recovered.

New in `Data\settings.json`: `ToolDrawer.*`, `Drill.*`, `StyleInspector.RecentColors`, `Layout.LastPreset`, `IconPacks.*`, `Publish.*`, `CoEdit.*` and `Snapshot.*`. `session.json` is unchanged (co-edit guest tabs are never saved in it). Publish tokens live only in the DPAPI-encrypted `Data\publish-secrets.dat`; co-edit PINs and snapshot passphrases are never stored.

## What's new in 1.7.0

- **AI Diagram Copilot & Error Auto-Fixer** – **Tools > AI Diagram Copilot…** (`Ctrl+Shift+A`), **View > AI Copilot Panel** or the toolbar toggle opens a docked panel on the right with four modes: **Generate** a diagram from a description, **Explain** the diagram under the cursor, **Refactor** it ("group services by layer", "left-to-right", …) or **Fix Error**. Bring your own key for **OpenAI**, **Anthropic** or **Google Gemini**, or run fully offline with a local **Ollama** model. Every result is shown as a line diff, checked with Mermaid 13 and scanned for unsafe content before you click **Apply to Editor** (one undo step), **Insert in New Tab** or **Copy**. A **Fix with AI** button appears on preview error banners and in the status bar. Keys are stored encrypted with Windows DPAPI in `Data\ai-secrets.dat` (never in `settings.json`), cloud providers ask for consent before the first request, and a plain-text key from the old `ai-config.json` is migrated and removed automatically.
- **Workspace Explorer & cross-file links** – the sidebar **Files** view becomes the **Explorer** (`Ctrl+Shift+B`, **View > Workspace Explorer**): an instant filter box, a diagram-count badge on every file and folder, a warning icon on files with broken links and a **Broken links** strip that lists each `file:line`, target and reason. Clicking a Markdown link or a Mermaid `click` node in the preview opens the linked `.md`/`.mmd` file in a tab and jumps to `#heading`, `#diagram-2` or `#L42`; web links ask before opening your browser, and links outside the workspace or with unsafe schemes are blocked. The preview itself never navigates away.
- **Canvas editing for sequence, ER and class diagrams** – the Canvas Edit toolbar (`Ctrl+Shift+M`) now adapts to the diagram under the pointer. Sequence diagrams get **Participant/Actor**, **Message** (six arrow styles), **Edit Label** and **Delete**; ER diagrams get **Entity**, **Attribute** (type, name, PK/FK/UK, comment), **Relate** with both cardinalities and identifying/non-identifying lines; class diagrams get **Class** (with stereotypes), **Member** (field or method with visibility) and six **Relate** kinds. Small inline forms validate input, and every action is still one undo step in the source.
- **Modern Diagram Studio** – **Tools > Modern Diagram Studio…** (`Ctrl+Shift+N`) is a gallery of ready-to-use **architecture**, **kanban**, **packet**, **block**, **sankey** and **timeline** templates with a live preview and editable code, an **Icons & Badges** tab and a **Snippet Builder** that generates valid lines from a small form. **Insert into Editor** always tells you where the code goes (a new ```` ```mermaid ```` fence at the cursor, or into the matching diagram); **Open in New Tab** starts a new file.
- **PR diagram diff & CI drift check (`--diff-pr`)** – `MermaidDiagramApp.exe --diff-pr docs --base origin/main` lists every Mermaid diagram changed since a branch, tag or commit as a GitHub-ready Markdown comment (or JSON) with added, removed and modified nodes and edges, highlighted before/after sources and optional SVG images (`--svg`). Without `--base` it runs a **drift check**: diagrams marked with `<!-- mermaid-drift: source=src mode=class -->` (for example from **Generate from Folder…**, which can now add the marker) are regenerated from the code and compared, so CI fails with exit code `2` when a committed diagram no longer matches. **File > Export PR Diff Summary…** and **PR Summary** in the Diagram History bar do the same in the app. Git runs read-only, without a shell.

New in `Data\settings.json`: `AiCopilot.*`, `Workspace.Explorer*`, `Workspace.BrokenLinksExpanded`, `Studio.*`, `PrDiff.*` and new `Canvas.*` tool keys. `session.json` is unchanged. API keys live only in the DPAPI-encrypted `Data\ai-secrets.dat`.

### PR diagram diff on the command line in 1.7.0 (`--diff-pr`)

```powershell
MermaidDiagramApp.exe --diff-pr [<file|folder>] --base <ref> [--head <ref>] [--output <dir>] [--format markdown|json] [--fail-on-drift] [--svg]
MermaidDiagramApp.exe --diff-pr [<file|folder>] [--source-dir <dir> [--mode auto|er|class|dependency|folder] [--diagram <n>]] [--output <dir>] [--format markdown|json] [--svg]

# Diagrams changed in docs\ since origin/main, as a PR comment (report on stdout)
MermaidDiagramApp.exe --diff-pr docs --base origin/main > pr-diagrams.md

# Drift check of every marked diagram; exit code 2 when one is out of date
MermaidDiagramApp.exe --diff-pr docs --output drift
```

Exit codes for `--diff-pr`: `0` clean, `1` invalid arguments or an error, `2` drift (or diagram changes with `--fail-on-drift`). They differ from `--export`, where `2` means an invalid command line.

## What's new in 1.6.0

- **Canvas Edit toolbar** – **View > Canvas Edit Toolbar** (`Ctrl+Shift+M`) puts a small toolbar over the preview for flowcharts: **Add Node** (pick a shape: rectangle, rounded, decision, database or circle, then click a diagram and type a label), **Connect** two nodes (arrow, dotted or thick, with an optional edge label), **Shape** to change the selected node's shape and **Delete** (`Del`) a node with its edges or a single edge. Keys while it is on: `V` select, `N` add, `C` connect, `S` shape, `Esc` cancel. Every action edits the Mermaid source as one undo step (`Ctrl+Z` / `Ctrl+Y` work from the preview too); Mermaid still lays the diagram out. The Diagram Inspector popover gains **Shape**, **Connect to…** and **Delete node** for flowchart nodes.
- **Git Diagram Diff & Timeline** – **Tools > Git Diagram Diff & Timeline** (`Ctrl+Shift+G`) shows a bar above the preview with the file's commit **Timeline** (it follows renames), **Before** / **After** pickers (a commit, the saved file or your unsaved editor text) and the two diagrams side by side with added, removed and modified nodes and edges highlighted (`+` / `−` / `~` badges with counts). **Restore to Editor** puts one diagram (or the whole file) from the Before version back in the editor as one undo step, and **Export Diff HTML…** writes a self-contained report. Git runs read-only, never through a shell.
- **Generate from Folder** – **Tools > Generate from Folder…** scans a source folder offline (respecting `.gitignore` and skipping `node_modules`, `bin`, `obj`, …) and generates an **ER diagram** (Prisma / SQL `CREATE TABLE`), a **class diagram** (C#, TypeScript/JavaScript, Python), a **dependency graph** or a **folder architecture** diagram, or picks one automatically. The result opens in a new untitled tab.
- **External changes and Watch & Auto-Export** – when a file with unsaved edits changes on disk, the bar now offers **Reload**, **Keep Mine** and **Compare** (a diff of the disk version against your edits, with a **Visual diff** for diagrams). **Tools > Watch & Auto-Export…** re-exports the active (or every open) document as PNG, SVG, HTML, a slide deck, PowerPoint or a Markdown pack whenever you save or the file changes on disk; a status bar badge shows it is on. It is off at every launch.
- **Export packs for Confluence, Jira and PowerPoint** – **Edit > Copy Diagram Image (High-DPI)** (`Ctrl+Shift+C`) copies the diagram most in view as a **2x, 3x or 4x PNG**, optionally with a **transparent background**, or as SVG (**Edit > High-DPI Copy Options**). **File > Export PowerPoint Deck (.pptx)…** writes a 16:9 deck with a title slide and one slide per diagram (speaker notes from the surrounding text). **File > Export Portable Markdown Pack…** writes the document with every diagram as an image plus an `assets` folder, as one `.zip` or a folder. Both are also in the toolbar **Export** menu and in **Batch Export Workspace…**.

New in `Data\settings.json`: `Canvas.*`, `GitHistory.*`, `Generator.*`, `AutoExport.*` and `Copy.*`. `session.json` is unchanged.

### Command-line export in 1.6.0 (`--format pptx`, `--format pack`, `--watch`)

```powershell
MermaidDiagramApp.exe --export <file|folder> --format <html|svg|png|pdf|deck|pptx|pack> [--output <path>] [--diagrams-only] [--theme <preset>] [--watch] [--pack-folder]

# One PowerPoint deck per Markdown file (docs\intro.md -> out\intro.pptx)
MermaidDiagramApp.exe --export docs --format pptx --output out

# A portable Markdown pack as a folder instead of a .zip (design.md -> out\design.pack\design.md + assets\)
MermaidDiagramApp.exe -e .\design.md -f pack --pack-folder -o .\out

# Keep re-exporting PNGs while you edit; Ctrl+C stops
MermaidDiagramApp.exe -e docs -f png -o out --watch
```

`--format pptx` writes `{stem}.pptx` (one slide per diagram; `--diagrams-only` is implied). `--format pack` writes `{stem}.pack.zip` (or a `{stem}.pack` folder with `--pack-folder`) and can't be combined with `--diagrams-only`. Both need the WebView2 renderer, like SVG and PNG. `--watch` (`-w`) exports once, then re-exports each changed file until `Ctrl+C` (or until you close the console window); the output folder is never watched. The exit code is `0` when the last export of every file succeeded.

## What's new in 1.5.0

- **Tabs and Split Compare** – right-click a tab for **Close**, **Close Others**, **Close Tabs to the Right**, **Reopen Closed Tab**, **Compare with Active Tab**, **Copy Path** and **Reveal in File Explorer**; a middle-click closes a tab. **File > Reopen Closed Tab** (`Ctrl+Shift+T`) brings back recently closed files at their old position and scroll position (remembered across launches). **View > Split Compare** (`Ctrl+\`) adds a read-only pane next to the preview that shows another open tab or a reference file, rendered or as source, with **Swap** to make it the active tab.
- **Theme Studio and diagram theme presets** – **View > Theme** now lists diagram presets (Default, Slate Editorial, Forest Sketch, Midnight Neon, Warm Paper, High Contrast) that switch the colours, font and look of every diagram at once, including a **hand-drawn** sketch look. **View > Theme > Theme Studio…** edits the palette, font, light/dark mode and look with a live preview and saves your own presets to `Data\themes.json`. The preset applies to the preview, the lightbox, Split Compare and every export. **Default** looks exactly like 1.4.
- **Diagram Inspector** – click a node, subgraph, participant, state or class in the preview (or in the lightbox) to jump the editor to its line and select its label. A small popover lets you **rename the label** or **set / remove a click link** (flowchart and class diagrams; `http`, `https`, `mailto` or relative links only) without touching the source by hand; each edit is one undo step. Turn it off with **View > Click to Inspect Diagram Elements** to get the 1.4 click behaviour back.
- **Workspace Search and Diagrams sidebar views** – the sidebar now has four views: **Files | Search | Diagrams | Outline**. **Search** (`Ctrl+Shift+F`) searches the folder with **Match case**, **Whole word** and **Regex** (`Alt+C` / `Alt+W` / `Alt+R`) and groups results by file. **Diagrams** indexes every Mermaid diagram in the folder with a type badge, its title and `path:line`, plus a text filter and a type filter; click one to open it.
- **Presentation Mode and HTML slide decks** – `F5` presents the active document full screen as slides (`Shift+F5` starts from the slide at the cursor): arrow keys, `PgUp` / `PgDn`, `Space`, `Home` / `End` navigate, `Esc` exits, and a click on a diagram opens the lightbox. `F11` stays Focus Mode. Slides are split at `---` separators, else one slide per diagram with its heading, else at H1/H2 headings. **File > Export Slide Deck (HTML)…** (also in the toolbar **Export** menu, in **Batch Export Workspace…** as **Slide deck**, and on the command line as `--format deck`) writes one offline `{name}.deck.html` file that you can present in any browser or print one slide per page.

New in `Data`: `themes.json` (custom theme presets). New in `Data\settings.json`: `Appearance.ThemePreset`, `Search.MatchCase`, `Search.WholeWord`, `Search.Regex`. `session.json` also keeps the recently closed tabs and the Split Compare state.

### Command-line export in 1.5.0 (`--format deck`, `--theme`)

```powershell
MermaidDiagramApp.exe --export <file|folder> --format <html|svg|png|pdf|deck> [--output <path>] [--diagrams-only] [--theme <preset>]

# Every Markdown file of docs as an offline HTML slide deck (docs\intro.md -> out\intro.deck.html), sketch theme
MermaidDiagramApp.exe --export docs --format deck --theme forest-sketch --output out

# Diagrams of one file as SVG in the Midnight Neon colours
MermaidDiagramApp.exe -e .\design.md -f svg -t "Midnight Neon" -o .\diagrams
```

`--theme` (`-t`) takes a preset id (`builtin-forest-sketch`), its short name (`forest-sketch`) or its display name (`Forest Sketch`), case-insensitive; custom presets from `Data\themes.json` work too. Built-ins: `default`, `slate-editorial`, `forest-sketch`, `midnight-neon`, `warm-paper`, `high-contrast`. An unknown theme exits with code `2` and lists the available themes. Without `--theme` the output uses the default theme and is identical to 1.4 (the command line does not follow the theme picked in the app). `--format deck` writes `{stem}.deck.html` per file and, like HTML, does not need WebView2; with `--diagrams-only` each diagram becomes one slide with its heading.

## What's new in 1.4.0

- **Interactive diagram lightbox** – click any rendered diagram (or its **Expand** hover button, or **View > Expand Diagram Lightbox**) to open it in a full-window viewer: drag to pan, mouse wheel / `+` / `-` to zoom (the wheel zooms around the pointer), **Fit** (`0`) or actual size (`1`), and **Copy PNG** / **Copy SVG** right in the viewer's toolbar. `Esc` or a click on the backdrop closes it. Light and dark themes both supported.
- **Sync Scroll** – the editor and the preview now scroll together in Split view, in both directions. Headings and paragraphs stay lined up even when diagrams make the preview much taller than the source. Turn it off or on with **View > Sync Scroll** (remembered between launches). Clicking a line in the editor still highlights it in the preview, and clicking the preview still jumps the editor.
- **Mermaid templates and snippets (`Ctrl+K`)** – **Edit > Insert Mermaid Template / Snippet…** opens a picker with search, a category filter and a live code preview of the built-in starters (flowchart, sequence, class, state, ER, C4 architecture, Gantt, mind map) and your own snippets. **Insert** puts it at the cursor: a fenced ```` ```mermaid ```` block in Markdown, raw Mermaid in `.mmd` files. **Edit > Save Selection as Snippet…** saves the selection (or the diagram at the cursor) with a title, category and description to `Data\snippets.json`; custom snippets can be deleted from the picker.
- **Git status badges and Compare** – when the open folder is in a Git repository, the Files sidebar marks files as **M** (modified), **S** (staged), **U** (untracked), **D** (deleted), **R** (renamed) or **!** (conflict), and folders with changes get a dot. Badges refresh in the background when the folder opens, on **Refresh** and after every save. Right-click a file (or use **File > Compare with HEAD / Saved File…**) to see a line diff of the editor text against the last commit, or against the saved file when it isn't committed, with **+added / −removed** counts, a **Changes only** filter and **Copy as Unified Diff**. Git is optional; nothing changes without it.
- **Batch export and command-line export** – **File > Batch Export Workspace…** exports every Markdown / Mermaid file of a folder (default: the open workspace) as **HTML**, **SVG**, **PNG** or **PDF**, mirroring the folder structure, optionally just the Mermaid diagrams, with live progress and a summary (**Open output folder**). HTML files embed Mermaid, so they open offline. The same export runs headless from a terminal or CI with `--export` (see below).

New in `Data`: `snippets.json` (custom snippets). New in `Data\settings.json`: `ViewLayout.SyncScrollEnabled`.

### Command-line export (`--export`)

```powershell
# Every .md / .mmd file of a folder to standalone HTML in docs\site (mirrors the folder structure)
MermaidDiagramApp.exe --export .\docs --format html --output .\docs\site

# Each Mermaid diagram of one Markdown file as PNG (one file per diagram)
MermaidDiagramApp.exe --export .\README.md --format png --output .\diagrams --diagrams-only

# One document to one PDF file
MermaidDiagramApp.exe -e .\design.md -f pdf -o .\design.pdf
```

No window is shown; progress and an `OK` / `FAIL` / `SKIP` line per output are printed to the console, and the exit code is `0` when everything was exported, `1` when something failed (or there was nothing to export) and `2` for an invalid command line. Without `--output`, files go to an `export` folder next to the input. HTML needs nothing else; SVG, PNG and PDF use the Microsoft Edge WebView2 Runtime (installed with Windows 11). Because the app is a Windows GUI program, wait for it in scripts: `start /wait MermaidDiagramApp.exe --export …` in `cmd`, or `Start-Process MermaidDiagramApp.exe -ArgumentList '--export','docs','--format','html' -Wait -PassThru` in PowerShell (`.ExitCode` holds the result).

## What's new in 1.3.0

- **Copy a diagram to the clipboard** – hover any rendered diagram (a ```` ```mermaid ```` block in Markdown or a standalone `.mmd` file) for **Copy PNG** and **Copy SVG** next to Zoom and Download. PNG is rendered from the vector diagram at a crisp **2x** on a white background (light palette, pastes cleanly into documents and chats); SVG copies standalone SVG markup. Also in **Edit > Copy Diagram as PNG (2x)** / **Copy Diagram as SVG** (the diagram most in view). A short note confirms "Diagram copied as PNG / SVG".
- **Folder workspace, Quick Open and Search in Workspace** – **File > Open Folder…** shows the folder's `.md`, `.mmd` and `.mermaid` files (folders first; `.git`, `node_modules`, `bin`, `obj` and `.vs` skipped) in a **Files** view that shares the left sidebar with **Outline** (compact Files | Outline switcher). A single click opens the file or switches to its tab; the folder is reopened on the next launch (**File > Close Folder** forgets it). **Ctrl+P** fuzzy-finds files across the folder and your open tabs (Up / Down / Enter / Esc). **Ctrl+Shift+F** searches the text of every file (match case optional; files over 2 MB skipped) and lists file, line and excerpt; clicking a result opens the file at that line, highlighted.
- **Click-to-jump Mermaid errors** – when a diagram has a syntax error, the preview shows **"Syntax error on line N — Click to jump to editor"** with the line in *your document* (fenced blocks are mapped to their position in the Markdown file; Mermaid's own comment / front-matter stripping is accounted for). Clicking it, or the **Mermaid error on line N** link in the status bar, shows the editor (Preview Only switches to Split), scrolls to the line, selects it and focuses the editor.
- **Focus / Presentation Mode (F11)** – full screen with only the rendered document: menu bar, toolbar, tabs, sidebar and status bar are hidden. `F11` (or `F5`, or **View > Focus / Presentation Mode**) toggles it, and `Esc` leaves it; your window size, maximized state, panel layout and sidebar come back exactly as they were, and the saved layout is never changed. `Ctrl+F11` keeps the previous windowed full-screen preview.
- **In-app update check** – **Help > Check for App Updates…** asks GitHub for the latest release and either says "You're up to date (v1.3.0)" or offers **Download** (the installer, or the release page), **Release notes** and **Skip this version**. A quiet check also runs shortly after startup at most once a day; skipped versions are not announced again (a manual check still shows them). Offline, rate-limited or missing releases never block the app.

New settings in `Data\settings.json`: `Workspace.LastFolder`, `Workspace.SidebarView`, `AppUpdate.LastCheckUtc`, `AppUpdate.SkippedVersion`.

## What's new in 1.2.0

- **Session restore** – your open tabs (order, active tab, editor and preview scroll positions) come back on the next launch. Opening a `.md` file from Explorer or the command line adds it to the restored tabs instead of replacing them. Files that were deleted or moved are skipped with a note in the status bar. Closing the window with unsaved changes now asks **Save all / Don't save / Cancel**.
- **Live reload** – every open file is watched. When another program (VS Code, Claude Code, git, ...) changes a file you haven't edited, the tab reloads automatically and keeps its scroll position. If you *have* unsaved edits, nothing is overwritten: an info bar offers **Reload from disk** or **Keep my changes**. Deleted or moved files are flagged too.
- **One-click export** – a new **Export** button in the toolbar (it repeats your last format) and a reorganized **File > Export** menu: **PDF** (clean print layout, light palette, diagrams kept on one page), **Standalone HTML** (a single file with inline CSS, diagrams and images, no external dependencies), **Diagram as SVG**, **Diagram as PNG** at 1x / 2x / 3x / custom scale (rendered from the vector diagram, so it stays sharp), and **Word document**. `Ctrl+Shift+E` exports a PDF.
- **Unified theme** – **View > Theme** (System / Light / Dark) or the toolbar theme button switches the whole window, the editor, the title bar and the preview together. The preview zoom (`Ctrl+=`, `Ctrl+-`, `Ctrl+0`, `Ctrl`+mouse wheel) and editor font size are remembered between launches.

Settings live in the `Data` folder next to the app: `settings.json` (`Appearance.Theme`, `View.PreviewZoom`, `View.EditorFontSize`, `Export.LastFormat`, `Export.PngScale`, plus the existing layout keys) and `session.json` (open tabs). Upgrading keeps the `Data` folder.

## Opening .md Files from Explorer

`MermaidDiagramApp.exe` accepts files on the command line and opens each one in a tab:

```powershell
MermaidDiagramApp.exe "C:\Docs\My Notes.md" .\other.md   # relative paths use the current directory
MermaidDiagramApp.exe --new-window README.md              # skip forwarding to a running instance
```

If the app is already running, files are forwarded to the existing window (new tab, window brought to the front).

To make double-clicking a `.md` file open it in the app (per-user, no admin needed):

```powershell
# From the portable folder (or scripts\ in the repo); add -ExePath if the exe is elsewhere
powershell -ExecutionPolicy Bypass -File .\register-md-association.ps1 [-IncludeMarkdownExtension] [-WhatIf]
# Undo (restores the previous .md default if one was saved)
powershell -ExecutionPolicy Bypass -File .\unregister-md-association.ps1
```

If another app is already your chosen `.md` default, Windows protects that choice: do a one-time
**Open with > Choose another app > Mermaid Diagram App > Always** (the script explains this and can open
Settings > Default apps with `-OpenDefaultAppsSettings`). The Inno Setup installer offers the same
association as an optional "Associate .md files" task.

## Product Backlog

### Epic 1: Core Application Infrastructure
**Goal:** Establish the foundational WinUI3 application structure

#### User Stories:
1. **US-001: Basic WinUI3 Application Window** (Story Points: 3)
   - **As a** user
   - **I want** to launch a modern WinUI3 desktop application with a clean interface
   - **So that** I can start creating UML diagrams
   - **Acceptance Criteria:**
     - Application launches without errors using WinUI3 framework
     - Main window displays with proper title, modern styling, and titlebar customization
     - Window is resizable with modern WinUI3 controls and animations

2. **US-002: Split Panel Layout with WinUI3** (Story Points: 5)
   - **As a** user
   - **I want** a split-screen interface using WinUI3 controls with text editor and preview panes
   - **So that** I can write Mermaid code and see UML diagrams simultaneously
   - **Acceptance Criteria:**
     - Left pane contains modern WinUI3 text editor control
     - Right pane contains WebView2 for preview area
     - SplitView or Grid with GridSplitter for adjustable layout
     - Responsive design with WinUI3 adaptive layouts

3. **US-003: Class Diagram Rendering** (Story Points: 8)
   - **As a** developer
   - **I want** to create and visualize UML class diagrams
   - **So that** I can design software architecture effectively
   - **Acceptance Criteria:**
     - WebView2 control displays Mermaid class diagrams
     - Supports classes, interfaces, relationships (inheritance, composition, aggregation)
     - Proper UML notation and styling

4. **US-004: Sequence Diagram Support** (Story Points: 8)
   - **As a** developer
   - **I want** to create UML sequence diagrams
   - **So that** I can document system interactions and workflows
   - **Acceptance Criteria:**
     - Supports actors, objects, lifelines
     - Message types: synchronous, asynchronous, return
     - Activation boxes and notes

5. **US-005: Live Preview for UML** (Story Points: 5)
   - **As a** user
   - **I want** UML diagrams to update automatically as I type
   - **So that** I can see changes in real-time
   - **Acceptance Criteria:**
     - Diagram updates within 1 second of typing
     - No flickering during updates
     - Invalid UML syntax shows error message

### Epic 2: UML Diagram Support (Priority Focus)
**Goal:** Implement comprehensive UML diagram rendering functionality

#### User Stories:
6. **US-006: State & Activity Diagrams** (Story Points: 8)
   - **As a** developer
   - **I want** to create UML state and activity diagrams
   - **So that** I can model system behavior and processes
   - **Acceptance Criteria:**
     - State diagrams with states, transitions, events
     - Activity diagrams with actions, decisions, flows
     - Proper UML symbols and notation

7. **US-007: Additional Diagram Types** (Story Points: 5)
   - **As a** user
   - **I want** to create other Mermaid diagram types
   - **So that** I can use the tool for various documentation needs
   - **Acceptance Criteria:**
     - Supports flowcharts and Gantt charts
     - Supports pie charts and Git graphs
     - Template examples available for each type

### Epic 3: File Operations
**Goal:** Enable users to save, load, and manage their diagram files

#### User Stories:
8. **US-008: New File with UML Templates** (Story Points: 3)
   - **As a** user
   - **I want** to create new files with UML templates
   - **So that** I can start UML projects quickly
   - **Acceptance Criteria:**
     - "New" menu with UML template options
     - Prompts to save unsaved changes
     - Default templates for class, sequence, state diagrams

9. **US-009: Save & Open Files** (Story Points: 5)
   - **As a** user
   - **I want** to save and open .mmd files
   - **So that** I can persist my UML designs
   - **Acceptance Criteria:**
     - Save dialog with .mmd extension filter
     - Open dialog loads file content into editor
     - Recent files menu (last 5 files)

10. **US-010: Export UML Diagrams** (Story Points: 8)
    - **As a** developer
    - **I want** to export UML diagrams as high-quality images
    - **So that** I can include them in technical documentation
    - **Acceptance Criteria:**
      - Export to PNG format with high resolution
      - Export to SVG format for scalability
      - Configurable image size and quality

### Epic 4: Enhanced UML Editor Features
**Goal:** Improve the UML editing experience with specialized features

#### User Stories:

12. **US-012: Visual Diagram Builder** (Story Points: 13)
    - **As a** new user
    - **I want** a visual interface to build diagrams without writing code
    - **So that** I can create diagrams easily without needing to learn Mermaid syntax first.
    - **Acceptance Criteria:**
        - A new 'Builder' panel is available in the UI.
        - Users can add, edit, and connect nodes/elements using buttons and forms.
        - The editor automatically generates the corresponding Mermaid syntax in real-time.
        - The feature supports at least one diagram type, like flowcharts, initially.

### Epic 5: Application Maintenance & DevOps
**Goal:** Improve the long-term maintainability and reliability of the application.

#### User Stories:
13. **US-013: Mermaid.js Version Checker** (Story Points: 3)
    - **As a** developer
    - **I want** the application to automatically check for new versions of Mermaid.js
    - **So that** I can keep the rendering engine up-to-date and leverage the latest features and fixes.
    - **Acceptance Criteria:**
        - On startup, the app queries a CDN for the latest Mermaid.js version.
        - The latest version is compared against the bundled version.
        - If a newer version is available, an `InfoBar` is displayed to the user.
        - The check does not block the UI or startup process.

### Epic 6: Advanced & Professional Features
**Goal:** Enhance the application with professional-grade features for power users.

#### User Stories:
14. **US-014: Cloud Sync & Collaboration** (Story Points: 13)
    - **As a** user
    - **I want** to save my diagrams to a cloud service (e.g., OneDrive)
    - **So that** I can access them from multiple devices and collaborate with my team.

15. **US-015: Custom Theme & Style Editor** (Story Points: 8)
    - **As a** user
    - **I want** a UI to customize diagram colors and styles
    - **So that** I can match my company's branding or my personal preferences.

16. **US-016: Code Snippets Library** (Story Points: 5)
    - **As a** developer
    - **I want** a library of reusable Mermaid code snippets
    - **So that** I can build complex diagrams more quickly.

17. **US-017: Presentation Mode** (Story Points: 3)
    - **As a** user
    - **I want** a full-screen, distraction-free presentation mode
    - **So that** I can clearly present my diagrams during meetings.

18. **US-018: Full-Screen Preview** (Story Points: 5)
    - **As a** user
    - **I want** to view the diagram preview in full-screen mode
    - **So that** I can focus on the diagram without distractions.
    - **Acceptance Criteria:**
        - A keyboard shortcut (e.g., F11) or a UI button toggles full-screen mode.
        - In full-screen mode, the menu bar and editor are hidden.
        - Pressing the shortcut or 'Esc' key exits full-screen mode.

19. **US-011: UML Syntax Highlighting** (Story Points: 8)
    - **As a** developer
    - **I want** syntax highlighting optimized for UML code
    - **So that** I can write UML diagrams more efficiently
    - **Acceptance Criteria:**
      - UML keywords highlighted (class, interface, extends, implements)
      - Relationship symbols properly colored
      - Error highlighting for invalid UML syntax

## Sprint Planning

### Sprint 1: Foundation (Weeks 1-2)
**Sprint Goal:** Establish core application structure and basic UI

**Sprint Backlog:**
- US-001: Basic WinUI3 Application Window (3 SP)
- US-002: Split Panel Layout with WinUI3 (5 SP)
- US-008: New File with UML Templates (3 SP)

**Total Story Points:** 11
**Sprint Deliverable:** Working WinUI3 application with UML-focused interface

### Sprint 2: Core UML Support (Weeks 3-4)
**Sprint Goal:** Implement primary UML diagram types with live preview

**Sprint Backlog:**
- US-003: Class Diagram Rendering (8 SP)
- US-005: Live Preview for UML (5 SP)

**Total Story Points:** 13
**Sprint Deliverable:** Functional UML class diagram editor with real-time preview

### Sprint 3: Extended UML & File Operations (Weeks 5-6)
**Sprint Goal:** Add sequence diagrams and file management

**Sprint Backlog:**
- US-004: Sequence Diagram Support (8 SP)
- US-009: Save & Open Files (5 SP)

**Total Story Points:** 13
**Sprint Deliverable:** Multi-UML-type editor with file management

### Sprint 4: Advanced UML Features (Weeks 7-8)
**Sprint Goal:** Complete UML support and add professional features

**Sprint Backlog:**
- US-006: State & Activity Diagrams (8 SP)
- US-010: Export UML Diagrams (8 SP)

**Total Story Points:** 16
**Sprint Deliverable:** Production-ready UML-focused Mermaid editor

### Sprint 5: Extended Diagram Support & Editor Polish (Weeks 9-10)
**Sprint Goal:** Broaden diagram support beyond UML and improve the code editing experience.

**Sprint Backlog:**
- US-007: Additional Diagram Types (5 SP)

**Total Story Points:** 13
**Sprint Deliverable:** An editor with support for common non-UML diagrams and enhanced syntax highlighting.

### Sprint 6: Editor Enhancements & Presentation (Weeks 11-12)
**Sprint Goal:** Enhance the editing experience and add a focused presentation feature.

**Sprint Backlog:**
- US-018: Full-Screen Preview (5 SP)

**Total Story Points:** 5
**Sprint Deliverable:** An editor with a full-screen preview mode for diagrams.

### Sprint 7: Maintenance & Reliability (Weeks 13-14)
**Sprint Goal:** Improve the application's long-term maintainability.

**Sprint Backlog:**
- US-013: Mermaid.js Version Checker (3 SP)

**Total Story Points:** 3
**Sprint Deliverable:** An application that can notify the user about available Mermaid.js updates.

### Sprint 8: Advanced Editing Features (Weeks 15-16)
**Sprint Goal:** Introduce advanced, user-friendly diagram creation tools.

**Sprint Backlog:**
- US-012: Visual Diagram Builder (13 SP)

**Total Story Points:** 13
**Sprint Deliverable:** A visual builder to facilitate diagram creation for new users.

### Sprint 9: Advanced Highlighting & Presentation (Weeks 17-18)
**Sprint Goal:** Enhance the editing and presentation experience with advanced features.

**Sprint Backlog:**
- US-017: Presentation Mode (3 SP)

**Total Story Points:** 3
**Sprint Deliverable:** An editor with a dedicated presentation mode.

### Sprint 10: Professional Features (Weeks 19-20)
**Sprint Goal:** Enhance the application with professional-grade features for power users.

**Sprint Backlog:**
- US-015: Custom Theme & Style Editor (8 SP)
- US-016: Code Snippets Library (5 SP)

**Total Story Points:** 13
**Sprint Deliverable:** An editor with theme customization and a library of reusable code snippets.

## Definition of Done
- [ ] Code is written and tested
- [ ] Feature works as described in acceptance criteria
- [ ] Code is reviewed (if team size > 1)
- [ ] No critical bugs remain
- [ ] User documentation updated
- [ ] Feature is demonstrated to stakeholders

## Risk Management
- **Technical Risk:** WebView2 compatibility → Mitigation: Use latest WebView2 version
- **Performance Risk:** Large diagrams causing lag → Mitigation: Implement debounced updates
- **Scope Risk:** Feature creep → Mitigation: Strict adherence to sprint commitments

## Success Metrics
- Application launches successfully on Windows 10/11
- Supports all major UML diagram types
- Export functionality works for PNG/SVG formats
- User can create, edit, save, and load diagram files
- Real-time preview with < 1 second update time

## Future Considerations / Backlog