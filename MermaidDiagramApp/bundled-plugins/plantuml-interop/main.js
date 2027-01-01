// PlantUML Interop — a bundled Tier 1 plugin of MermaidDiagram 2.0 (docs/PLUGIN_SDK.md).
//
// Runs in the sandboxed plugin worker like any third-party web plugin: no DOM, no network, no storage. Everything it
// does goes through the frozen `mermaidApp` API. The PlantUML <-> Mermaid converters live in the host (C#, service
// `plantuml`, permission `host.plantuml`) so they can be unit-tested and never touch the file system (`!include` and
// the rest of the preprocessor are refused there); this plugin owns the contribution declarations, file sniffing,
// the PlantUML compatibility linter (pure JS, below), the two commands and the user-facing messages.
// ES2020, no dependencies.
'use strict';

const EXPORTABLE_TYPES = ['flowchart', 'sequence', 'class', 'state', 'er'];
const UNSUPPORTED_EXPORT = 'PlantUML export supports flowchart, sequence, class, state and ER diagrams.';
const PLANTUML_EXTENSIONS = ['.puml', '.plantuml', '.pu', '.iuml', '.wsd'];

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
  for (const ext of PLANTUML_EXTENSIONS.concat(['.txt'])) {
    if (lower.endsWith(ext)) return name.slice(0, name.length - ext.length) || 'diagram';
  }
  const dot = name.lastIndexOf('.');
  return dot > 0 ? name.slice(0, dot) : name;
}

