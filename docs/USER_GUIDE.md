# User Guide

Welcome to the Mermaid Diagram App! This guide will walk you through its features and how to use them.

## 1. The Interface

The main window is split into two sections:

- **Code Editor (Left)**: This is where you write and edit your Mermaid diagram syntax or Markdown documentation.
- **Preview Panel (Right)**: This panel shows a live rendering of the diagram or Markdown content from the code editor.
- **Window Title**: When you open or save a file, the filename is displayed in the window title bar (e.g., "MyDiagram.mmd - Mermaid Diagram Editor").

You can resize these panels by dragging the vertical splitter between them.

### Content Type Support

The application automatically detects and renders two types of content:

- **Mermaid Diagrams** (`.mmd` files): UML diagrams, flowcharts, sequence diagrams, etc.
- **Markdown Documents** (`.md`, `.markdown` files): Technical documentation with optional embedded Mermaid diagrams

The status bar at the bottom shows the current rendering mode (e.g., "Mermaid Diagram" or "Markdown Document").

## 2. Creating a New Diagram

You can start a new diagram in two ways:

- **Blank Diagram**: Simply start typing in the code editor.
- **From a Template**: Go to the `New` menu and select one of the available diagram templates (e.g., `Class Diagram`, `Sequence Diagram`). This will load a basic example into the editor to get you started.

## 3. Live Preview

As you type in the code editor, the preview panel will automatically update every half-second to reflect your changes. 

If there is an error in your Mermaid syntax, the preview panel will display a red error message from the Mermaid.js library, helping you to debug your diagram.

## 4. Opening and Saving Files

### Opening a File

1.  Go to `File` > `Open`.
2.  A file dialog will appear.
3.  Select a Mermaid diagram file (`.mmd`) or Markdown file (`.md`, `.markdown`).
4.  The content of the file will be loaded into the code editor, and the preview will update.
5.  The filename will appear in the window title bar.

### Saving a File

1.  Go to `File` > `Save`.
2.  A file dialog will appear.
3.  Choose a location, enter a file name, and click `Save`.
4.  The current content of the code editor will be saved to the specified file.

## 5. Exporting Diagrams

You can export your diagram as an image in either SVG or PNG format.

### Exporting to SVG

1.  Go to `Export` > `Export as SVG`.
2.  A file dialog will appear.
3.  Choose a location, enter a file name, and click `Save`.
4.  The currently rendered diagram will be saved as a `.svg` file.

### Exporting to PNG

1.  Go to `Export` > `Export as PNG`.
2.  A file dialog will appear.
3.  Choose a location, enter a file name, and click `Save`.
4.  The currently rendered diagram will be saved as a `.png` file.

## 6. Working with Markdown Documents

The application provides full support for Markdown documents with embedded Mermaid diagrams.

### Creating Markdown Files

1. Create a new file or open an existing `.md` file
2. Write standard Markdown content (headings, lists, tables, code blocks, etc.)
3. The preview panel will render the formatted Markdown

### Embedding Mermaid Diagrams in Markdown

You can include Mermaid diagrams within Markdown documents using code blocks:

```markdown
# My Documentation

Here's a class diagram:

```mermaid
classDiagram
    class Animal {
        +String name
        +void eat()
    }
```

More text here...
```

The embedded diagrams will render inline within your Markdown preview.

### Image Support

Markdown images are fully supported, including local file paths:

```markdown
![Diagram](./images/diagram.png)
![Screenshot](C:\Users\Documents\screenshot.png)
```

Both relative and absolute paths work. The application automatically resolves local paths.

## 7. Markdown Style Settings

You can customize how Markdown content is displayed in the preview.

### Accessing Style Settings

1. Go to `View` > `Markdown Style Settings...`
2. A dialog will open showing customization options

### Available Settings

**Font Settings:**
- **Font Size**: Adjust text size (10-32px, default: 16px)
- **Font Family**: Choose from system fonts (Segoe UI, Arial, Georgia, etc.)
- **Line Height**: Control spacing between lines (1.0-3.0, default: 1.6)

**Layout Settings:**
- **Maximum Content Width**: Set max width for readability (0-2000px, default: 900px, 0 = no limit)

**Code Block Settings:**
- **Code Font Size**: Adjust code block text size (8-24px, default: 14px)
- **Code Font Family**: Choose monospace font (Consolas, Monaco, Courier New, etc.)

### Using the Settings Dialog

1. Adjust sliders and dropdowns to customize appearance
2. View live preview at the bottom of the dialog
3. Click **Save** to apply changes (takes effect immediately)
4. Click **Reset to Defaults** to restore original settings
5. Click **Cancel** to discard changes

**Note:** Style settings only apply to Markdown documents, not Mermaid diagrams. If you open the settings while viewing a Mermaid diagram, you'll see an informational message.

## 8. Rendering Mode Control

The application automatically detects whether your content is a Mermaid diagram or Markdown document.

### Automatic Detection

- **`.mmd` files**: Always rendered as Mermaid diagrams
- **`.md` files**: Analyzed for content type
  - If the file starts with Mermaid diagram syntax, rendered as Mermaid
  - Otherwise, rendered as Markdown

### Status Indicator

The status bar shows the current rendering mode:
- **"Mermaid Diagram"**: Content is being rendered as a diagram
- **"Markdown Document"**: Content is being rendered as formatted text

### Manual Override

If automatic detection doesn't work as expected, you can manually override it:

1. Click the **"Rendering Mode"** button in the status bar
2. Select from the menu:
   - **Auto-detect**: Let the app determine the type (default)
   - **Force Mermaid**: Always render as Mermaid diagram
   - **Force Markdown**: Always render as Markdown document

The override applies only to the current session. Reopening the file resets to auto-detect.

## 9. Syntax Checker & Fixer

The application includes a powerful syntax checker that detects and fixes common Mermaid syntax issues.

### Running the Syntax Checker

**Method 1:** Press `F7` on your keyboard  
**Method 2:** Go to `Edit` > `Check & Fix Mermaid Syntax`

**Note:** The syntax checker only works with Mermaid diagram files (`.mmd`), not Markdown files.

### What It Detects

The syntax checker finds common issues:

