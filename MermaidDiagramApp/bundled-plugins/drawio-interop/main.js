// draw.io Interop — the bundled Tier 1 plugin of MermaidDiagram 1.9 (docs/PLUGIN_SDK.md, worked example).
//
// Runs in the sandboxed plugin worker like any third-party web plugin: no DOM, no network, no storage. Everything it
// does goes through the frozen `mermaidApp` API. The XML conversion engine lives in the host (C#, service `drawio`,
// permission `host.drawio`) so it can be unit-tested; this plugin owns the contribution declarations, file sniffing,
// the draw.io compatibility linter (pure JS, below), command orchestration (bridge / web / clipboard) and the
// user-facing messages. ES2020, no dependencies.
'use strict';

const EXPORTABLE_TYPES = ['flowchart', 'sequence', 'er', 'class', 'state'];
const UNSUPPORTED_EXPORT = 'draw.io export supports flowchart, sequence, ER, class and state diagrams.';
const MAX_HOST_SVG = 2 * 1024 * 1024;   // the host's cap for the svg parameter

// Mermaid 11+ `@{ shape: … }` names the host converter maps to a draw.io shape (canonical names and aliases);
// anything else becomes a rectangle (DIO005).
const MAPPED_SHAPES = new Set([
  'rect', 'rounded', 'stadium', 'subproc', 'cyl', 'circle', 'dbl-circ', 'asymmetric', 'diam', 'hex', 'lean-r', 'lean-l',
  'trap-b', 'trap-t', 'doc', 'docs', 'notch-rect', 'text', 'fork', 'sm-circ', 'fr-circ', 'delay', 'h-cyl', 'lin-cyl',
  'curv-trap', 'div-rect', 'tri', 'flag', 'hourglass', 'brace', 'bolt',
  'rectangle', 'proc', 'process', 'event', 'pill', 'terminal', 'subroutine', 'framed-rectangle', 'fr-rect', 'cylinder',
  'database', 'db', 'circ', 'double-circle', 'odd', 'diamond', 'decision', 'question', 'rhombus', 'hexagon', 'prepare',
  'lean-right', 'in-out', 'lean-left', 'out-in', 'trapezoid-bottom', 'priority', 'trapezoid', 'trapezoid-top', 'manual',
  'inv-trapezoid', 'document', 'documents', 'st-doc', 'stacked-document', 'card', 'notched-rectangle', 'join',
  'small-circle', 'start', 'framed-circle', 'stop', 'half-rounded-rectangle', 'das', 'horizontal-cylinder', 'disk',
  'lined-cylinder', 'curved-trapezoid', 'display', 'div-proc', 'divided-rectangle', 'divided-process', 'triangle',
  'extract', 'paper-tape', 'collate', 'comment', 'brace-l', 'com-link', 'lightning-bolt'
]);

const TYPE_KEYWORDS = {
  graph: 'flowchart', flowchart: 'flowchart', 'flowchart-elk': 'flowchart', sequencediagram: 'sequence', erdiagram: 'er',
  classdiagram: 'class', 'classdiagram-v2': 'class', statediagram: 'state', 'statediagram-v2': 'state'
};

const host = mermaidApp.host;

// ---------------------------------------------------------------------------------------------------------------
// helpers

function stemOf(fileName) {
  const name = String(fileName || 'diagram').replace(/^.*[\\/]/, '');
  const lower = name.toLowerCase();
  for (const ext of ['.drawio.svg', '.drawio.xml', '.drawio', '.xml', '.svg']) {
    if (lower.endsWith(ext)) return name.slice(0, name.length - ext.length) || 'diagram';
  }
  const dot = name.lastIndexOf('.');
  return dot > 0 ? name.slice(0, dot) : name;
}

// `.xml` and plain `.svg` files may or may not be draw.io files: sniff them with the host's detector first
function needsSniff(fileName, extension) {
  const lower = String(fileName || '').toLowerCase();
  if (lower.endsWith('.drawio.xml') || lower.endsWith('.drawio.svg') || lower.endsWith('.drawio')) return false;
  const ext = String(extension || '').toLowerCase();
  return ext === '.xml' || ext === '.svg' || lower.endsWith('.xml') || lower.endsWith('.svg');
}

function decodeBase64Utf8(base64) {
  const binary = atob(base64);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return new TextDecoder('utf-8').decode(bytes);
}

function warningList(list) {
  return Array.isArray(list) ? list.filter(w => typeof w === 'string' && w.trim()).map(w => w.trim()) : [];
}

