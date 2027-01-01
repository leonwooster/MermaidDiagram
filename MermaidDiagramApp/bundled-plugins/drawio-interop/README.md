# draw.io Interop (bundled plugin)

`com.mermaiddiagram.drawio-interop` ships with MermaidDiagram 1.9.0 and later. It is a regular **Tier 1 web plugin**:
it is discovered, consented, activated and sandboxed exactly like a plugin you install yourself, so it doubles as the
worked example in [docs/PLUGIN_SDK.md](../../../docs/PLUGIN_SDK.md). Bundled plugins are read-only: you can disable
this one in **Tools ▸ Plugins…** (`Ctrl+Shift+X`), but not uninstall or edit it.

## What it does

| Feature | Where |
|---|---|
| Export the diagram at the caret to an editable `.drawio` file | File ▸ Export ▸ draw.io Diagram (.drawio)… |
| Export an SVG that draw.io opens as an editable diagram (`.drawio.svg`) | File ▸ Export ▸ Editable SVG for draw.io (.drawio.svg)… |
| Import `.drawio`, `.drawio.xml`, `.drawio.svg` and draw.io `.xml` files (compressed and multi-page files included) into a new untitled tab | File ▸ Import ▸ draw.io Diagram…, drag and drop, double-click |
| Open the diagram in draw.io Desktop, then re-import your changes as one undoable edit | Tools ▸ draw.io ▸ Open in draw.io / Re-import from draw.io |
| Open the diagram in draw.io on the web (`app.diagrams.net`) | Tools ▸ draw.io ▸ Open in draw.io (web) |
| Copy the diagram as draw.io XML (paste it into draw.io) | Tools ▸ draw.io ▸ Copy as draw.io XML |
| Warn about Mermaid features draw.io can't represent | Check Mermaid Syntax (F7), rules `DIO001`–`DIO008` |

Supported diagram types for export: **flowchart, sequence, ER, class and state**.

## Permissions

| Permission | Why |
|---|---|
| `document.read` | read the diagram being exported or checked |
| `document.write` | importers open a new tab; re-import replaces the diagram (one Ctrl+Z) |
| `files.import` / `files.export` | receive the file you picked / save to the file you picked |
| `clipboard.write` | Copy as draw.io XML (only while you run the command) |
| `ui.notify` | short notifications |
| `host.drawio` | the built-in draw.io converter (runs in the app, not in the plugin) |

The plugin never sees file paths, never touches the network and keeps no data of its own.

## Round-trip rules

- Every exported file carries the original Mermaid source and a fingerprint of the draw.io model. If you only **move or
  resize** shapes in draw.io, importing gives you back your original Mermaid text byte for byte.
- If you **change** labels, colours or add shapes, the Mermaid is regenerated; every original node id is kept (cells
  are named `n-<id>`, edges `e-<n>`, subgraphs `c-<id>`), so links, styles and references keep working.
- Re-import from the bridge replaces only the diagram you opened, and only if you haven't edited it in MermaidDiagram
  meanwhile; otherwise you are offered a new tab.

## Limitations

- `.drawio.png` files aren't supported; save as `.drawio` or `.drawio.svg` in draw.io.
- Click callbacks (`click A call fn()`), Markdown label formatting, Font Awesome icons, icon-pack icons and curve styles
  have no draw.io equivalent (the linter tells you which lines are affected). Unknown `@{ shape: … }` names become
  rectangles.
- Gantt, pie, mindmap and the other diagram types can't be exported to draw.io.
- Files are limited to 20 MB, 50 pages and 20,000 shapes per page; imports produce at most 2,000 Mermaid nodes/edges.
