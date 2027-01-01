// Generates the compressed draw.io fixtures next to this script with Node's zlib:
//   base64(deflateRawSync(encodeURIComponent(xml)))
// which is the algorithm draw.io uses (Graph.compress via pako), so DrawioCompressionTests is a
// cross-implementation known-answer test. Run: node make-compressed.mjs   (deterministic output)
import { deflateRawSync } from 'node:zlib';
import { writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const out = (name, text) => writeFileSync(join(here, name), text, 'utf8');
const compress = (xml) => deflateRawSync(Buffer.from(encodeURIComponent(xml), 'utf8')).toString('base64');
const esc = (s) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

const model = (cells) =>
  '<mxGraphModel dx="800" dy="600" grid="1" gridSize="10" guides="1" tooltips="1" connect="1" arrows="1" fold="1" page="1" ' +
  'pageScale="1" pageWidth="850" pageHeight="1100" math="0" shadow="0"><root><mxCell id="0"/><mxCell id="1" parent="0"/>' +
  cells + '</root></mxGraphModel>';

const vertex = (id, label, x, y, style = 'rounded=0;whiteSpace=wrap;html=1;') =>
  `<mxCell id="${id}" value="${esc(label)}" style="${style}" vertex="1" parent="1">` +
  `<mxGeometry x="${x}" y="${y}" width="120" height="60" as="geometry"/></mxCell>`;
const edge = (id, s, t, label = '') =>
  `<mxCell id="${id}" value="${esc(label)}" style="endArrow=classic;html=1;rounded=0;" edge="1" parent="1" source="${s}" target="${t}">` +
  `<mxGeometry relative="1" as="geometry"/></mxCell>`;

// 1. Single compressed page: Start -> Decision -> End, labels with characters encodeURIComponent and
//    Uri.EscapeDataString treat differently (!'()*) plus non-ASCII.
const singleModel = model(
  vertex('a', "Start (it's *here*)!", 40, 40) +
  vertex('b', 'Décision → ✓', 40, 160, 'rhombus;whiteSpace=wrap;html=1;') +
  vertex('c', 'End 🎉', 40, 280, 'ellipse;whiteSpace=wrap;html=1;') +
  edge('e1', 'a', 'b', 'go') + edge('e2', 'b', 'c', 'yes'));
out('compressed-single.drawio',
  `<mxfile host="app.diagrams.net" agent="node-fixture" version="24.7.0"><diagram id="single" name="Page-1">${compress(singleModel)}</diagram></mxfile>\n`);

// 2. Three compressed pages with different cell counts.
const pages = [
  ['p1', 'Overview', model(vertex('a', 'Alpha', 40, 40) + vertex('b', 'Beta', 240, 40) + edge('e1', 'a', 'b'))],
  ['p2', 'Details', model(vertex('x', 'X', 40, 40) + vertex('y', 'Y', 40, 160) + vertex('z', 'Z', 40, 280) + edge('e1', 'x', 'y') + edge('e2', 'y', 'z'))],
  ['p3', 'Empty-ish', model(vertex('only', 'Only node', 40, 40))]
];
out('compressed-3pages.drawio',
  '<mxfile host="app.diagrams.net" agent="node-fixture" version="24.7.0">' +
  pages.map(([id, name, m]) => `<diagram id="${id}" name="${name}">${compress(m)}</diagram>`).join('') + '</mxfile>\n');

// 3. Known-answer pairs (plain model XML, Node-compressed payload).
const katInputs = [
  singleModel,
  model(vertex('q', "quotes \" and 'apostrophes' (parens) *stars* !bang", 0, 0)),
  model(vertex('u', '日本語 ✓ emoji 🚀 – dash', 0, 0)),
  '<mxGraphModel><root><mxCell id="0"/></root></mxGraphModel>'
];
out('compressed-kat.json', JSON.stringify(katInputs.map((xml) => ({ xml, compressed: compress(xml) })), null, 2) + '\n');

// 4. .drawio.svg with a plain and with a compressed embedded model.
const svgModel = model(vertex('s1', 'In SVG', 20, 20) + vertex('s2', 'Also <b>in</b> SVG', 20, 120) + edge('e1', 's1', 's2'));
const svg = (content) =>
  `<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" version="1.1" width="161px" height="201px" ` +
  `viewBox="-0.5 -0.5 161 201" content="${esc(content)}"><defs/><g><rect x="20" y="20" width="120" height="60" fill="#ffffff" stroke="#000000"/>` +
  `<rect x="20" y="120" width="120" height="60" fill="#ffffff" stroke="#000000"/><path d="M 80 80 L 80 120" fill="none" stroke="#000000"/></g></svg>\n`;
out('svg-plain.drawio.svg', svg(`<mxfile host="app.diagrams.net" version="24.7.0"><diagram id="svgp" name="Page-1">${svgModel}</diagram></mxfile>`));
out('svg-compressed.drawio.svg', svg(`<mxfile host="app.diagrams.net" version="24.7.0"><diagram id="svgc" name="Page-1">${compress(svgModel)}</diagram></mxfile>`));

// 5. Inflate bomb: ~25 MB of repeated text compresses to a few KB; the reader must stop at 20 MB while inflating.
const bomb = deflateRawSync(Buffer.alloc(25 * 1024 * 1024, 0x41)).toString('base64');
out('hostile-inflate-bomb.drawio', `<mxfile host="x"><diagram id="bomb" name="Bomb">${bomb}</diagram></mxfile>\n`);

// 6. Deep nesting: a parent chain of 70 containers (cap is 64).
let deep = '';
for (let i = 0; i < 70; i++) {
  deep += `<mxCell id="d${i}" value="" style="swimlane;" vertex="1" parent="${i === 0 ? '1' : 'd' + (i - 1)}"><mxGeometry width="10" height="10" as="geometry"/></mxCell>`;
}
out('hostile-deep-nesting.drawio', `<mxfile host="x"><diagram id="deep" name="Deep">${model(deep)}</diagram></mxfile>\n`);
