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
| `Ctrl+Shift+F` | Search in Workspace | Full-text search across the open folder (and open files) |
| `F11` or `F5` | Focus / Presentation Mode | Full screen with only the rendered preview; press again or `Escape` to restore your layout |
| `Escape` | Exit Focus Mode / full-screen preview | Leaves Focus Mode (when no dialog, Quick Open or Find bar is open) or the full-screen preview |
| `F7` | Check & Fix Mermaid Syntax | Opens the syntax checker dialog (Mermaid files only) |
| `Ctrl+F11` | Full-screen preview | Preview fills the window (menu bar hidden), without going full screen |
| `Ctrl+F5` | Refresh preview | Forces the preview panel to re-render |

### Understanding F11 vs Ctrl+F11

**F11 (Focus / Presentation Mode)** switches the window to full screen and hides the menu bar,
toolbar, tab bar, sidebar and status bar so the rendered document fills the screen. Press `F11`
(or `F5`) again, or `Escape`, to get back exactly the window size, panels and sidebar you had.
If Windows intercepts F11 on your keyboard (for example as a media key), use `F5` or
**View > Focus / Presentation Mode**.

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