// Diagram type from the first meaningful line (front matter, blank lines, %% comments and directives skipped)
function diagramTypeOf(source) {
  const lines = String(source || '').split(/\r?\n/);
  let i = 0;
  if (lines.length && lines[0].trim() === '---') {
    for (i = 1; i < lines.length && lines[i].trim() !== '---'; i++) { /* front matter */ }
    i++;
  }
  for (; i < lines.length; i++) {
    const line = lines[i].trim();
    if (!line || line.startsWith('%%')) continue;
    const word = line.split(/[\s;{]/)[0].toLowerCase();
    return TYPE_KEYWORDS[word] || word;
  }
  return 'unknown';
}

// The diagram at the caret, else the first one (commands only show when the document has a diagram)
async function diagramIndexFor(ctx) {
  const active = ctx && ctx.activeDiagram;
  if (active && active.type && !EXPORTABLE_TYPES.includes(active.type)) {
    await host.notify(UNSUPPORTED_EXPORT, 'warning');
    return null;
  }
  return active && Number.isInteger(active.index) ? active.index : 0;
}

// ---------------------------------------------------------------------------------------------------------------
// importer: .drawio / .drawio.xml / .drawio.svg / sniffed .xml (and .svg)

mermaidApp.registerImporter('drawio', {
  async import(ctx) {
    const fileName = String(ctx.fileName || 'diagram.drawio');
    let text = typeof ctx.text === 'string' ? ctx.text : null;
    if (text === null && typeof ctx.bytesBase64 === 'string') text = decodeBase64Utf8(ctx.bytesBase64);
    if (text === null) throw new Error('The file is empty.');
    if (/\.drawio\.png$/i.test(fileName)) throw new Error('draw.io PNG files aren\'t supported. Save as .drawio or .drawio.svg in draw.io.');

    if (needsSniff(fileName, ctx.extension)) {
      const detected = await host.invoke('drawio', 'detect', { text });
      if (!detected || !detected.isDrawio) throw new Error(`'${fileName}' isn't a draw.io diagram.`);
    }

    const params = { text, fileName };
    if (Number.isInteger(ctx.pageIndex) && ctx.pageIndex >= 0) params.pageIndex = ctx.pageIndex;
    if (ctx.allPages === true) params.allPages = true;
    const result = await host.invoke('drawio', 'import', params);
    const warnings = warningList(result.warnings);
    if (result.pageCount > 1 && !params.allPages) {
      const names = Array.isArray(result.pageNames) ? result.pageNames : [];
      const page = names[params.pageIndex || 0] || `Page ${(params.pageIndex || 0) + 1}`;
      warnings.unshift(`This file has ${result.pageCount} pages; imported '${page}'. Use File ▸ Import to choose another page or import all pages.`);
    }
    return {
      mermaid: result.mermaid,
      suggestedName: stemOf(fileName) + (params.allPages ? '.md' : '.mmd'),
      warnings
    };
  }
});

// ---------------------------------------------------------------------------------------------------------------
// exporters: .drawio and editable .drawio.svg (the page supplies ctx.layout and ctx.svg)

function drawioExporter(format) {
  return {
    async export(ctx) {
      const diagram = ctx.diagram;
      if (!diagram || !Number.isInteger(diagram.index)) throw new Error('There is no diagram to export.');
      if (diagram.type && !EXPORTABLE_TYPES.includes(diagram.type)) throw new Error(UNSUPPORTED_EXPORT);
      const params = { diagramIndex: diagram.index, format, layout: ctx.layout || null };
      const warnings = [];
      if (format === 'drawio-svg') {
        if (typeof ctx.svg === 'string' && ctx.svg.length > 0 && ctx.svg.length <= MAX_HOST_SVG) params.svg = ctx.svg;
        else if (typeof ctx.svg === 'string' && ctx.svg.length > MAX_HOST_SVG) warnings.push('The preview SVG is too large to embed; a simplified drawing was used.');
      }
      const result = await host.invoke('drawio', 'export', params);
      return { content: result.content, encoding: 'utf8', warnings: warnings.concat(warningList(result.warnings)) };
    }
  };
}

mermaidApp.registerExporter('drawio', drawioExporter('drawio'));
mermaidApp.registerExporter('drawio-svg', drawioExporter('drawio-svg'));

// ---------------------------------------------------------------------------------------------------------------
// linter: draw.io compatibility (pure JS, deterministic; lines are 1-based within the diagram source)

function lintDrawioCompat(source) {
  const diagnostics = [];
  const type = diagramTypeOf(source);
  if (!EXPORTABLE_TYPES.includes(type)) {
    diagnostics.push({ line: 1, severity: 'info', code: 'DIO001', message: UNSUPPORTED_EXPORT });
    return diagnostics;
  }
  const lines = String(source || '').split(/\r?\n/);
  let inFrontMatter = lines.length > 0 && lines[0].trim() === '---';
  lines.forEach((raw, i) => {
    const line = i + 1;
    const text = raw.trim();
    if (inFrontMatter) {
      if (i > 0 && text === '---') inFrontMatter = false;
      return;
    }
    if (/^%%\s*@icon\b/.test(text)) {
      diagnostics.push({ line, severity: 'info', code: 'DIO006', message: 'Icon-pack icons aren\'t drawn in draw.io (kept for the round trip).' });
      return;
    }
    if (text.startsWith('%%')) return;

    const click = /^click\s+\S+\s+(\S+)/.exec(text);
    if (click) {
      const target = click[1];
      if (target === 'call' || target === 'callback' || (target !== 'href' && !target.startsWith('"') && !target.startsWith("'"))) {
        diagnostics.push({ line, severity: 'warning', code: 'DIO002', message: 'Click callbacks are dropped in draw.io.' });
      }
    }
    if (text.includes('"`')) {
      diagnostics.push({ line, severity: 'info', code: 'DIO003', message: 'Markdown formatting in labels becomes plain text in draw.io.' });
    }
    if (/\bfa:fa-/.test(text)) {
      diagnostics.push({ line, severity: 'info', code: 'DIO004', message: 'Font Awesome icons become text in draw.io.' });
    }
    const shapePattern = /@\{[^}]*?\bshape\s*:\s*["']?([A-Za-z0-9_-]+)/g;
    let shape;
    while ((shape = shapePattern.exec(text)) !== null) {
      if (!MAPPED_SHAPES.has(shape[1].toLowerCase())) {
        diagnostics.push({ line, severity: 'warning', code: 'DIO005', message: `Shape '${shape[1]}' becomes a rectangle in draw.io.` });
      }
    }
    if (type === 'sequence') {
      const seq = /^(box|create|destroy)\b/.exec(text);
      if (seq) {
        diagnostics.push({ line, severity: 'info', code: 'DIO007', message: `Sequence '${seq[1]}' statements are approximated in draw.io.` });
      }
    }
    if (/^linkStyle\s+default\b/.test(text) && /\binterpolate\b/.test(text)) {
      diagnostics.push({ line, severity: 'warning', code: 'DIO008', message: 'Curve styles aren\'t exported.' });
    }
  });
  return diagnostics;
}

mermaidApp.registerLinter('drawio-compat', {
  lint(ctx) {
    return lintDrawioCompat(ctx && ctx.diagram ? ctx.diagram.source : '');
  }
});

// ---------------------------------------------------------------------------------------------------------------
// commands (the host owns the temp file, the launch, the watcher and the one-undo-step re-import, and shows their UI:
// the bridge bar, the "draw.io not found" choices, the web clipboard hint, the re-import toast / conflict bar; the
// plugin doesn't notify for those to avoid double messages)

mermaidApp.registerCommand('open-desktop', async (ctx) => {
  const index = await diagramIndexFor(ctx);
  if (index === null) return;
  await host.invoke('drawio', 'openInDesktop', { diagramIndex: index });
});

mermaidApp.registerCommand('open-web', async (ctx) => {
  const index = await diagramIndexFor(ctx);
  if (index === null) return;
  await host.invoke('drawio', 'openInWeb', { diagramIndex: index });
});

mermaidApp.registerCommand('reimport', async () => {
  const status = await host.invoke('drawio', 'bridgeStatus', {});
  if (!status || !status.active) {
    await host.notify('No draw.io bridge is active. Use Open in draw.io first.', 'warning');
    return;
  }
  await host.invoke('drawio', 'reimport', {});
});

mermaidApp.registerCommand('copy-xml', async (ctx) => {
  const index = await diagramIndexFor(ctx);
  if (index === null) return;
  const result = await host.invoke('drawio', 'export', { diagramIndex: index, format: 'xml' });
  await host.copyText(result.content);
  await host.notify(`Copied as draw.io XML (${result.shapes} shapes, ${result.connectors} connectors).`, 'success');
});