1. **Unicode Dashes**: En-dashes (–) and em-dashes (—) that should be hyphens (-)
2. **Unicode Arrows**: Arrow characters (→, ←, ↔) that cause parsing errors
3. **Smart Quotes**: Curly quotes (" " ' ') that should be straight quotes (" ')
4. **Line Breaks**: `\n` escape sequences in labels that should be `<br/>` tags
5. **Parentheses Issues**: Problematic parentheses usage in labels

### Using the Syntax Issues Dialog

When you run the checker, a dialog appears showing all detected issues:

1. **Issue List**: Each issue shows:
   - Line and column number
   - Issue type and severity (Error/Warning/Info)
   - Description of the problem
   - Original text and suggested replacement

2. **Selection Controls**:
   - Check/uncheck individual issues to fix
   - **Select All**: Check all issues
   - **Deselect All**: Uncheck all issues
   - Filter by type (Unicode Dashes, Line Breaks, etc.)

3. **Preview Panel**:
   - Click an issue to see before/after comparison
   - Shows the surrounding code context
   - Highlights the specific change

4. **Applying Fixes**:
   - Review selected issues
   - Click **Apply Fixes** to update your code
   - The editor updates immediately
   - Use `Ctrl+Z` to undo if needed

### Tips

- The checker runs **manually only** - it never interrupts your work
- Review each issue before applying fixes
- You can selectively fix only certain types of issues
- All fixes are applied atomically (all at once)

## 10. Diagnostics and Logs

The app records diagnostic information to rotating log files so you can troubleshoot rendering or update issues.

* **Accessing logs in-app**  
  Open the `Help` menu and choose `Diagnostics`. From there you can open either the current log file or the entire log folder. The app will launch your default editor or file explorer.

* **Log file location**  
  Log files are stored under the app's local data directory inside a `Logs` folder. On Windows this is typically:  
  `%LocalAppData%\Packages\<AppPackageId>\LocalState\Logs`

* **Rolling behaviour**  
  Each log file is capped in size; older files are archived automatically, ensuring recent activity is always available without consuming excessive disk space.

* **When to review logs**  
  - Mermaid preview stays stuck on "Loading Mermaid.js…"  
  - Updates fail or Mermaid assets are not copied  
  - Export commands return an unexpected error dialog

## 11. Keyboard Shortcuts

The application provides several keyboard shortcuts to improve your workflow. These shortcuts work regardless of whether the code editor or preview panel has focus.

### Available Keyboard Shortcuts

| Shortcut | Action | Description |
|----------|--------|-------------|
| `Ctrl+S` | Save current file | Saves the current diagram or document to disk |
| `Ctrl+O` | Open file | Opens the file picker to load a diagram or document |
| `Ctrl+N` | New file | Creates a new blank diagram |
| `Ctrl+P` | Quick Open | Fuzzy-find a file in the open folder or an open tab |
| `Ctrl+Shift+F` | Search in Workspace | Opens the sidebar **Search** view and focuses the search box (see section 15) |
| `Alt+C` / `Alt+W` / `Alt+R` | Match case / Whole word / Regex | Toggle the search options while the sidebar search box has focus |
| `Ctrl+K` | Insert Mermaid Template / Snippet | Opens the template and snippet picker (see section 14) |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Next / previous tab | Cycles through the open tabs |
| `Ctrl+Shift+T` | Reopen Closed Tab | Reopens the most recently closed file at its old position |
| `Ctrl+\` | Split Compare | Shows or hides the compare pane next to the preview |
| `Ctrl+Shift+G` | Git Diagram Diff & Timeline | Opens or closes the diagram history bar for the active file (see section 16) |
| `Ctrl+Shift+M` | Canvas Edit Toolbar | Shows or hides the canvas editing toolbar over the preview: flowcharts (section 16), sequence, ER and class diagrams (section 17) |
| `Ctrl+Shift+C` | Copy Diagram Image (High-DPI) | Copies the diagram most in view as a 2x/3x/4x PNG (optionally transparent) or SVG, per **Edit > High-DPI Copy Options** (before 1.6.0: a 2x PNG on white) |
| `V` `N` `C` `S` `Del` | Canvas tools | Select, Add Node, Connect, Change Shape, Delete, while Canvas Edit is on and the preview has focus |
| `P` `M` `E` / `N` `A` `R` | Canvas tools (sequence / ER and class) | Sequence: Participant, Message, Edit Label. ER and class: Entity or Class, Attribute or Member, Relate. `V` selects and `Del` deletes in every family |
| `Ctrl+Shift+A` | AI Copilot Panel | Opens or closes the AI Copilot panel and focuses its prompt box (see section 17) |
| `Ctrl+Enter` / `Escape` | Run / cancel AI request | In the AI Copilot prompt box: run the current mode; `Escape` cancels a running request |
| `Ctrl+Shift+B` | Workspace Explorer | Shows the sidebar Explorer and focuses its filter box; press again while it has focus to close the sidebar (see section 17) |
| `Ctrl+Shift+N` | Modern Diagram Studio | Opens the template, icon and snippet gallery (see section 17) |
| `Ctrl+Shift+L` | Visual Style Inspector | Opens the Tool Drawer on **Style**; press again while that tab is shown to close the drawer (see section 18) |
| `Ctrl+Shift+K` | Icon & Shape Packs | Opens the Tool Drawer on **Icons** and focuses its search box; press again to close (see section 18) |
| `Ctrl+Shift+U` | Publish & Sync | Opens the Tool Drawer on **Publish** for the active file (see section 18) |
| `Ctrl+Shift+H` | LAN Co-Edit | Opens the co-edit popover: Host / Join, or the live session (see section 18) |
| `Alt+Left` / `Alt+Right` / `Alt+Up` | Sub-diagram Back / Forward / Up | Moves through the drill-down trail while the breadcrumb bar shows one (see section 18) |
| `F11` | Focus Mode | Full screen with only the rendered preview; press again or `Escape` to restore your layout |
| `F5` | Presentation Mode | Presents the active document as slides from slide 1; press again or `Escape` to stop (in 1.3.0 and 1.4.0 `F5` was a Focus Mode alias) |
| `Shift+F5` | Present from Current Slide | Starts the presentation at the slide that contains the cursor line |
| `→` `↓` `PgDn` `Space` `Enter` | Next slide | While presenting |
| `←` `↑` `PgUp` `Shift+Space` `Backspace` | Previous slide | While presenting |
| `Home` / `End` | First / last slide | While presenting |
| `Escape` | Exit Presentation / Focus Mode / full-screen preview | Closes the lightbox first if it is open, then leaves Presentation Mode, Focus Mode (when no dialog, Quick Open or Find bar is open) or the full-screen preview |
| `F7` | Check & Fix Mermaid Syntax | Opens the syntax checker dialog (Mermaid files only) |
| `Ctrl+F11` | Full-screen preview | Preview fills the window (menu bar hidden), without going full screen |
| `Ctrl+F5` | Refresh preview | Forces the preview panel to re-render |

### Understanding F11 vs Ctrl+F11

**F11 (Focus Mode)** switches the window to full screen and hides the menu bar,
toolbar, tab bar, sidebar and status bar so the rendered document fills the screen. Press `F11`
again, or `Escape`, to get back exactly the window size, panels and sidebar you had.
If Windows intercepts F11 on your keyboard (for example as a media key), use
**View > Focus Mode**.

**F5 (Presentation Mode)** is new in 1.5.0: it shows the document as slides instead of one long
page (see "Presentation Mode and Slide Decks" in section 15). Before 1.5.0, `F5` was a second key
for Focus Mode.

**Ctrl+F11 (Full-screen preview)** keeps the normal window but gives the whole editor area to the
preview and hides the menu bar. Press `Ctrl+F11` or `Escape` to return.

### Keyboard Shortcuts from Any Focus Location

All keyboard shortcuts work consistently whether you're focused on:
- The code editor (left panel)
- The preview panel (right panel)
- Menu items or other UI elements

This means you don't need to click back to the editor to use shortcuts like `F7`, `F11` or `Ctrl+P` - they work from anywhere in the application.

### First-Time Tip

When you first use the application, you may see a helpful tip about using `Ctrl+F11` if `F11` doesn't work on your system. You can dismiss this tip and choose not to see it again.

### Troubleshooting Keyboard Shortcuts

**Problem: F11 doesn't toggle full-screen mode**

*Cause:* Windows is intercepting the F11 key before it reaches the application. This is common on systems where F11 is mapped to system functions like volume control or other hardware features.

*Solution:* Use `Ctrl+F11` instead. This alternative shortcut is not intercepted by Windows and provides the same functionality.

**Problem: Keyboard shortcuts don't work when preview has focus**

*Cause:* This should not happen in the current version. The application intercepts keyboard events from the preview panel (WebView2) and forwards them to the shortcut handler.

*Solution:* If you experience this issue:
1. Try clicking on the code editor and using the shortcut
2. Use the menu items as an alternative (e.g., View > Full Screen Preview)
3. Check the application logs (Help > Diagnostics) for any errors
4. Restart the application

**Problem: F7 syntax checker doesn't open**

*Cause:* The syntax checker only works with Mermaid diagram files (`.mmd`), not Markdown files.

*Solution:* 
1. Verify you're working with a `.mmd` file (check the window title)
2. If working with Markdown, the syntax checker is not available
3. Try using the menu: Edit > Check & Fix Mermaid Syntax

**Problem: Shortcuts work inconsistently**

*Cause:* Another application or system utility may be intercepting certain key combinations.

*Solution:*
1. Check for other running applications that use global hotkeys
2. Try the alternative shortcuts (e.g., use Ctrl+F11 instead of F11)
3. Use menu items as a fallback
4. Restart the application to reset the keyboard event handlers

**Problem: Escape doesn't exit full-screen mode**

*Cause:* The application may not be in full-screen or presentation mode, or focus may be on a dialog.

*Solution:*
1. Verify you're actually in full-screen or presentation mode
2. If a dialog is open, Escape will close the dialog instead
3. Try pressing Escape again after closing any dialogs
4. Use the View menu to exit full-screen mode manually

## 12. Visual Diagram Builder

**Full documentation available:** [`docs/user-guides/visual-diagram-builder-guide.md`](user-guides/visual-diagram-builder-guide.md)

The application will soon feature a professional drag-and-drop visual editor for creating diagrams without writing code.

## 13. Tips & Best Practices

### For Mermaid Diagrams
- Use straight quotes (`"`) not curly quotes (`"` )
- Use hyphens (`-`) not en-dashes (`–`) or em-dashes (`—`)
- Use `<br/>` for line breaks in labels, not `\n`
- Run the syntax checker (`F7`) if diagrams don't render

### For Markdown Documents
- Customize font settings for better readability
- Use embedded Mermaid diagrams for technical documentation
- Local images work with both relative and absolute paths
- Set max content width for comfortable reading

### General
- The window title shows your current filename
- Status bar indicates current rendering mode
- Settings are saved automatically and persist across sessions

## 14. New in Version 1.4.0

Version 1.4.0 adds five features. None of them adds buttons to the toolbar: they live in the menus,
the Files sidebar's right-click menu, keyboard shortcuts and the dialogs described below.

### Diagram Lightbox (pan and zoom)

Click a rendered diagram in the preview — or its **Expand** button in the hover toolbar, or
**View > Expand Diagram Lightbox** for the diagram most in view — to open it in a full-window viewer.

| Action | How |
|--------|-----|
| Pan | Drag the diagram |
| Zoom around the pointer | Mouse wheel |
| Zoom in / out | `+` / `-` (or `Ctrl+=` / `Ctrl+-`), or the toolbar buttons |
| Fit to window / actual size | `0` / `1`, or the **Fit** button |
| Copy | **Copy PNG** (2x, white background) or **Copy SVG** in the viewer's toolbar |
| Close | `Esc`, the **Close** button, or a click on the backdrop |

Clicking a diagram still moves the editor to the diagram's source line, as before.

### Sync Scroll

In Split view the editor and the preview scroll together: scroll either one and the other follows.
The preview reports where each heading and paragraph is rendered, so sections stay aligned even
when diagrams make the preview much taller than the source. Pure `.mmd` diagrams scroll
proportionally.

* Turn it on or off with **View > Sync Scroll**. The choice is remembered between launches
  (`ViewLayout.SyncScrollEnabled` in `Data\settings.json`; on by default).
* Sync Scroll pauses while only one pane is visible (Editor Only / Preview Only), in Focus Mode,
  in the full-screen preview and while the diagram lightbox is open.
* Click-to-sync is unchanged and works even when Sync Scroll is off: clicking a line in the editor
  highlights it in the preview, and clicking an element in the preview jumps the editor to its line.

### Mermaid Templates and Snippets (`Ctrl+K`)

**Edit > Insert Mermaid Template / Snippet…** (`Ctrl+K`, from the editor or the preview) opens the
snippet picker:

* **Search** filters as you type (every word must match the title, category, description or code);
  `Up` / `Down` move through the list and `Enter` inserts.
* The **category** box narrows the list (All, Interaction, Process, Data, Architecture, Planning,
  Behavior, Ideas, Structure, plus your own categories).
* Each entry shows its title, category and description; your own snippets are marked **Custom**.
  The right side previews the Mermaid code.
* **Insert** (or a double-click) inserts the snippet at the cursor, replacing any selection. In a
  Markdown document it is wrapped in a ```` ```mermaid ```` fence on its own lines; in a `.mmd`
  file the raw Mermaid code is inserted. Insertion is a single undo step.
* **Delete** (custom snippets only) removes the snippet after a confirmation.

**Edit > Save Selection as Snippet…** saves the selected text — or, with nothing selected, the
```` ```mermaid ```` block around the cursor (the whole diagram in a `.mmd` file) — as a custom snippet.
Give it a title, a category (pick one or type a new one) and an optional description. Fences
around the code are removed automatically. Custom snippets are stored in `Data\snippets.json`.

### Git Status Badges and Compare

When the folder opened with **File > Open Folder…** is inside a Git repository, the **Files** view of
the sidebar marks changed files (Git must be installed; nothing changes without it):

| Badge | Meaning |
|-------|---------|
| **M** | Modified (not staged, or staged with further changes) |
| **S** | Staged changes |
| **U** | Untracked (new file) |
| **D** | Deleted |
| **R** | Renamed or copied |
| **!** | Merge conflict |
| **•** (on a folder) | The folder contains changed files |

Hover a badge for its meaning. Badges refresh in the background when the folder opens, when you
click **Refresh** in the sidebar header and after every save.

**Compare with HEAD / Saved File** shows what changed in a document:

* Right-click a file in the Files view and choose **Compare with HEAD / Saved File…**, or use
  **File > Compare with HEAD / Saved File…** for the active tab.
* The editor text (including unsaved edits) is compared with the last commit. Files that aren't
  committed yet are compared with the saved file instead.
* The dialog shows the **+added / −removed** line counts and the changed lines with old and new line
  numbers. **Changes only** (on by default) hides unchanged lines more than three lines away from a
  change; clear it to see the whole file. **Copy as Unified Diff** copies a standard unified diff.

The right-click menu also has **Open**, **Copy Path** and **Reveal in File Explorer**.

### Batch Export and Command-Line Export

**File > Batch Export Workspace…** exports every `.md`, `.markdown`, `.mmd` and `.mermaid` file of a
folder (`.git`, `node_modules`, `bin` and `obj` are skipped):

1. **Source folder** – defaults to the open workspace folder (or the active file's folder); use
   **Browse…** to pick another.
2. **Output folder** – defaults to an `export` folder inside the source; the folder structure is
   mirrored there.
3. **Format** – **HTML** (one self-contained page per file; Mermaid is embedded so it opens
   offline), **SVG** or **PNG** (one image per Mermaid diagram; PNG uses your last PNG export scale),
   or **PDF** (one PDF per file, same page setup as **File > Export > PDF**).
4. **Export Mermaid diagrams only** – for HTML and PDF, keeps only the ```` ```mermaid ```` blocks of
   Markdown files.

Click **Export** to start. A progress bar shows each file; **Cancel** stops after the current file
(files already written are kept). The summary lists how many files were exported, failed or skipped
(files without diagrams, for SVG / PNG) and offers **Open output folder**.

The same export runs without a window from a terminal or a CI job:

```powershell
MermaidDiagramApp.exe --export <file|folder> --format <html|svg|png|pdf|deck> [--output <path>] [--diagrams-only] [--theme <preset>]

# Examples
MermaidDiagramApp.exe --export .\docs --format html --output .\docs\site
MermaidDiagramApp.exe -e .\README.md -f png -o .\diagrams
MermaidDiagramApp.exe -e .\design.md -f pdf -o .\design.pdf
```

* `-e`, `-f` and `-o` are short forms; `--format` may be left out when `--output` ends in a format
  extension (`-o design.pdf`).
* Progress and one `OK` / `FAIL` / `SKIP` line per output are printed to the console.
* Exit codes: `0` everything exported, `1` at least one file failed (or nothing was exported),
  `2` invalid command line (the usage text is printed).
* HTML needs nothing else. SVG, PNG and PDF use the Microsoft Edge WebView2 Runtime; if it is
  missing those outputs fail with a clear message.
* The app is a Windows GUI program, so shells don't wait for it by default. Use
  `start /wait MermaidDiagramApp.exe --export …` in `cmd`, or in PowerShell
  `$p = Start-Process MermaidDiagramApp.exe -ArgumentList '--export','docs','--format','html' -Wait -PassThru; $p.ExitCode`.
* Since 1.7.0, `--diff-pr` compares the Mermaid diagrams of a branch or checks them for drift
  against the code (see "PR Diagram Diff and CI Drift Check (`--diff-pr`)" in section 17). Its exit
  codes differ: `2` means drift there.

## 15. New in Version 1.5.0

Version 1.5.0 adds five features: tab commands and Split Compare, Theme Studio with diagram theme
presets, the Diagram Inspector, the Search and Diagrams sidebar views, and Presentation Mode with
HTML slide deck export. Everything from earlier versions keeps working; the only changed keys are
`F5` (now Presentation Mode instead of a Focus Mode alias) and `Ctrl+Shift+F` (now opens the
sidebar Search view instead of an overlay).

### Tabs

Right-click a tab (or press `Shift+F10` / the Menu key on a focused tab) for its context menu:

| Item | What it does |
|------|--------------|
| **Close** | Closes the tab (asks to save unsaved changes) |
| **Close Others** | Closes every other tab, right to left. If you click **Cancel** on a save prompt, the remaining tabs stay open |
| **Close Tabs to the Right** | Closes the tabs after this one, same rules |
| **Reopen Closed Tab** | Same as `Ctrl+Shift+T` |
| **Compare with Active Tab** | Opens Split Compare with this tab beside the active one (not shown on the active tab) |
| **Copy Path** | Copies the file's full path (not shown for Untitled tabs) |
| **Reveal in File Explorer** | Shows the file in File Explorer (not shown for Untitled tabs) |

A **middle-click** on a tab closes it.

**Reopen Closed Tab** (`Ctrl+Shift+T`, or **File > Reopen Closed Tab**) brings back the most recently
closed file at its old position with its scroll positions. The app remembers the last 20 closed
files (the newest 10 are kept across launches in `Data\session.json`). Only saved files can be
reopened, not Untitled tabs. If a file has been deleted or moved since, it is skipped with a note
in the status bar; if it is already open, its tab is activated.

### Split Compare

**View > Split Compare** (`Ctrl+\`), or **Compare with Active Tab** in a tab's context menu, adds a
read-only compare pane to the right of the preview:

* The **target** list shows every open tab except the active one, plus **Open reference file…** to
  pick a file that is not open (reference files are not added as tabs; up to 5 MB).
* **Preview** shows the target rendered with the current theme and preset; **Source** shows its text.
  Unsaved edits in the compared tab are shown too.
* **Swap** makes the compared tab the active tab (and the previous active tab becomes the target).
* When you switch to the compared tab, the pane swaps to show your previous tab. When the compared
  tab is closed, the pane shows an empty state; it never closes on its own.
* Drag the splitter to resize; the width is remembered in the session, and the pane comes back
  on the next launch if it was open.
* Close it with `Ctrl+\` again or the **✕** button. It is hidden in Focus Mode and Presentation
  Mode, and unavailable while the Diagram Builder is open.

The editor and the compare pane do not scroll together.

### Theme Studio and Theme Presets

A **theme preset** sets the colours, font and look of every Mermaid diagram. It is independent of
the app theme (System / Light / Dark): a *paired* preset has a light and a dark palette and follows
the app theme, while a *light only* or *dark only* preset always uses one palette.

**View > Theme** lists the presets below the System / Light / Dark items; pick one to apply it
at once. The built-in presets are:

| Preset | Look |
|--------|------|
| **Default (Light / Dark)** | Mermaid's standard look, exactly as in earlier versions |
| **Slate Editorial** | Muted blue-grey, serif font |
| **Forest Sketch** | Greens and earth tones, **hand-drawn** sketch look |
| **Midnight Neon** | Dark only: near-black with cyan and magenta lines |
| **Warm Paper** | Light only: cream background, sepia lines |
| **High Contrast** | Pure black and white |

**View > Theme > Theme Studio…** opens the editor:

* The list on the left shows the built-in and your custom presets. **Duplicate** copies a preset so
  you can change it; **Delete** removes a custom preset.
* Edit the **Name**, **Mode** (Paired / Light only / Dark only), **Font**, the five palette colours
  (**Primary**, **Secondary**, **Tertiary**, **Line**, **Background**) and the **Hand-drawn sketch**
  switch. For a paired preset, the Light / Dark switch selects which palette you edit.
* The **live preview** renders a sample flowchart, sequence, state or class diagram exactly as it
  will look.
* Built-in presets can't be changed directly: editing one creates a draft that you keep with
  **Save as Custom Preset**. **Reset to Default** goes back to the Default preset.
* **Apply** uses the selected preset everywhere; **Cancel** discards unsaved edits.

Custom presets are saved in `Data\themes.json` (up to 50); the chosen preset is remembered as
`Appearance.ThemePreset` in `Data\settings.json`. If `themes.json` is damaged, it is renamed to
`themes.json.corrupt` and the built-in presets are used.

The active preset applies to the preview, the diagram lightbox, Split Compare and **all exports**
(PDF, standalone HTML, SVG, PNG, Copy PNG / SVG, Batch Export and slide decks). Exports use the
light palette unless the preset is dark only, so printed output stays readable.

### Diagram Inspector

Click an element of a rendered diagram — a node, subgraph title, participant or actor, state or
class — in the preview or in the lightbox:

1. The editor jumps to the element's line and **selects its label**.
2. The element stays outlined in the preview.
3. The **Inspect / Quick Edit** popover opens next to the element.

In the popover you can:

* **Rename the label.** Type the new label and press `Enter` or click **Apply**. The source is
  edited in place (quotes are added when the label needs them) as one undo step. Empty labels and
  line breaks are not allowed (use `<br/>` for a line break).
* **Set or remove a click link** (flowchart nodes and class diagrams only). Enter a URL and an
  optional tooltip; this writes a `click <id> href "URL" "Tooltip"` line in the same diagram.
  Clearing the URL and clicking **Apply** removes the link. Allowed links are `http`, `https`,
  `mailto` and relative paths; `javascript:`, `data:`, `vbscript:` and `file:` links are rejected.
* Click **Line N** or **Go to source** to close the popover and continue in the editor.

If you typed in the editor after the click, the edit is refused with "The source changed. Click
the element again." Clicking empty diagram space still opens the lightbox, and diagram types the
inspector doesn't know (Gantt, pie, …) behave as before.

To get the previous click behaviour back, turn off **View > Click to Inspect Diagram Elements**
(on by default). The inspector is off during a presentation, and clicks in the Split Compare pane
are ignored.

### Workspace Search and Diagrams Sidebar Views

The sidebar now has four views, switched with the icon tabs in its header or
**View > Sidebar View**: **Files | Search | Diagrams | Outline**. The last view used is remembered.

**Search** (`Ctrl+Shift+F`, or **Edit > Search in Workspace…**) opens the sidebar if needed, shows
the Search view and focuses the search box (a single-line editor selection is used as the query).

* Toggle **Match case** (`Aa`, `Alt+C`), **Whole word** (`ab`, `Alt+W`) and **Regex** (`.*`, `Alt+R`)
  next to the box. The toggles are remembered.
* Results are **grouped by file**, with a match count per file; collapse or expand a group with its
  chevron or `Left` / `Right`. Each match row shows the line number and the excerpt with the match
  highlighted.
* Click a match or press `Enter` to open the file at that line with the match selected. `Esc`
  clears the box (or returns to the editor when it is empty).
* The summary shows e.g. "37 matches in 9 files". Up to 500 results are listed; files over 2 MB are
  skipped. An invalid regular expression is reported in the summary.
* Without an open folder, the search covers the open tabs. Unsaved text in open tabs is searched
  instead of the file on disk.

**Diagrams** lists every Mermaid diagram in the open folder: the ```` ```mermaid ```` (or `~~~mermaid`)
blocks of Markdown files and every `.mmd` / `.mermaid` file.

* Each row shows a **type badge** (flowchart, sequence, class, state, er, gantt, …), the diagram's
  **title** (its front-matter or `title` line, else the nearest heading, else "file #n") and
  `relative/path.md:line`.
* Narrow the list with the **filter** box (matches title, heading, type and path) and the **type**
  list ("All types", "flowchart (12)", …).
* Click a diagram or press `Enter` to open the file at the diagram.
* The index updates when the folder is refreshed and when files are saved or changed on disk.

### Presentation Mode and Slide Decks

**Presentation Mode** shows the active document as full-screen slides:

* Start it with `F5` or **View > Presentation Mode** (from the first slide), or with `Shift+F5` /
  **View > Present from Current Slide** (from the slide that contains the cursor line).
* Navigate with `→` `↓` `PgDn` `Space` `Enter` (next), `←` `↑` `PgUp` `Shift+Space` `Backspace`
  (previous) and `Home` / `End` (first / last), or the small ‹ › buttons next to the slide counter.
  A progress bar runs along the bottom.
* Click a diagram on a slide to open it in the lightbox for panning and zooming; `Esc` closes the
  lightbox first.
* `Esc` or `F5` ends the presentation, restores your window layout and moves the editor to the
  slide you were on.

The slides use the active theme preset. **Focus Mode** (`F11`, **View > Focus Mode**) is still
available for reading the whole document full screen.

**How a document is split into slides:**

1. **`---` separators.** A line of three or more dashes after a blank line starts a new slide.
   Dashes inside code fences don't count, and a `---` directly under a line of text is a Markdown
   heading underline, not a separator. A front-matter block at the top is never a separator (its
   `title:` becomes the deck title).
2. Without separators, **one slide per Mermaid diagram**, together with its heading and the text
   between that heading and the diagram. Text before the first diagram becomes a title slide, and
   text after the last one a final slide.
3. Without separators or diagrams, a new slide at each **H1 / H2 heading**.
4. Otherwise (including a `.mmd` file) the whole document is **one slide**.

**Export Slide Deck (HTML)** writes the slides to a single offline HTML file (`{name}.deck.html`)
that you can present in any browser:

* **File > Export Slide Deck (HTML)…**, or **Slide Deck (HTML)…** in the toolbar **Export** menu.
* In **File > Batch Export Workspace…**, choose the **Slide deck** format (one deck per Markdown
  file) and pick a **Diagram theme** (defaults to the active preset). **Export Mermaid diagrams only**
  makes one slide per diagram with its heading.
* From the command line: `--format deck`, optionally with `--theme` (see below).

In the deck, use the same keys as in Presentation Mode, click the left or right edge of the page
to go back or forward, or open `deck.html#/3` to start at slide 3. Printing the deck prints
**one slide per page**. The file has no external links or downloads.

### Command-Line Export: Slide Decks and Themes

The `--export` command line from section 14 gains the `deck` format and a `--theme` option:

```powershell
MermaidDiagramApp.exe --export <file|folder> --format <html|svg|png|pdf|deck> [--output <path>] [--diagrams-only] [--theme <preset>]

# Examples
MermaidDiagramApp.exe --export docs --format deck --theme forest-sketch --output out
MermaidDiagramApp.exe -e .\design.md -f pdf -t "High Contrast" -o .\design.pdf
```

* `-t` / `--theme` accepts a preset id (`builtin-forest-sketch`), its short name (`forest-sketch`)
  or its display name (`Forest Sketch`), case-insensitive. Built-in short names: `default`,
  `slate-editorial`, `forest-sketch`, `midnight-neon`, `warm-paper`, `high-contrast`. Custom presets
  from `Data\themes.json` can be used too.
* An unknown theme stops with exit code `2` and lists the available themes.
* Without `--theme`, the Default preset is used and the output is identical to 1.4.0; the command
  line does not follow the preset chosen in the app.
* `--format deck` writes `{stem}.deck.html` for each file and, like HTML, does not need WebView2.

## 16. New in Version 1.6.0

Version 1.6.0 adds a **Tools** menu (between **View** and **Help**) with **Generate from Folder…**,
**Git Diagram Diff & Timeline** (`Ctrl+Shift+G`) and **Watch & Auto-Export…**, plus five features.
Earlier "New in" sections still apply.

### Canvas Edit Toolbar (`Ctrl+Shift+M`)

**View > Canvas Edit Toolbar** shows a small toolbar at the top of the preview. It edits
**flowcharts** (`graph` / `flowchart`), in `.mmd` files and in every ```` ```mermaid ```` block of a
Markdown file. Mermaid still lays the diagram out: the toolbar changes the source, never positions.

* **Select** (`V`): click a node or an edge to select it. With Click to Inspect on, clicking a node
  also opens the Diagram Inspector.
* **Add Node** (`N`): pick a shape from the drop-down (rectangle, rounded, decision, database,
  circle), click inside a diagram, type a label and press `Enter`. The new node is selected, ready
  to connect.
* **Connect** (`C`): click the source node, then the target node, type an optional edge label and
  press `Enter`. The edge style (arrow `-->`, dotted `-.->`, thick `==>`) is next to the button.
  Connect stays on so you can draw chains; `Esc` returns to Select.
* **Shape** (`S`): changes the selected node's shape, keeping its label.
* **Delete** (`Del` or `Backspace`): deletes the selected node with its edges, or the selected edge.
  `click`, `style` and `class` lines that name the node are cleaned up and `linkStyle` numbers are
  renumbered.

Every action is **one undo step** in the editor; `Ctrl+Z` / `Ctrl+Y` also work while the preview has
focus. The toolbar is hidden while presenting, in the lightbox and in Diagram History, and it is off
at every launch. For flowchart nodes the Diagram Inspector popover also offers **Shape**,
**Connect to…** and **Delete node**, with or without the toolbar.

### Git Diagram Diff & Timeline (`Ctrl+Shift+G`)

For a saved file in a Git repository, **Tools > Git Diagram Diff & Timeline** opens a bar above the
preview:

* **Timeline**: the commits that changed the file, newest first (renames are followed). Click one
  to compare with it.
* **Before** / **After**: a commit, **Saved file on disk** (when you have unsaved edits) or
  **Working tree (unsaved editor)**. By default After is your editor text and Before is the newest
  commit that differs from it.
* **Diagram**: shown when the document has several diagrams.
* Badges count added (`+`), removed (`−`) and modified (`~`) nodes and edges. The preview shows both
  versions side by side: removed items are marked in Before, added items in After, modified items
  in both. **Dim unchanged** fades everything else. Flowcharts, sequence, class, state and ER
  diagrams get visual highlights; other types fall back to a text diff.
* **Restore to Editor** replaces this diagram (or, from its menu, the whole file) in the editor with
  the Before version. It asks first, is one undo step and never writes the file.
* **Export Diff HTML…** saves a self-contained report (both diagrams and a change table) with no
  scripts, which opens offline.

`Esc`, the close button, `Ctrl+Shift+G` or switching tabs closes the bar. Git is only read, always
without a shell, and commit ids are validated.

### Generate from Folder

**Tools > Generate from Folder…** scans a folder on your disk (nothing is uploaded) and writes a
Mermaid diagram into a new untitled tab:

| Diagram | Built from |
|---------|-----------|
| ER Diagram | Prisma `model` blocks or SQL `CREATE TABLE` / `ALTER TABLE … FOREIGN KEY` |
| Class Diagram | C#, TypeScript / JavaScript and Python classes, interfaces, records and enums |
| Dependency Graph | `using` / `import` / `require` between the folder's own files or namespaces |
| Folder Architecture | the folder tree as nested subgraphs |

**Auto (detect)** picks one. `.gitignore` files are respected (optional) and `node_modules`, `bin`,
`obj`, `.git`, `dist` and similar folders are always skipped. **Max depth** and **Max nodes** keep big
repositories readable; the dialog tells you when the diagram was trimmed. Click **Scan** to preview
the counts, then **Open in New Tab**. Save the tab to keep the result.

### External Changes and Watch & Auto-Export

When an open file changes on disk and you have no unsaved edits, it reloads silently. With unsaved
edits, the bar above the editor now says **"… changed on disk"** and offers **Reload**, **Keep
Mine** and **Compare**. Compare shows the disk version against your edits; for diagrams, **Visual
diff** opens Diagram History with the saved file as Before. Your own saves never trigger the bar.

**Tools > Watch & Auto-Export…** re-exports documents automatically:

* **Watch** the active tab or all open tabs (saved files only).
* **Format**: PNG (2x), SVG, HTML, Slide Deck (HTML), PowerPoint (.pptx) or Portable Markdown Pack.
* **Output** folder (default: an `exports` folder next to the document) and diagram **Theme**.
* **When**: after you save, and/or when the file changes on disk (a file with a pending conflict is
  not exported until you choose Reload or Keep Mine).
* **Export Now** runs one export immediately.

While it is on, a status bar badge shows **Auto-export: PNG** (red with **Auto-export failed** after a
failure); click it to open the dialog. Your choices are remembered, but auto-export is **off at every
launch**.

### High-DPI Copy, PowerPoint and Markdown Packs

* **Edit > Copy Diagram Image (High-DPI)** (`Ctrl+Shift+C`) copies the diagram most in view. Choose
  the scale (**2x**, **3x**, **4x**), **Transparent Background** and **Copy as PNG / SVG** under
  **Edit > High-DPI Copy Options**. Very large diagrams are scaled down to fit 16384 px per side and the
  status bar says so. A Markdown document without diagrams is still captured as an image of the
  preview.
* **File > Export PowerPoint Deck (.pptx)…** writes a 16:9 deck: a title slide, then one slide per
  diagram with its heading as the title, the image fitted to the slide and the surrounding text as
  speaker notes.
* **File > Export Portable Markdown Pack…** writes the document with every Mermaid block replaced by
  an image (`assets/diagram-01.png` or `.svg`), as a single `.zip` or as a folder. Local images
  referenced by the document are copied into `assets` too. A diagram that fails to render stays as
  Mermaid source.

Both exports are also in the toolbar **Export** menu and in **Batch Export Workspace…**
(**PowerPoint (.pptx)** and **Portable Markdown Pack**).

### Command-Line Export: PowerPoint, Packs and `--watch`

```powershell
MermaidDiagramApp.exe --export <file|folder> --format <html|svg|png|pdf|deck|pptx|pack> [--output <path>] [--diagrams-only] [--theme <preset>] [--watch] [--pack-folder]

# Examples
MermaidDiagramApp.exe --export docs --format pptx --output out
MermaidDiagramApp.exe -e .\design.md -f pack --pack-folder -o .\out
MermaidDiagramApp.exe -e docs -f png -o out --watch
```

* `--format pptx` writes `{stem}.pptx`; `--diagrams-only` is implied.
* `--format pack` writes `{stem}.pack.zip`, or a `{stem}.pack` folder with `--pack-folder`. It can't
  be combined with `--diagrams-only` (exit code `2`).
* `-w` / `--watch` exports once, prints `Watching … for changes. Press Ctrl+C to stop.` and then
  re-exports each changed file, printing one line per output (`✓` or `✗` with the error). The output
  folder is never watched. `Ctrl+C` (or closing the console window) stops; the exit code is `0` when
  the last export of every file succeeded, else `1`.
* Like SVG and PNG, `pptx` and `pack` need the WebView2 runtime.


## 17. New in Version 1.7.0

Version 1.7.0 adds five features. **Tools** gains **AI Diagram Copilot…** (`Ctrl+Shift+A`) and
**Modern Diagram Studio…** (`Ctrl+Shift+N`) at the top, **View** gains **AI Copilot Panel** and
**Workspace Explorer** (`Ctrl+Shift+B`), **File** gains **Export PR Diff Summary…** and the command
line gains `--diff-pr`. Earlier "New in" sections still apply.

| Shortcut | Action |
|----------|--------|
| `Ctrl+Shift+A` | Open or close the AI Copilot panel (focuses the prompt box) |
| `Ctrl+Shift+B` | Show the Workspace Explorer and focus its filter box (again, while focused: close the sidebar) |
| `Ctrl+Shift+N` | Open Modern Diagram Studio |
| `Ctrl+Enter` | Run the Copilot (in its prompt box) |
| `Escape` | Cancel a running Copilot request (focus inside the panel) |

### AI Diagram Copilot and Error Auto-Fixer (`Ctrl+Shift+A`)

**Tools > AI Diagram Copilot…**, **View > AI Copilot Panel** or the toolbar toggle opens a panel docked
to the right of the preview (drag its splitter to resize it; the width is remembered). The header
picks the **provider** and **model**; the gear button opens the settings.

**Modes:**

* **Generate** – describe a diagram ("OAuth login flow with refresh tokens"); the chips pick the
  diagram type (Flowchart, Sequence, Class, ER, State, Architecture, Timeline). The result is
  inserted at the cursor: in a Markdown file outside a fence it is wrapped in a new
  ```` ```mermaid ```` fence, inside a fence or in an `.mmd` file it is inserted as is, and a
  selection is replaced.
* **Explain** – a structured explanation (Overview, Key components, Flow & relationships, Notes) of
  the diagram under the cursor. **Copy** it, or in Markdown files **Insert below diagram**.
* **Refactor** – describe a change ("group services by layer", "left-to-right", "add labels to
  edges"). Only the target diagram is replaced.
* **Fix Error** – fixes a diagram that Mermaid can't parse, keeping ids, labels and layout.

Press **Run** (or `Ctrl+Enter`); **Cancel** (or `Escape`) stops the request. Generate, Refactor and
Fix show a line diff (`+` / `−`), a summary ("+6 −2 lines"), a badge that tells you whether the
proposal parses with Mermaid 13, and any safety warnings (for example a `click` link with a
`javascript:` URL). **Side by side** opens a two-column review. Then:

* **Apply to Editor** replaces the diagram (or inserts, for Generate) as **one undo step**
  (`Ctrl+Z` restores the original). If you edited the diagram after asking, Apply is refused
  ("The diagram changed since you asked. Run again."); if you switched tabs, switch back first.
* **Insert in New Tab**, **Copy** or **Discard**.

**Fix with AI:** when a diagram has an error, a **Fix with AI** button appears next to the error
banner in the preview and in the status bar. It opens the panel in Fix Error mode with the error,
the line and the diagram filled in, and runs right away when the provider is set up (and consent
was given). Turn the button off with **Show "Fix with AI" on diagram errors** in the settings.

**Providers and settings** (gear button, or **Help > AI Copilot Settings…**):

| Provider | Default endpoint | Key |
|----------|------------------|-----|
| OpenAI | `https://api.openai.com/v1` | your API key |
| Anthropic | `https://api.anthropic.com` | your API key |
| Google Gemini | `https://generativelanguage.googleapis.com/v1beta` | your API key (sent in the `x-goog-api-key` header, never in the URL) |
| Ollama (local) | `http://localhost:11434` | none; **Refresh models** lists your installed models |

The flyout also has the endpoint (validated as you type), **Save key** / **Remove key**, the timeout,
the temperature and **Test connection**. OpenAI-compatible servers work through a custom endpoint.

#### Security and privacy

* **Where keys are stored:** API keys are encrypted with **Windows DPAPI** (current Windows user)
  and stored in `ai-secrets.dat` in the app's data folder (`Data\ai-secrets.dat` in the portable
  build). They are **never** written to `settings.json`, the session, logs or exports. The key box
  is cleared as soon as you click **Save key**, and the settings only ever show "Key saved
  (encrypted with Windows DPAPI)" or "No key saved", never characters of the key.
* **Limits:** anyone who can run programs as your Windows user can decrypt the file (that is the
  DPAPI model), and keys briefly exist in memory while a request is sent. If you copy the data
  folder to another PC or account, the saved keys can't be read there: the file is renamed to
  `ai-secrets.dat.unreadable` and the settings ask you to enter the keys again. If Windows can't
  store keys at all, the key is kept for the current session only.
* **What is sent where:** only when you click **Run** (or Fix with AI runs after consent), the app
  sends your prompt and the **text of the target diagram** (Explain, Refactor, Fix; Fix adds the
  error message and line) or only your prompt and the picked diagram type (Generate) to the
  provider endpoint shown in the settings, over HTTPS. Nothing else from your document, no file contents and no paths are sent, and nothing is
  sent in the background. With **Ollama** on `localhost`, everything stays on your PC; an Ollama
  server on your local network over plain `http` shows the warning "Diagram text is sent
  unencrypted to …", and public `http` servers are refused.
* **Consent:** the first time you use a cloud provider, a strip says "Your diagram text and prompt
  will be sent to … Keys are stored encrypted on this PC." Choose **Continue** (this time) or
  **Don't ask again for** that provider. When a keyed provider's endpoint isn't the vendor's own
  host, the settings warn "Your API key will be sent to {host}".
* **Responses** are treated as untrusted: they are validated with Mermaid, scanned for unsafe
  content (script tags, `javascript:` links, …) and never applied without your click. Error
  messages and logs are scrubbed of anything that looks like a key.
* **Migrating from `ai-config.json`:** earlier versions kept the AI settings, including the API
  key, in plain text in `ai-config.json`. At the first start of 1.7.0 the key is moved into the
  encrypted store and blanked in `ai-config.json` (other settings are kept; the model and Ollama
  address are copied into the new settings). This happens once and only when the encrypted store
  is available.
* `.gitignore` excludes `ai-secrets.dat` and `ai-config.json`, so a portable `Data` folder inside a
  repository can't be committed by accident.

### Workspace Explorer and Cross-File Links (`Ctrl+Shift+B`)

The sidebar **Files** view is now the **Explorer** (**View > Workspace Explorer**, or **View >
Sidebar View > Explorer**). Open a folder with **File > Open Folder…**; then:

* **Filter files…** filters the tree as you type (matching folders expand). `Enter` opens the first
  match, `Down` moves into the tree and `Escape` clears the filter.
* Each file with diagrams shows a **count badge** (for example "3"); folders show the total of
  their files. A warning icon marks files with **broken links**.
* The **Broken links** strip (hidden when there are none) lists each `file:line`, the link target
  and the reason (file not found, outside the workspace, blocked link, …). Click a row to open the
  file at that line.
* The status line shows the number of files and diagrams. **Refresh** rescans the folder; saving a
  file updates its entry right away. `.gitignore` is respected and the previous tree stays visible
  while a scan runs.

**Links in the preview:** clicking a Markdown link or a Mermaid `click` node opens linked `.md` and
`.mmd` files of the workspace in a tab (or switches to the open tab) and jumps to the anchor:
`#heading`, `#diagram-2` (the second diagram) or `#L42` (line 42). A link to `#heading` alone jumps
within the current file. `http`/`https` links ask "Open this link in your browser?" first (tick
**Don't ask again this session** to skip the question until you restart). Links outside the
workspace folder, missing files and other schemes (`javascript:`, `file:`, …) are blocked with a
short message. The preview itself never navigates away from your document.

### Canvas Editing for Sequence, ER and Class Diagrams (`Ctrl+Shift+M`)

The Canvas Edit toolbar from 1.6.0 now recognizes the diagram under the pointer and swaps its
tools. Flowcharts keep the 1.6.0 tools. Other diagram types (state, gantt, …) show the toolbar
disabled with the hint "Canvas editing supports flowchart, sequence, ER and class diagrams".

| Diagram | Tools |
|---------|-------|
| Sequence | **Select** (`V`), **Participant** / Actor (`P`), **Message** (`M`) with the arrow style (`->>`, `-->>`, `->`, `-->`, `-x`, `--x`), **Edit Label** (`E`), **Delete** (`Del`) |
| ER | **Select**, **Entity** (`N`), **Attribute** (`A`; type, name, PK / FK / UK, comment), **Relate** (`R`) with the left and right cardinality (exactly one, zero or one, one or more, zero or more) and **Identifying**, **Delete** |
| Class | **Select**, **Class** (`N`; none, interface, abstract, enumeration or service stereotype), **Member** (`A`; field or method, visibility `+ - # ~`), **Relate** (`R`; inheritance, composition, aggregation, association, dependency, realization), **Delete** |

To connect, click the source and then the target (a participant's box or lifeline, an entity or a
class; a self-message is allowed). Small inline forms ask for names and labels: `Enter` submits,
`Escape` cancels, `Tab` moves between fields, and invalid input is explained in place. Deleting a
participant, entity or class also removes its messages or relationships, and the status line says
what was removed. Every action is **one undo step**; `Ctrl+Z` / `Ctrl+Y` work from the preview.

### Modern Diagram Studio (`Ctrl+Shift+N`)

**Tools > Modern Diagram Studio…** opens a gallery for Mermaid's newer diagram types:
**architecture**, **kanban**, **packet**, **block**, **sankey** and **timeline**. The category pills and
the search box filter all three tabs.

* **Templates** – pick a template to load its code; edit it and the preview re-renders.
* **Icons & Badges** – click an item to insert its snippet. Architecture diagrams use Mermaid's five
  built-in icons; icon packs (`logos:…`) aren't bundled.
* **Snippet Builder** – fill in a small form (validated as you type) and get correct lines for the
  selected diagram type.

**Insert into Editor** inserts at the cursor, and the text above the buttons always says what will
happen ("Inserts at line 42 inside a new ```` ```mermaid ```` fence", "Inserts into the kanban
diagram at line 18", or "This snippet needs a packet diagram; it will be inserted as a new
diagram"). It is one undo step. **Open in New Tab** opens the code in a new untitled tab. The last
tab and category are remembered.

### PR Diagram Diff and CI Drift Check (`--diff-pr`)

`--diff-pr` reviews Mermaid diagrams in pull requests. It has two modes:

* **PR diff** (with `--base`): every diagram in `.md`, `.markdown`, `.mmd` and `.mermaid` files that
  changed between `--base` and `--head` (default: your working tree, including untracked files),
  with added, removed and modified nodes and edges, the highlighted before and after sources and,
  with `--svg`, before/after images. Prose-only changes are counted but not listed.
* **Drift check** (without `--base`): diagrams generated from code (**Tools > Generate from
  Folder…**) are regenerated and compared with the committed version. Ids that the generator
  renumbers don't count as changes; added or removed classes, members, tables or dependencies do.

```powershell
MermaidDiagramApp.exe --diff-pr [<file|folder>] --base <ref> [--head <ref>] [--output <dir>] [--format markdown|json] [--fail-on-drift] [--svg]
MermaidDiagramApp.exe --diff-pr [<file|folder>] [--source-dir <dir> [--mode auto|er|class|dependency|folder] [--diagram <n>]] [--output <dir>] [--format markdown|json] [--svg]

# Diagrams changed since origin/main, as a PR comment on stdout
MermaidDiagramApp.exe --diff-pr docs --base origin/main > pr-diagrams.md

# Between two refs, as JSON files with SVG images in out\
MermaidDiagramApp.exe --diff-pr . --base v1.6.0 --head HEAD --format json --svg --output out

# Drift check of every marked diagram under docs\
MermaidDiagramApp.exe --diff-pr docs --output drift

# Drift check of one file's generated diagram against src\, without a marker
MermaidDiagramApp.exe --diff-pr docs\architecture.md --source-dir src --mode class
```

| Option | Meaning |
|--------|---------|
| `<file\|folder>` | Markdown/Mermaid file or folder to check (default: the current folder) |
| `--base <ref>` | PR diff: compare diagrams changed since `<ref>` (branch, tag, `HEAD~1`, hash) |
| `--head <ref>` | PR diff: compare up to `<ref>` (default: the working tree) |
| `--fail-on-drift` | PR diff: exit `2` when any diagram changed |
| `--source-dir <dir>` | Drift check: compare one file's generated diagram with fresh output for `<dir>` (without it, the path is scanned for `<!-- mermaid-drift: ... -->` markers) |
| `--mode <mode>` | With `--source-dir`: `auto`, `er`, `class`, `dependency` or `folder` (default: `auto`) |
| `--diagram <n>` | With `--source-dir`: the 1-based diagram to check (default: the generated one) |
| `--output <dir>` | Write `pr-diagram-diff.md` / `pr-diagram-diff.json` (and `diagrams/*.svg`) here; default: stdout |
| `--format <format>` | `markdown` (or `md`) or `json` (default: `markdown`) |
| `--svg` | With `--output`: also render before/after SVG images |
| `-h`, `--help` | Show the usage text |

Value options also accept the `--name=value` form; when an option is repeated, the last value wins.
`--base` can't be combined with `--source-dir`, `--mode` and `--diagram` need `--source-dir`, `--svg`
needs `--output`, and `--diff-pr` can't be combined with `--export`.

Without `--output` the report goes to **stdout** and progress, warnings and the summary go to
**stderr**, so `> report.md` captures only the report. The Markdown report stays below GitHub's
comment size limit (long reports are shortened). `--svg` needs the WebView2 runtime; without it the
report is written without images and a warning is printed (the exit code is not affected).

**Exit codes** (they differ from `--export`, where `2` means an invalid command line):

| Code | Meaning |
|------|---------|
| `0` | Clean: no diagram changes or no drift (or a PR diff found changes without `--fail-on-drift`) |
| `1` | Invalid arguments, git missing or not a repository, an unknown ref, an unreadable path, a generator failure or an output write failure (`Ctrl+C` also exits with `1`) |
| `2` | Drift: a drift check found a diagram that no longer matches the code, or a PR diff with `--fail-on-drift` found a changed diagram |

A drift marker whose source folder doesn't exist is an error (`1`), and an error outranks drift.

#### Drift markers

Put a marker on its own line directly above the ```` ```mermaid ```` fence it checks (up to three
blank lines in between are fine):

```markdown
<!-- mermaid-drift: source=../src mode=class -->
```

In an `.mmd` file, use a comment within the first five lines:

```text
%% mermaid-drift: source=../src mode=dependency depth=3
```

* `source=<relative path>` (required) – the code folder, relative to the file that contains the
  marker. It must stay inside the repository (or the scanned folder when there is no repository);
  otherwise the item fails with "Drift source is outside the repository".
* `mode=` – `auto`, `er`, `class`, `dependency` or `folder`.
* Optional: `depth=<n>`, `maxNodes=<n>`, `external=true|false` (the Generate from Folder options).
* Values may be `"quoted"` and keys are case-insensitive. Unknown keys only produce a warning.

**Tools > Generate from Folder…** has a new **Add a CI drift marker** check box (for saved Markdown
files) that writes the marker above the inserted diagram. A generated diagram without a marker only
produces a note in the report.

#### In the app

* **File > Export PR Diff Summary…** runs the same comparison: choose **Compare refs** (base and
  head, or the working tree) or **Drift check**, this file or the workspace folder, optional SVG
  images and an output folder. **Export** writes the files and keeps the dialog open with the result;
  **Copy PR Markdown to Clipboard** works without exporting.
* **PR Summary** in the Git Diagram Diff & Timeline bar copies a PR comment for the Before / After
  pair you are looking at; its menu also offers **Save Markdown + SVG…**.

Git is only read, always with an argument list and never through a shell; refs are validated and
resolved to commit hashes first.

#### GitHub Actions example

The app is a Windows GUI program, so PowerShell's `&` doesn't wait for it: use
`Start-Process … -Wait -PassThru` and `--output` (rather than stdout) in CI. `MDD_EXE` points to the
portable build's `MermaidDiagramApp.exe`. The runner needs the Windows App SDK runtime, and WebView2
only when you use `--svg`.

```yaml
- name: Mermaid diagram PR diff
  shell: pwsh
  run: |
    $p = Start-Process $env:MDD_EXE -NoNewWindow -Wait -PassThru -ArgumentList `
         '--diff-pr','docs','--base',"origin/${{ github.base_ref }}",'--output','out'
    if ($p.ExitCode -ne 0) { exit $p.ExitCode }
- name: Diagram drift check            # exit 2 fails the job on drift
  shell: pwsh
  run: |
    $p = Start-Process $env:MDD_EXE -NoNewWindow -Wait -PassThru -ArgumentList '--diff-pr','docs','--output','drift'
    exit $p.ExitCode
```

Post `out\pr-diagram-diff.md` as a PR comment with your favourite action (for example
`gh pr comment --body-file out/pr-diagram-diff.md`). Fetch enough history (`actions/checkout` with
`fetch-depth: 0`) so the base branch is available.

## 18. New in Version 1.8.0

Version 1.8.0 adds five features. **View** gains **Visual Style Inspector** (`Ctrl+Shift+L`), **Icon &
Shape Packs** (`Ctrl+Shift+K`) and a **Sub-Diagrams** submenu. **Tools** gains **Create & Link
Sub-Diagram…**, **Smart Layout** and **LAN Co-Edit…** (`Ctrl+Shift+H`) after Modern Diagram Studio.
**File** gains **Export Commentable HTML Snapshot…** and **Publish & Sync…** (`Ctrl+Shift+U`). Earlier
"New in" sections still apply.

| Shortcut | Action |
|----------|--------|
| `Ctrl+Shift+L` | Open the Tool Drawer on **Style** (again, while the Style tab is shown: close the drawer) |
| `Ctrl+Shift+K` | Open the Tool Drawer on **Icons** and focus its search box (again: close the drawer) |
| `Ctrl+Shift+U` | Open the Tool Drawer on **Publish** for the active file |
| `Ctrl+Shift+H` | Open the LAN Co-Edit popover (Host / Join, or the live session) |
| `Alt+Left` | Drill back in the sub-diagram trail |
| `Alt+Right` | Drill forward in the sub-diagram trail |
| `Alt+Up` | Go up to the parent diagram |
| `Escape` | Close the Tool Drawer (focus inside the drawer) |

The `Alt` arrow keys work while the active tab has a trail (the breadcrumb bar shows two or more
diagrams) and focus isn't in a text box of the drawer or popover. They do nothing in Presentation
Mode or while a dialog is open.

**The Tool Drawer** is a panel on the right of the preview with three tabs: **Style**, **Icons**
and **Publish**. You can also open it with the toolbar button. Drag its left edge to resize it
(280–520 px). The width, the last tab and whether it was open are remembered. Focus Mode and
Presentation Mode hide it and restore it afterwards.

### Sub-Diagram Drill-Down and Architecture Zoom

Split a large architecture diagram into a parent and child diagrams in separate files, then zoom
from a node into its child. A node links to a child diagram in three ways. All three keep working
on GitHub and mermaid.live, but only the `click` line is clickable there:

````markdown
```mermaid
---
title: System Overview
subdiagrams:
  Pay: services/payments.mmd
  Ledger: { path: docs/ledger.md#diagram-2, title: Ledger Flow }
---
flowchart LR
  Web[Web App] --> Pay[Payments Service] --> Ledger[(Ledger)]
  click Pay "services/payments.mmd" "Open Payments Service"
  %% @link Web -> apps/web.mmd "Web App"
```
````

* **`click Node "file.mmd"`**: Mermaid's own `click` line, also as `click Node href "file.mmd"
  "Tooltip"`. The tooltip, without a leading "Open ", becomes the title.
* **`%% @link Node -> target "Title"`**: a comment that Mermaid ignores. Quote the target if it
  contains spaces.
* **Front matter `subdiagrams:`**: either `Id: path` or `Id: { path: …, title: … }`. You can also
  nest `path:` and `title:` on indented lines under the id.

When a node has more than one link, the `click` line wins over `%% @link`, and `%% @link` wins over
the front matter. Only targets ending in `.mmd`, `.mermaid`, `.md` or `.markdown` count as
sub-diagrams. You can add `#diagram-2` for the second diagram of a file. Web links stay normal
links. Paths are relative to the current file and must stay inside the workspace folder. The node
id must exist in the diagram. Drill links work on nodes of flowcharts and other diagram types
whose elements the Diagram Inspector recognizes. Save a new file first, so relative links have a
folder to resolve against.

**In the preview:**

* A linked node shows a small round **drill badge** at its top-right corner, with the tooltip "Open
  sub-diagram: Payments Service". A hollow badge with `!` marks a broken or blocked link. Clicking
  it shows the reason instead of opening anything.
* **To drill in:** click the badge (or focus it and press `Enter`), double-click the node, click a
  node that has a `click` line, or use **Drill In** in the Diagram Inspector popover. The diagram
  zooms toward the node and the child file opens in a tab. If that file is already open, its tab
  is activated. A `#diagram-N` anchor scrolls to that diagram. The animation is skipped when
  Windows asks for reduced motion, or when `Drill.Animate` is off.
* A **breadcrumb bar** at the top of the preview shows the trail, for example `System Overview ›
  Payments Service › Ledger Flow`, with **←** / **→** buttons, the depth and a **⋯** menu. The menu
  has **Copy trail as Markdown** and **Hide badges** / **Show badges**, which is the same setting as
  **View > Sub-Diagrams > Show Sub-Diagram Badges**. Hiding badges keeps the breadcrumb bar. Click a
  crumb to jump back to it. On a diagram with links and no trail yet, the bar shows a single "Root: System Overview ·
  3 linked nodes" chip. The bar and badges are hidden in Presentation Mode. They never appear in
  exports.

**View > Sub-Diagrams** has **Back** (`Alt+Left`), **Forward** (`Alt+Right`), **Up to Parent**
(`Alt+Up`), **Show Sub-Diagram Badges** and **Close Sub-Diagram Tabs Opened by Drill-Down**. That
last item closes the tabs that drill-down opened and that have no unsaved changes. A toast lists
any tabs that were kept because they have unsaved changes. **Up to Parent** also works in a child
opened directly, without a trail: it follows the `%% @parent` line that new children get. Each
tab keeps its own trail, and trails aren't saved in the session.

Trails are safe from loops. Drilling into a diagram that is already in the trail jumps back to it
("Already in the trail: jumped back to …"). Trails nest up to **12** levels.

**Create & Link Sub-Diagram…** (**Tools** menu, the Inspector's button, or the canvas toolbar when
one flowchart node is selected) works on flowchart and class diagram nodes of a saved file:

| Field | Default |
|-------|---------|
| Title | the node's label |
| File name | a slug of the title + `.mmd` (`.mmd` or `.mermaid`; Windows-reserved and invalid names are refused) |
| Folder | **In a subfolder named after this file** (also **Next to this file**, or **Custom…**: a folder relative to this file, or starting with `/` for the workspace root) |
| Starter | **Flowchart**, **Sequence**, **Architecture** or **Blank** |
| Open the new sub-diagram after creating it | on |

The dialog shows the exact path and `click` line before you confirm. An InfoBar warns when the
node already has a `click` line, which gets replaced. **Create & Link** creates the new file and
never overwrites one: an existing name gets `-2`, `-3`, … added. The `click` line is added to the
parent as **one undo step**. `Ctrl+Z` removes the link, and the new file stays. The new file starts
with a `title:` front matter and a `%% @parent ../system.mmd "System Overview"` line.

### Visual Style Inspector and Smart Layout Presets (`Ctrl+Shift+L`)

The **Style** tab edits the look of one element of a flowchart. To choose the element, click it in
the Diagram Inspector (**Style…** button), select it with the Canvas Edit toolbar (a node or an
edge), or pick it in the **Target** list, which lists nodes, classes, edges (`#3 A → B`) and
subgraphs.

* **Applies as:** **This element only** writes a `style Id …` line (`linkStyle N …` for an edge).
  **Class** writes a `classDef` and assigns it with `class`; **+** creates a new class.
* **Fields:** **Fill**, **Stroke**, **Width (px)**, **Dash** (Solid, Dashed, Dotted, Long dash or a
  custom pattern), **Text** colour, **Weight**, **Corners (px)** (`rx`/`ry` of rectangles) and
  **Icon** (**Choose…** switches to the Icons tab). Each colour takes a hex value or a CSS colour
  name. It also has a colour picker, 12 curated swatches and **none** (writes `transparent`).
  Invalid values are explained below the fields.
* Fields show the **effective** style and where it comes from ("from class critical", "from style
  line 14"). A **Preview** chip shows the result. The exact directive is shown in monospace.
* **Apply** writes only the fields you changed, as **one undo step**. The preview re-renders. To
  remove a value, use **Reset Style**. It removes the element's `style` line, and asks whether to
  also remove the node from its `class` assignments.

**Smart Layout** (**Tools > Smart Layout**, or the **Layout** pill over the preview) applies a
spacing preset to the flowchart at the caret. The preset that matches the diagram is ticked:

| Preset | Direction | Node / rank spacing | Padding | Curve |
|--------|-----------|---------------------|---------|-------|
| Compact | kept | 24 / 32 | 8 | `basis` |
| Balanced | kept | 50 / 50 | 16 | `basis` |
| Spacious | kept | 90 / 110 | 24 | `basis` |
| Swimlane | `LR` | 30 / 80 | 16 | `step` |
| ELK Hierarchical | `TB` | 50 / 60 | 16 | engine default (`layout: elk`) |
| Dagre TB | `TB` | 50 / 50 | – | – |
| Dagre LR | `LR` | 50 / 50 | – | – |

A preset edits only `layout` and `flowchart.nodeSpacing`, `rankSpacing`, `diagramPadding` and
`curve`, plus the direction on the `flowchart` / `graph` header line. It edits them in the
diagram's front matter `config:` or in its `%%{init: …}%%` directive. Other lines stay
byte-identical. Without either, a small front matter is added. **Remove Layout Settings** removes
only those keys. Each change is one undo step. If the front matter uses YAML the editor can't
change safely (flow style, anchors, tabs), or the `%%{init}%%` can't be read, nothing changes and
the reason is shown. ELK isn't bundled with the app, so **ELK Hierarchical** writes `layout: elk`
but is "Previewed with the built-in layout".

### Custom Icon and Shape Packs (`Ctrl+Shift+K`)

The **Icons** tab shows original single-colour icons in five built-in packs: **AWS** (14), **GCP**
(9), **Azure** (7), **Kubernetes** (9) and **System** (12). Type in the search box to search names,
titles, keywords and packs. Filter with **All · AWS · GCP · Azure · K8s · System · Custom**. Switch
between **Icons** and **Macros**. The six built-in macros are ready-made snippets, for example a
three-tier web app, a serverless API, or a Kubernetes Deployment, Service and Ingress. You fill in
their `${label}` placeholders in a small form.

**Insert as** (only the modes that fit the caret are enabled), then **Insert**, double-click or
`Enter`:

* **Node with icon** – `lambda1[Lambda]` plus `%% @icon lambda1 aws:lambda`. Outside a diagram in
  Markdown, it goes into a new flowchart fence.
* **Architecture service** – inside `architecture-beta`: `service lambda1(server)[Lambda]`. It uses
  the closest of Mermaid's built-in icons, plus the `%% @icon` line.
* **Icon on selected node** – adds or replaces `%% @icon <node> <pack:name>` for the node selected
  in the Style tab.

The **`%% @icon`** line is a Mermaid comment: `%% @icon NodeId pack:name`. It is portable, because
other renderers ignore it. In this app the preview draws the icon as a small tile on the node's
left border (top-to-bottom diagrams) or top border (left-to-right). The icon takes the node's text
colour, and it is included in copies and exports. Unknown icon ids are skipped. Remove an icon in
the Style tab.

**Local folder packs:** **Add Local Folder Pack…** picks a folder, which appears under **Custom
packs** with its icon and macro counts. Select a pack in the list, then use the buttons below the
list to **rescan** or **remove** it. Removing a pack doesn't delete the folder. Saved folders load
when they are first needed: when the Icons tab first opens, or when a document uses a
`local-…` icon (the preview then re-renders). **Files skipped or cleaned** lists files that were
skipped or cleaned, with the reason.

* Without a manifest, every `*.svg` becomes an icon (named from the file name, lower case, `a-z`,
  `0-9` and `-`) and every `*.mmd` becomes a macro.
* The pack id is `local-` + the manifest `id` (or the folder name). Use it as
  `%% @icon api1 local-acme:api`.
* Up to 3 sub-folder levels are read. `.git`, `node_modules`, `bin`, `obj` and hidden folders are
  skipped. Limits: 500 SVGs, 100 macros, 256 KB per SVG, 64 KB per macro, 256 KB for `pack.json`
  and 16 MB in total. Drive roots and your user profile folder are refused as too broad. Files or
  links that point outside the folder are skipped.
* Every SVG is **sanitized** with an allowlist. Scripts, event handlers, external links,
  `foreignObject` and animations are removed. The file is still used, with a "cleaned" note, or
  skipped if it can't be read safely.

An optional **`pack.json`** in the pack folder's root describes the pack:

```json
{
  "schema": 1,
  "id": "acme",
  "name": "Acme Platform",
  "icons": [
    { "file": "icons/api.svg", "name": "api", "title": "API Gateway",
      "keywords": ["gateway"], "category": "Networking", "architecture": "server" }
  ],
  "macros": [
    { "file": "macros/edge.mmd", "name": "edge", "title": "Edge stack",
      "description": "CDN and gateway", "kind": "flowchart", "placeholders": ["label"] }
  ]
}
```

| Field | Meaning |
|-------|---------|
| `schema` | `1` (a newer number gives a warning; known fields are still read) |
| `id`, `name` | pack id (slugified, prefixed with `local-`) and display name; default: the folder name |
| `icons[].file` | relative path of the SVG (`/` or `\`), required; must be inside the folder |
| `icons[].name`, `title`, `keywords` | icon name (default: file name), title and search keywords |
| `icons[].category` | `Compute`, `Storage`, `Database`, `Networking`, `Messaging`, `Security`, `Observability`, `Client`, `Container`, `Orchestration`, `Serverless`, `Analytics` or `Generic` (default) |
| `icons[].architecture` | built-in icon for architecture services: `server` (default), `database`, `disk`, `cloud` or `internet` |
| `macros[].file` | relative path of the `.mmd` snippet, required |
| `macros[].name`, `title`, `description` | macro name, title and description |
| `macros[].kind` | diagram type, for example `flowchart` (default: detected from the snippet) |
| `macros[].placeholders` | names of `${name}` placeholders; placeholders found in the snippet are added |

When `pack.json` has an `icons` (or `macros`) list, only the listed files are used. Comments and
trailing commas are allowed. Unknown properties are ignored. Invalid JSON falls back to
discovering the files.

### Direct Publish Sync to Confluence, GitHub PRs and Notion (`Ctrl+Shift+U`)

The **Publish** tab publishes the diagram chosen in **Diagram** (the one at the caret by default)
of the saved active file to a **Target**. **Manage…** opens **Publish Targets**. There you add,
edit, test and delete targets, and save each target's token.

| Provider | Fields | Token | What is published |
|----------|--------|-------|-------------------|
| **Confluence Cloud** | Base URL (`https://acme.atlassian.net/wiki`), page ID or page URL, Atlassian account e-mail, attachment format (SVG or PNG), include source | an **Atlassian API token** (sent as Basic auth with the e-mail) | the image as an attachment `mdd-<id>.svg` / `.png`, in a section marked by two anchor macros, with the source in an expand macro and a "Synced from MermaidDiagram" line |
| **Confluence Server/DC** | Base URL (`https://confluence.acme.local`), page ID or page URL, attachment format, include source | a **Personal Access Token** (Bearer) | the same section |
| **GitHub PR** | API base URL (default `https://api.github.com`; GitHub Enterprise: your `/api/v3` URL), repository `owner/repo`, PR number, optional public image URL template with `{file}` | a **fine-grained PAT** with repository permission *Pull requests: Read and write* on that repository (or a classic PAT with the `repo` scope) | one PR comment with a ```` ```mermaid ```` block, updated in place, plus an image link when a template is set |
| **Notion** | page ID or page URL | the secret of an **internal integration**; share the page with it in Notion (**⋯ > Connections**) | a callout (or only a marker paragraph when metadata is off) followed by a `mermaid` code block |

**Test Connection** reads the page or PR and reports its title. **Dry Run** lists the exact
requests the publish would make, in order. It shows the method, the URL, the headers with
`Authorization: [REDACTED]`, the body preview and a summary. It needs no token and never touches
the network. **Publish Now** (it becomes **Re-Sync** after the first publish) shows a progress ring
and **Cancel**. Each diagram and target gets a marker id (an anchor in Confluence, an HTML comment on GitHub,
marker text in Notion), so a re-sync replaces the same section, comment or blocks instead of
adding new ones. A Confluence conflict (409) is retried once.
Errors name the cause, for example "Confluence rejected the token (401)" or "the integration isn't
shared with this page".

**Status:** the panel badge shows **Never published**, **Up to date**, **Out of sync (edited)** or
**Publish failed** (the tooltip has the redacted error). The badge compares a hash of the diagram
source, so whitespace-only changes don't count, and it updates 500 ms after you stop typing. The
status bar shows **Synced**, **Out of sync** or **Publish failed** only when the active file has a
publish state. Click it to open the Publish tab. Set `Publish.ConfirmBeforePublish` to `true` in
`settings.json` to confirm the dry-run summary before each publish.

**Security:**

* Tokens are encrypted with **Windows DPAPI** (current Windows user) in `publish-secrets.dat` in the
  app's data folder (`Data\publish-secrets.dat` in the portable build). The token box is cleared
  as soon as you click **Save Token**, and a saved token is never shown again. If Windows can't
  store tokens, a token is kept for the current session only.
* `publish-targets.json` holds the target metadata (name, URLs, page / repository / PR ids, the
  Confluence e-mail, options) and the per-file sync state (marker, remote link, version, hash,
  last error). It contains **no** tokens. Deleting a target also removes its sync state and its
  saved token.
* Target URLs must be `https`. Local, link-local and metadata addresses are refused. Private LAN
  hosts are allowed with a warning for Confluence Server/DC and GitHub Enterprise. The settings
  warn when a token would go to a host that isn't the vendor's own. Redirects aren't followed, and
  error messages and logs are scrubbed of tokens.
* `.gitignore` excludes `publish-secrets.dat` and `publish-targets.json`.

### LAN Co-Editing and Commentable HTML Snapshots (`Ctrl+Shift+H`)

**Tools > LAN Co-Edit…**, `Ctrl+Shift+H` or the toolbar button opens the **LAN Co-Edit** popover.

* **Host** shares the active document. Set your **Display name**, the **Network** (**This computer
  only (localhost)** by default, one of your private LAN addresses, or **All network adapters**),
  the **Port** (47810 by default; 0 = any free port), an optional **PIN** (4–8 digits) and **Guests
  join as** (Editor or Read-only viewer). Then click **Start hosting**. The popover shows the room
  code (for example `K7M-Q2P`; type it with or without the dash), the address, **Copy invite**
  (address and code, never the PIN), the people with their cursor positions, **Everyone else is
  read-only**, per-person role and remove actions, and **Stop session**.
* **Join** takes an **Address** such as `192.168.1.20:47810/K7MQ2P` or `ws://…/coedit/K7MQ2P`, a
  **Room code** (not needed when the address ends with it), the PIN, your name and **Join as viewer
  (read-only)**. The shared document opens in a temporary tab titled `K7M-Q2P · architecture.md`.
  It isn't saved in the session. Use **Save As** to keep a copy.
* Edits are sent as you type and merged line by line. When two people change the same lines at the
  same time, the most recent change wins for those lines. The host edits the real file. Remote
  edits arrive as undoable changes and mark the tab unsaved, and nothing is written to disk until
  the host saves. Read-only viewers see "Read-only: the host controls editing". Peer cursors show
  as coloured marks in a strip beside the editor and as outlines in the preview.
* Closing the shared tab asks "Stop the session?" (host) or "Leave the session?" (guest). When the
  host ends the session, a guest keeps the last text: the tab becomes an ordinary untitled tab
  marked unsaved, and a **Rejoin** button appears. You have to type the PIN again. There is no
  automatic reconnect.

**Co-edit security notes:**

* **Loopback by default:** a new session listens only on `127.0.0.1`, so only this PC can join.
  Choosing a LAN address or all adapters shows the warning "Anyone on your network who knows the
  room code can join. Add a PIN."
* **PIN:** the host keeps only a salted PBKDF2 hash of the PIN. After 5 failed joins in 60 seconds,
  that address is locked out for 60 seconds. PINs and passphrases are never saved in the settings
  or written to logs.
* **No TLS on the LAN:** co-edit traffic is plain WebSocket (`ws://`), not encrypted. Use it only on
  networks you trust.
* **Windows Firewall:** the first time you host on a LAN address, Windows may ask whether to allow
  the app on private networks. Allow it for guests on other PCs to connect. Localhost sessions
  don't need it.
* Limits: 8 guests, 900 KB documents, 1 MB messages, rate limiting per connection. Browsers can't
  connect, because requests with an `Origin` header are refused.

**Commentable HTML snapshots:** **File > Export Commentable HTML Snapshot…** saves one diagram as
a single `.html` file that works offline in current Chrome, Edge and Firefox. It makes no network
requests. The dialog sets the **Diagram**, the **Title**, the **Theme** (Follow viewer's system,
Light or Dark), **Include the diagram source**, a **Reviewer note**, **Seed comments…** (import a
comments JSON exported earlier) and **Protect with a passphrase**. The file name defaults to
`<file>-review.html`.

In the snapshot, reviewers can:

* Pan and zoom. Turn on **Add comment** (or press `C`) and click the diagram to drop a numbered
  pin with an author and text. Pins stay in place while zooming.
* **Resolve**, **Reopen** or **Delete** comments in the side panel. Filter it by open, resolved or
  all.
* Use **Export comments JSON** / **Import comments JSON**, or **Save copy with comments** to get a
  new `.html` file that contains the comments.

The viewer is protected by a strict Content Security Policy. The diagram SVG is sanitized, and
comments are shown as plain text.

**Snapshot encryption notes:**

* With a passphrase (at least 8 characters, typed twice), the content is encrypted with
  **AES-GCM** (256-bit key). The key is derived from the passphrase with **PBKDF2-SHA256 with
  600,000 iterations** and a random salt. The file shows only an unlock screen until the right
  passphrase is entered. **Save copy with comments** encrypts the copy again with the same
  passphrase.
* **There is no recovery:** if the passphrase is lost, nobody (including the app) can open the
  snapshot. The passphrase is never stored, and both boxes are cleared after the export. Send the
  passphrase through a different channel than the file.

## 19. New in Version 1.9.0

Version 1.9.0 adds plugins, a Command Palette, two-way draw.io conversion and a Microsoft Store edition.
**Tools** gains **Plugins…** (`Ctrl+Shift+X`), **Plugin Commands** and **draw.io** at the end. **View**
gains **Command Palette…** (`Ctrl+Shift+P`). **File** gains **Import** and, under **Export**, **draw.io
Diagram (.drawio)…** and **Editable SVG for draw.io (.drawio.svg)…**. **Help** gains **Plugin SDK
Documentation**. Earlier "New in" sections still apply.

| Shortcut | Action |
|----------|--------|
| `Ctrl+Shift+P` | Open the Command Palette (again, while it is open: close it) |
| `Ctrl+Shift+X` | Open the Plugin Manager |
| `>` typed first in Quick Open | Switch to the Command Palette with the rest of the text |
| `Space` on a plugin in the list | Enable or disable it |
| `Delete` on an installed plugin | Ask to uninstall it |
| `Ctrl+R` in the Plugin Manager | Reload the selected plugin |

### Plugins & Plugin Manager

Plugins add **importers**, **exporters**, **linters**, **diagram themes**, **icon packs** and
**commands**. There are two kinds:

* **Web plugins** are JavaScript that runs in a sandboxed frame inside the preview. They have no
  network access and can only do what their permissions allow. They work in both editions.
* **Native plugins** are separate programs that talk to the app over JSON-RPC. They run with your
  Windows account's rights, so install only native plugins you trust. They're available in the
  standalone edition only.

Open the Plugin Manager with **Tools > Plugins…**, `Ctrl+Shift+X`, the toolbar button or the Command
Palette ("Plugins: Manage Plugins"). The list on the left shows every plugin with its version,
publisher, **Built-in** / **Web** / **Native** badges, a state chip (for example **Needs review**,
**Invalid**, **Blocked (Store edition)**) and an on/off switch. Search by name and filter by **All**,
**Enabled**, **Built-in**, **Installed** or **Problems**. The details pane on the right shows:

* **Permissions**: what the plugin may do, such as "Read the active document and its diagrams" or
  "Copy text to the clipboard when you run its commands". High-risk permissions are marked.
* **Adds**: its importers, exporters, linters, themes, icon packs and commands.
* **Secrets** (native plugins that declare them): **Set…** / **Clear**. A secret is typed into a
  password box, saved encrypted and the box is cleared.
* **Problems**: manifest errors and warnings, with the JSON path of each.
* **Location**, with **Open folder**, and **Reload**, **Reset data…** and **Uninstall…**.

**Installing:** **Install > From folder…** or **From .zip file…**. The app checks the plugin first
and shows a review: name, version, publisher, every permission (high-risk first) and, for an update,
which permissions are new. Choose **Install and enable**, **Install disabled** or **Cancel**. A
plugin can never register anything its manifest doesn't declare, so the review shows everything
before any plugin code runs.

**Updates and consent:** your permission grant is tied to the plugin's files. If an update or an
edit adds a permission, the plugin is disabled with **Needs review** until you look at it again.

**Built-in plugins** (the draw.io plugin) are read-only: you can disable them but not uninstall
them. **Developer Mode** (at the bottom of the list) reloads installed plugins automatically when
their files change. A plugin that keeps failing is stopped ("Stopped after 3 errors in 10 minutes.
Reload to try again."). Writing your own plugin is described in `docs/PLUGIN_SDK.md`.

### Command Palette

**View > Command Palette…** (`Ctrl+Shift+P`) lists the app's commands ("File: Export SVG", "Tools:
Smart Layout: Compact", "Plugins: Install from Folder", …) and every enabled plugin command ("draw.io
Interop: Open in draw.io"). Type to filter, use `Up` / `Down` and `Enter` to run, `Esc` to close.
Recently used commands come first. In Quick Open (`Ctrl+P`), typing `>` as the first character
switches to the palette.

### draw.io import, export and round trip

The bundled **draw.io Interop** plugin converts in both directions, entirely on your computer.

**Export:** **File > Export > draw.io Diagram (.drawio)…** or **Editable SVG for draw.io
(.drawio.svg)…** exports the diagram at the caret (in Markdown, the fenced block at or above the
caret). Flowchart, sequence, ER, class and state diagrams are supported. A `.drawio.svg` file is a
normal SVG image that draw.io opens as an editable diagram. Features without a draw.io equivalent are
listed in an InfoBar.

**Import:** **File > Import > draw.io Diagram (.drawio, .drawio.svg)…**, drag a `.drawio` /
`.drawio.svg` file onto the editor, or open one from Explorer. The result opens in a **new untitled
tab**; the draw.io file is never changed. For a file with several pages, pick one page or **Import
all** (one diagram per page in a Markdown document). Shapes that have no Mermaid equivalent are
listed in an InfoBar. `.drawio.png` files aren't supported: save as `.drawio` or `.drawio.svg` in
draw.io.

**Round trip:** **Tools > draw.io > Open in draw.io** opens the current diagram in draw.io Desktop and
shows a bar: "Editing '<name>' in draw.io. Save in draw.io, then Re-import." When draw.io saves, the
bar asks whether to re-import; nothing is applied automatically. **Re-import** replaces that diagram
as one undoable edit. If you changed the diagram in the editor meanwhile, you're offered to import it
as a new tab instead. **Stop** (or closing the tab) ends the round trip. If draw.io Desktop isn't
installed, Windows lets you pick an app, or use **Open in draw.io (web)** (opens app.diagrams.net
with the diagram in the link) or **Copy as draw.io XML** and paste it into draw.io.

### Microsoft Store edition

The app is also available from the Microsoft Store. The **Microsoft Store edition** differs from the
standalone (installer / portable) edition in a few ways:

* **Updates** come from the Store. **Help > Updates from the Microsoft Store…** opens the Store's
  Downloads and updates page; **Check for App Updates…** and the update InfoBars don't appear.
* **Mermaid.js** isn't downloaded separately; new versions arrive with app updates.
* **Native plugins** are turned off (they're listed as **Blocked (Store edition)** and can't be
  installed). Web plugins, including the draw.io plugin, work normally.
* **Data** lives in the app's private folder, `%LocalAppData%\Packages\<package>\LocalState`, and is
  removed when you uninstall the app. The standalone edition keeps using the `Data` folder next to the
  app.
* The **About** dialog shows "Microsoft Store edition" or "Standalone edition".

### Plugin files: `plugins-state.json` and `plugin-secrets.dat`

New files in the data folder (`Data\` in the standalone edition, `LocalState\` in the Store edition):

| File / folder | Contents |
|---------------|----------|
| `plugins-state.json` | Which plugins are enabled, the permissions you granted and the fingerprint of the files you granted them for, install dates and recent faults. No secrets. |
| `plugin-secrets.dat` | Secrets you entered for native plugins, encrypted with Windows DPAPI for your account. |
| `plugins\` | Installed plugins (one folder per plugin id). |
| `plugin-data\` | Each plugin's own stored settings. **Reset data…** clears it. |

`settings.json` gains `Plugins.*`, `CommandPalette.Recent` and `Drawio.*` keys; `session.json` is
unchanged. Deleting `plugins-state.json` re-enables the built-in plugins and marks installed plugins
**Needs review**.

## 20. New in Version 2.0.0

Version 2.0.0 adds a streaming AI Copilot with local and offline providers, a codebase and OpenAPI importer with
one-click refresh, animated walkthroughs, a plugin marketplace with two new bundled plugins, and in-place canvas
editing. **View** gains **Start Walkthrough** (`Alt+F5`). **Tools** gains **Refresh Imported Diagram**, **Generate
Walkthrough Steps** and **AI Actions** (before the plugin items). **File > Export** gains **Export Interactive
Walkthrough (HTML)…** and **Export Walkthrough as PNG Sequence…**. Earlier "New in" sections still apply.

| Shortcut | Action |
|----------|--------|
| `Alt+F5` | Start a walkthrough of the diagram at the caret |
| `→` `↓` `Space` `Enter` `PageDown` (walkthrough) | Next step |
| `←` `↑` `Shift+Space` `Backspace` `PageUp` (walkthrough) | Previous step |
| `Home` / `End` (walkthrough) | First / last step |
| `N` (presentation or walkthrough) | Show or hide speaker notes |
| `F` (presentation or walkthrough) | Fit the whole diagram (reset the spotlight) |
| `Esc` (walkthrough) | Leave the walkthrough |
| Double-click or `F2` (Canvas Edit) | Rename the element in place; `Enter` commits, `Esc` cancels |
| `Shift+F10` / context-menu key (Canvas Edit) | Open the canvas context menu |

### AI Diagram Copilot v2

* **Live streaming:** the reply appears as it is written, with a character count and elapsed time. **Cancel** or
  `Esc` stops it; a cancelled reply is discarded and never applied. Turn streaming off with **Stream responses** in
  the Copilot settings.
* **LM Studio (local):** start the LM Studio local server (Developer tab); the default endpoint is
  `http://localhost:1234/v1` and no API key is needed or sent.
* **Offline (built-in rules):** generates, fixes, explains and refactors with deterministic rules inside the app.
  Offline mode uses built-in rules; no data leaves this PC.
* **Review:** switch between **Unified** and **Side by side**, tick the hunks you want and choose **Apply selected**.
  Applying is always one undo step.
* **Refactor presets:** **Clean up layout**, **Left to right**, **Group into subgraphs** and **Readable ids**.
* Every action is also under **Tools > AI Actions** and in the Command Palette ("AI: …").

### Codebase & Schema Importer

**Tools > Generate from Folder…** can now import a **folder** or a **single file**. New modes: **Project
Dependencies** (`.sln`, `.slnx`, `.csproj`), **API Sequence** and **API Endpoints** (OpenAPI 3.x in JSON or YAML;
Swagger 2.0 isn't supported). **Embed import metadata** (on by default) writes a `%% mermaid-import:` line under the
generated header; **Include external packages** adds NuGet packages and external dependencies.

**Tools > Refresh Imported Diagram** (or the Command Palette) regenerates the diagram at the caret from the same
source and options in one undoable step ("Refreshed · +3 −1 lines" or "Already up to date"). When the imported
files change, an info bar offers **Refresh**; nothing is ever applied automatically.

### Animated walkthroughs

Add steps inside any diagram:

```
flowchart LR
    Client --> API --> DB
    %% @step title="Request arrives" show=Client,Client>API focus=API zoom=1.6
    %% @note The client calls the public API over HTTPS.
    %% @step show=API>DB,DB focus=DB
    %% @step title="Whole picture" show=* focus=none zoom=fit
```

Targets are node ids, `s:Subgraph`, edges `A>B` (or `A>B#2` for the second duplicate), `p:Participant`, `m:3`
(third message) and `*`. **View > Start Walkthrough** (`Alt+F5`) plays the steps with a spotlight and an optional
speaker-notes drawer (`N`); without steps, an automatic walkthrough is generated. **Tools > Generate Walkthrough
Steps** writes the automatic steps into the source so you can edit them.

**File > Export > Export Interactive Walkthrough (HTML)…** saves a single offline page (`name.walkthrough.html`)
with a strict Content Security Policy and no Mermaid runtime; **Export Walkthrough as PNG Sequence…** saves
`name-step-01.png`, … and optionally `name-notes.md`.

In Presentation Mode, `<!-- notes: … -->` comments become speaker notes (`N`), and slides whose diagrams have steps
advance step by step before moving to the next slide.

### Plugin Marketplace

The Plugin Manager (`Ctrl+Shift+X`) now has **Installed** and **Marketplace** tabs. The marketplace catalog is
fetched only when you open or refresh the tab, and cached for 24 hours in `marketplace-cache.json`; without a
connection the built-in offline catalog is shown. Installing downloads the plugin, checks its SHA-256 against the
catalog and its id, version and permissions against the listing, and then shows the usual permission review. The
Microsoft Store edition shows **Get plugin…**, which opens the plugin's home page; install the downloaded `.zip`
with **Install > From ZIP**.

Two new bundled plugins:

* **PlantUML Interop** (`plantuml-interop`): **File > Open / Import** reads `.puml`, `.plantuml`, `.pu`, `.iuml`
  and `.wsd` (sequence, class, activity, use case, component, state and ER diagrams), **Export** saves `.puml`, and
  **Copy as PlantUML** is a plugin command. Preprocessor lines (`!include`, `!define`, …) and styling are skipped
  with a warning; nothing is read from disk.
* **Cloud Architecture Icons** (`cloud-icons`): original AWS, Azure and Google Cloud style icons in the packs
  `aws-arch`, `azure-arch` and `gcp-arch`, for example `%% @icon fn aws-arch:lambda`. They appear in the Icon Packs
  dialog (`Ctrl+Shift+K`).

### Hybrid visual canvas editing

With **Canvas Edit** on: double-click or `F2` renames a node, edge label, subgraph title, state, entity, class or
sequence message in place (an empty edge label removes it). Right-click opens a context menu: **Rename**, **Add
connected node**, **Change shape**, **Move to subgraph**, **Delete**, **Open sub-diagram**; on edges **Edit label**,
**Style** and **Delete**; on the background **Add node** and **Add subgraph**. Drag a node onto a subgraph to move it
there (or onto the background for the top level). Every change is one undo step, and canvas `Ctrl+Z` / `Ctrl+Y` only
ever affect the current tab. Canvas edits are refused while a co-editing session makes the document read-only.

`settings.json` gains `AiCopilot.StreamResponses`, `AiCopilot.DiffView`, `AiCopilot.RefactorPreset`,
`Generator.EmbedMetadata`, `Generator.IncludeExternal`, `Walkthrough.*` and `Marketplace.LastTab` keys;
`session.json`, `plugins-state.json` and `ai-secrets.dat` are unchanged.


## 21. New in Version 2.1.0

Version 2.1.0 adds a visual git diff with diagram history and local versions, an **Insights Dock** with Problems,
Links and Changes tabs, an architecture linter with a layout health score, multi-file workspace links, native
PowerPoint walkthrough export, lossless wiki round-trip (Confluence, Notion, Jira Cloud) and the headless
`mermaid-diagram-cli` for CI. **View** gains **Insights Dock** (`Ctrl+Shift+Q`) and **Show Lint Hotspots**.
**Tools** gains a **Linter** submenu, **Check Workspace Links** (`Alt+F7`) and **Save Local Version** (after
**Git Diagram History**). **File** gains **Export Workspace…**, **Export PR Review…**, **Wiki Round-Trip** and
**File > Export > Walkthrough as PowerPoint…**. Earlier "New in" sections still apply.

| Shortcut | Action |
|----------|--------|
| `Ctrl+Shift+G` | Open the Diagram History bar (unchanged) |
| `Shift+F7` | Lint & Health for the current document (opens the Problems tab) |
| `Alt+F7` | Check Workspace Links (rebuilds the link graph and opens the Links tab) |
| `Ctrl+Shift+Q` | Show or hide the Insights Dock |
| `S` / `O` (visual diff) | Side-by-side / overlay |
| `F` / `0` (visual diff) | Fit / reset zoom |
| `1`–`4` (visual diff) | Toggle the Added / Removed / Modified / Unchanged filters |
| `Esc` | Leave the visual diff; then close the Insights Dock |

`F7` is still **Check & Fix Mermaid Syntax**; `Shift+F7` is the architecture and health linter.

### Visual Git Diff & Diagram History

The History bar compares any two versions of the current file: the working copy, the saved file, git commits,
branches and tags (**All history** / ref picker) and **Local Versions**. Switch between **Side-by-Side** (both panes
pan and zoom together) and **Overlay** (one union diagram; removed elements are dashed). Filter chips show or hide
**+ Added**, **− Removed**, **~ Modified** and **Unchanged** elements. Structural diff supports flowchart, sequence,
class, state and ER diagrams (subgraph membership, class members, ER attributes, participant order and renames);
other types get a text diff and an onion-skin overlay.

**Local Versions** are saved automatically on every save and before automatic fixes, restores and wiki pulls, so
History works in folders that aren't git repositories. **Save version** saves one on demand; **Clear local
versions…** (Restore menu) deletes them. They live in the `diagram-versions` folder of the app data folder
(Microsoft Store edition: `LocalState\diagram-versions`, removed on uninstall).

**Export PR Review…** (History bar, Changes tab or **File**) writes `<name>.review/review.md` (metrics table, change
tables, collapsible before/after Mermaid source and a PNG visual diff per changed diagram) plus `review.json`.

### Insights Dock

A resizable panel under the preview (`Ctrl+Shift+Q`, drag its top edge). **Problems** lists lint findings with the
health grade and category meters; **Links** lists broken links, cycles and backlinks across the open folder;
**Changes** lists the structural changes of the current visual diff. Click a row to jump to the source line and
highlight the element in the preview. The dock remembers its height, tab and open state.

### Architecture Linter & Layout Health

**Tools > Linter > Lint & Health** (`Shift+F7`) checks flowchart, sequence, class, ER and state diagrams:

| Rule | Checks |
|------|--------|
| <a id="lint-arch001"></a>`ARCH001` cyclic-dependency | Cycles between nodes (warn) |
| <a id="lint-arch002"></a>`ARCH002` orphan-node | Nodes with no edges (warn, fix: remove orphans) |
| <a id="lint-arch003"></a>`ARCH003` disconnected-components | Diagram splits into unconnected groups (info) |
| <a id="lint-arch004"></a>`ARCH004` dense-subgraph | More than 12 direct members (warn) |
| <a id="lint-arch005"></a><a id="lint-arch006"></a>`ARCH005` / `ARCH006` high-fan-out / high-fan-in | More than 6 outgoing / incoming edges (warn) |
| <a id="lint-arch007"></a>`ARCH007` crossing-hotspot | More than 8 estimated edge crossings (warn) |
| <a id="lint-arch008"></a>`ARCH008` excessive-nesting | Subgraphs nested deeper than 3 (warn) |
| <a id="lint-arch009"></a>`ARCH009` oversized-diagram | More than 60 nodes or 120 edges (info) |
| <a id="lint-style001"></a><a id="lint-style002"></a><a id="lint-style003"></a><a id="lint-style004"></a><a id="lint-style005"></a><a id="lint-style006"></a>`STYLE001`–`STYLE006` | Duplicate labels, inconsistent id casing, unlabeled decision edges, missing direction, long labels, generic ids (opt-in) |
| <a id="lint-seq001"></a><a id="lint-seq002"></a>`SEQ001` / `SEQ002` | Too many participants / unused participant |
| <a id="lint-cls001"></a><a id="lint-er001"></a>`CLS001` god-class · `ER001` entity-without-key | Class with more than 15 members · entity without a `PK` |

The **health score** (0–100, grade A–F) weighs Structure 40, Complexity 30 and Readability 30. The status bar shows
`Health B · 84`; the preview marks offending nodes and edges (toggle with **View > Show Lint Hotspots**). **Fix all
safe** applies the safe fixes as one undoable edit (a local version is saved first); each fix shows a preview first.

Suppress findings in the source with `%% mermaidlint-disable ARCH002`, `%% mermaidlint-enable`,
`%% mermaidlint-disable-next-line ARCH005` or `%% mermaidlint-disable-file`.

**`.mermaidlint.json`** (found by searching upward from the file to the workspace or git root; create one with
**Tools > Linter > Create .mermaidlint.json**) sets `extends` (`recommended`, `strict`, `none`), per-rule severities
and options, `thresholds`, `naming`, `ignore` globs, `ignoreElements`, `health.weights` and `failOn`. The bundled
`mermaidlint.schema.json` gives editors IntelliSense. A config with errors isn't applied; its errors appear in
Problems as `CFG` issues.

### Multi-file workspace links

Link documents and diagrams with `[[payments]]`, `[[arch/payments#checkout-flow]]` or `[[payments#checkout-flow|Checkout]]`
(Markdown text), name a diagram with `%% @id checkout-flow` (or front matter `id:`), and keep using Markdown links,
`click … href`, `%% @link` and `%% @parent`. **Tools > Check Workspace Links** (`Alt+F7`) reports broken files,
anchors and diagram ids (`LINK001`–`LINK004`), cycles (`LINK005`) and ambiguous wiki links (`LINK006`); the status
bar shows `⚠ 3 links` while any are broken. **File > Export Workspace…** writes SVG/PNG per diagram, an `INDEX.md`
catalogue, a self-contained offline HTML bundle and PowerPoint decks, plus `export-report.json` / `export-report.md`.

### PowerPoint and wiki round-trip

**File > Export > Walkthrough as PowerPoint…** (also the third format in the walkthrough export dialog) writes one
slide per step with the diagram as SVG (PNG fallback for older readers), a callout for the focused element, a step
badge and the step notes as speaker notes.

Publish profiles can target **Jira Cloud** (issue comment or a section of the description; email + API token, stored
with DPAPI). **Embed round-trip metadata** adds one Mermaid comment line (`%% mdd-wiki v=1 id=… sha256=…`) that
renders nothing, so **File > Wiki Round-Trip** can export to / import from Confluence storage (`.confluence.xhtml`),
Notion blocks (`.notion.json`) and Jira ADF (`.jira-adf.json`) files, and **Pull & compare** tells you whether the
wiki, your copy or both changed (pull, push or resolve in the diff view).

### `mermaid-diagram-cli`

A cross-platform command-line tool (.NET 8) for CI pipelines, shipped separately from the app:

```
mermaid-diagram-cli lint docs --format sarif --output mermaid.sarif
mermaid-diagram-cli validate docs
mermaid-diagram-cli diff git:main:docs/payments.md docs/payments.md --format md
mermaid-diagram-cli workspace-check docs
mermaid-diagram-cli batch-export docs --formats html,md,svg --output site
```

| Exit code | Meaning |
|-----------|---------|
| `0` | OK |
| `1` | Findings at or above `--fail-on` (or changes with `--fail-on-change`, or failed export items) |
| `2` | Usage or I/O error, invalid config, missing renderer, cancellation |

SVG/PNG export starts a local headless Chrome or Edge with networking blocked; without one, `svg`/`png` fail with
exit code 2 and everything else still works. The CLI never connects to the network. Templates for GitHub Actions,
Bitbucket Pipelines and Azure Pipelines are in `examples/ci/`.

`settings.json` gains `Insights.DockOpen`, `Insights.DockHeight`, `Insights.Tab`, `Lint.ShowHotspots`,
`History.DiffMode` and `History.LocalVersionsEnabled`; `session.json` is unchanged.