// Files without a PlantUML extension (sniffed files) are checked with the host's detector first
function needsSniff(fileName, extension) {
  const lower = String(fileName || '').toLowerCase();
  const ext = String(extension || '').toLowerCase();
  return !PLANTUML_EXTENSIONS.includes(ext) && !PLANTUML_EXTENSIONS.some(e => lower.endsWith(e));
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

// The diagram at the caret, else the first one (the command only shows when the document has a diagram)
async function diagramIndexFor(ctx) {
  const active = ctx && ctx.activeDiagram;
  if (active && active.type && !EXPORTABLE_TYPES.includes(active.type)) {
    await host.notify(UNSUPPORTED_EXPORT, 'warning');
    return null;
  }
  return active && Number.isInteger(active.index) ? active.index : 0;
}

// ---------------------------------------------------------------------------------------------------------------
// importer: .puml / .plantuml / .pu / .iuml / .wsd (and sniffed text files)

mermaidApp.registerImporter('plantuml', {
  async import(ctx) {
    const fileName = String(ctx.fileName || 'diagram.puml');
    let text = typeof ctx.text === 'string' ? ctx.text : null;
    if (text === null && typeof ctx.bytesBase64 === 'string') text = decodeBase64Utf8(ctx.bytesBase64);
    if (text === null || !text.trim()) throw new Error('The file is empty.');

    const detected = await host.invoke('plantuml', 'detect', { text });
    if (needsSniff(fileName, ctx.extension) && (!detected || !detected.isPlantUml)) {
      throw new Error(`'${fileName}' isn't a PlantUML diagram.`);
    }

    const params = { text, fileName };
    if (Number.isInteger(ctx.pageIndex) && ctx.pageIndex >= 0) params.page = ctx.pageIndex;
    if (ctx.allPages === true) params.allPages = true;
    const result = await host.invoke('plantuml', 'import', params);
    const warnings = warningList(result.warnings);
    if (result.pageCount > 1 && !params.allPages) {
      const names = Array.isArray(result.pageNames) ? result.pageNames : [];
      const page = names[params.page || 0] || `Diagram ${(params.page || 0) + 1}`;
      warnings.unshift(`This file has ${result.pageCount} diagrams; imported '${page}'. Use File ▸ Import to choose another one or import all of them.`);
    }
    return {
      mermaid: result.mermaid,
      suggestedName: result.suggestedName || stemOf(fileName) + (params.allPages ? '.md' : '.mmd'),
      warnings
    };
  }
});

// ---------------------------------------------------------------------------------------------------------------
// exporter: .puml (the host converts the active document's diagram; the plugin can't inject source)

mermaidApp.registerExporter('plantuml', {
  async export(ctx) {
    const diagram = ctx.diagram;
    if (!diagram || !Number.isInteger(diagram.index)) throw new Error('There is no diagram to export.');
    if (diagram.type && !EXPORTABLE_TYPES.includes(diagram.type)) throw new Error(UNSUPPORTED_EXPORT);
    const result = await host.invoke('plantuml', 'export', { diagramIndex: diagram.index });
    return { content: result.content, encoding: 'utf8', warnings: warningList(result.warnings) };
  }
});

// ---------------------------------------------------------------------------------------------------------------
// linter: PlantUML compatibility (pure JS, deterministic; lines are 1-based within the diagram source)

function lintPlantUmlCompat(source) {
  const diagnostics = [];
  const type = diagramTypeOf(source);
  if (type === 'architecture-beta' || type === 'architecture') {
    diagnostics.push({ line: 1, severity: 'info', code: 'PUML002', message: 'Architecture diagrams have no PlantUML equivalent.' });
    return diagnostics;
  }
  if (!EXPORTABLE_TYPES.includes(type)) {
    diagnostics.push({ line: 1, severity: 'info', code: 'PUML001', message: UNSUPPORTED_EXPORT });
    return diagnostics;
  }
  const lines = String(source || '').split(/\r?\n/);
  let inFrontMatter = lines.length > 0 && lines[0].trim() === '---';
  let subgraphDepth = 0;
  lines.forEach((raw, i) => {
    const line = i + 1;
    const text = raw.trim();
    if (inFrontMatter) {
      if (i > 0 && text === '---') inFrontMatter = false;
      return;
    }
    if (!text || text.startsWith('%%')) return;

    if (/^click\s+\S+/.test(text)) {
      diagnostics.push({ line, severity: 'warning', code: 'PUML003', message: 'Click links and callbacks are dropped in PlantUML.' });
    }
    if (/^(classDef|style|class)\s+\S+/.test(text) && (type !== 'class' || !/^class\s/.test(text))) {
      diagnostics.push({ line, severity: 'info', code: 'PUML004', message: 'classDef and style colours are dropped in PlantUML.' });
    } else if (/:::[A-Za-z_]/.test(text)) {
      diagnostics.push({ line, severity: 'info', code: 'PUML004', message: 'classDef and style colours are dropped in PlantUML.' });
    }
    if (/^linkStyle\s/.test(text)) {
      diagnostics.push({ line, severity: 'info', code: 'PUML005', message: 'linkStyle is dropped in PlantUML.' });
    }
    if (type === 'flowchart') {
      if (/^subgraph\b/.test(text)) subgraphDepth++;
      else if (text === 'end' && subgraphDepth > 0) subgraphDepth--;
      else if (subgraphDepth > 0 && /^direction\s+(TB|TD|BT|LR|RL)\b/.test(text)) {
        diagnostics.push({ line, severity: 'info', code: 'PUML006', message: 'Subgraph directions are dropped in PlantUML.' });
      }
    }
  });
  return diagnostics;
}

mermaidApp.registerLinter('plantuml-compat', {
  lint(ctx) {
    return lintPlantUmlCompat(ctx && ctx.diagram ? ctx.diagram.source : '');
  }
});

// ---------------------------------------------------------------------------------------------------------------
// commands

mermaidApp.registerCommand('copy-plantuml', async (ctx) => {
  const index = await diagramIndexFor(ctx);
  if (index === null) return;
  const result = await host.invoke('plantuml', 'export', { diagramIndex: index });
  await host.copyText(result.content);
  const warnings = warningList(result.warnings);
  await host.notify(warnings.length ? `Copied as PlantUML (${warnings.length} item(s) approximated or dropped).` : 'Copied as PlantUML.', 'success');
});

// The plugin can't read the clipboard: paste the PlantUML text into a tab (Ctrl+V), then run this command. The active
// document is converted and the Mermaid opens in a new untitled tab (the pasted text is left untouched).
mermaidApp.registerCommand('paste-plantuml', async () => {
  const doc = await host.getActiveDocument();
  const text = doc && typeof doc.text === 'string' ? doc.text : '';
  const detected = text.trim() ? await host.invoke('plantuml', 'detect', { text }) : null;
  if (!detected || !detected.isPlantUml) {
    await host.notify('Paste the PlantUML text into a new tab (Ctrl+N, Ctrl+V), then run this command again.', 'info');
    return;
  }
  const result = await host.invoke('plantuml', 'import', { text, fileName: doc.fileName || 'pasted.puml', allPages: detected.pageCount > 1 });
  await host.openNewDocument({ source: result.mermaid, suggestedName: result.suggestedName || 'pasted.mmd' });
  const warnings = warningList(result.warnings);
  await host.notify(warnings.length ? `Converted from PlantUML with ${warnings.length} warning(s).` : 'Converted from PlantUML.', warnings.length ? 'warning' : 'success');
});
