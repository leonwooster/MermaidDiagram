using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The offline viewer embedded in every commentable HTML snapshot (spec §3.5.5/§3.5.6): script and
    /// stylesheet compiled in as raw string literals. The script builds all UI with DOM APIs and
    /// <c>textContent</c>, re-checks the sanitized SVG after <c>DOMParser</c>, never touches the network,
    /// and uses no <c>eval</c> or inline handlers. Line endings are normalized to LF so the CSP
    /// <c>sha256-</c> hash (computed over these exact characters) also matches what the browser hashes
    /// after its own CR/LF normalization, whatever line endings the source checkout uses.
    /// </summary>
    internal static class SnapshotViewerAssets
    {
        /// <summary>Viewer script (the text between <c>&lt;script&gt;</c> and <c>&lt;/script&gt;</c>), LF line endings.</summary>
        internal static readonly string ViewerScript = NormalizeNewlines(RawViewerScript);

        /// <summary>Viewer stylesheet (the text inside <c>&lt;style&gt;</c>), LF line endings.</summary>
        internal static readonly string ViewerCss = NormalizeNewlines(RawViewerCss);

        private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        private const string RawViewerScript = """"
(function () {
  'use strict';
  /* MermaidDiagram commentable snapshot viewer. Offline only: no network, no eval, no inline handlers.
     All UI is built with DOM APIs and textContent; the diagram SVG is parsed with DOMParser,
     re-checked and imported. */
  var DOC = document;
  var WIN = window;
  var MATH = WIN.Math;
  var SVG_NS = 'http://www.w3.org/2000/svg';
  var XHTML_NS = 'http://www.w3.org/1999/xhtml';
  var MIN_ITER = 100000;
  var MAX_ITER = 2000000;
  var MAX_COMMENTS = 2000;
  var MAX_TEXT = 4000;
  var MAX_AUTHOR = 80;
  var MAX_TITLE = 200;
  var MAX_NOTE = 2000;
  var MAX_IMPORT_CHARS = 16 * 1024 * 1024;
  var AAD_TEXT = 'mdd-snapshot-v1';
  var MSG_DAMAGED = 'This snapshot is damaged.';
  var MSG_WRONG = 'That passphrase didn\'t unlock this snapshot.';
  var MSG_INSECURE = 'Open this file directly from disk or over https to unlock it.';
  var ID_RE = /^[A-Za-z0-9-]{8,32}$/;
  var B64_RE = /^[A-Za-z0-9+\/]+={0,2}$/;
  var XHTML_OK = { div: 1, span: 1, p: 1, br: 1, b: 1, i: 1, em: 1, strong: 1, code: 1, small: 1, sub: 1, sup: 1 };
  var SVG_DROP = { script: 1, iframe: 1, object: 1, embed: 1, audio: 1, video: 1, animate: 1, animatetransform: 1,
    animatemotion: 1, set: 1, handler: 1, listener: 1, feimage: 1 };
  var THEMES = ['system', 'light', 'dark'];
  var THEME_LABELS = { system: 'System', light: 'Light', dark: 'Dark' };

  /* Original document pieces, captured before anything changes, so "Save copy" can rebuild the file byte-for-byte. */
  var SCRIPT_TEXT = DOC.currentScript ? DOC.currentScript.textContent : '';
  var ORIG_THEME = DOC.documentElement.getAttribute('data-theme') || 'system';
  var TITLE_EL = DOC.querySelector('head title');
  var ORIG_TITLE = TITLE_EL ? TITLE_EL.textContent : '';
  var CSP_META = DOC.querySelector('meta[http-equiv="Content-Security-Policy"]');
  var CSP_TEXT = CSP_META ? CSP_META.getAttribute('content') || '' : '';
  var GEN_META = DOC.querySelector('meta[name="generator"]');
  var GENERATOR = GEN_META ? GEN_META.getAttribute('content') || '' : '';
  var STYLE_EL = DOC.querySelector('head style');
  var CSS_TEXT = STYLE_EL ? STYLE_EL.textContent : '';

  var app = DOC.getElementById('mdd-app');
  var ui = {};
  var state = {
    payload: null,
    comments: [],
    sealed: null,
    width: 800,
    height: 600,
    scale: 1,
    tx: 0,
    ty: 0,
    userZoomed: false,
    commentMode: false,
    filter: 'open',
    author: '',
    theme: 'system',
    editing: null,
    drag: null
  };

  /* ---------- small DOM helpers ---------- */
  function el(tag, props, text) {
    var node = DOC.createElement(tag);
    if (props) {
      Object.keys(props).forEach(function (k) {
        var v = props[k];
        if (v === null || v === undefined || v === false) { return; }
        if (k === 'className') { node.className = v; }
        else if (k === 'hidden') { node.hidden = true; }
        else { node.setAttribute(k, v === true ? '' : String(v)); }
      });
    }
    if (text !== undefined && text !== null) { node.textContent = String(text); }
    return node;
  }
  function clear(node) { while (node.firstChild) { node.removeChild(node.firstChild); } }
  function on(node, type, fn, opts) { node.addEventListener(type, fn, opts || false); }
  function button(id, label, extra) {
    var props = { type: 'button', id: id, className: 'mdd-btn' };
    if (extra) { Object.keys(extra).forEach(function (k) { props[k] = extra[k]; }); }
    return el('button', props, label);
  }
  function clamp(v, lo, hi) { return MATH.min(hi, MATH.max(lo, v)); }
  function setStatus(text) { if (ui.status) { ui.status.textContent = text || ''; } }

  /* ---------- encoding helpers ---------- */
  function utf8(text) { return new TextEncoder().encode(text); }
  function b64ToBytes(s) {
    if (typeof s !== 'string' || s.length === 0 || s.length % 4 !== 0 || !B64_RE.test(s)) { return null; }
    try {
      var bin = WIN.atob(s);
      var out = new Uint8Array(bin.length);
      for (var i = 0; i < bin.length; i++) { out[i] = bin.charCodeAt(i); }
      return out;
    } catch (e) { return null; }
  }
  function bytesToB64(bytes) {
    var s = '';
    for (var i = 0; i < bytes.length; i += 0x8000) {
      s += String.fromCharCode.apply(null, Array.prototype.slice.call(bytes.subarray(i, i + 0x8000)));
    }
    return WIN.btoa(s);
  }
  function escapeHtml(s) {
    return String(s).replace(/[&<>"']/g, function (c) {
      return c === '&' ? '&amp;' : c === '<' ? '&lt;' : c === '>' ? '&gt;' : c === '"' ? '&quot;' : '&#39;';
    });
  }
  /* Attribute values: the same four characters the C# builder encodes. */
  function escapeAttr(s) {
    return String(s).replace(/[&<>"]/g, function (c) {
      return c === '&' ? '&amp;' : c === '<' ? '&lt;' : c === '>' ? '&gt;' : '&quot;';
    });
  }
  /* JSON that can never contain a closing script tag (mirrors System.Text.Json's escaping of < > & '). */
  function safeJson(obj) {
    return JSON.stringify(obj).replace(/[<>&'\u2028\u2029]/g, function (c) {
      return '\\u' + ('000' + c.charCodeAt(0).toString(16).toUpperCase()).slice(-4);
    });
  }
  function randomId() {
    var bytes = new Uint8Array(8);
    if (WIN.crypto && WIN.crypto.getRandomValues) { WIN.crypto.getRandomValues(bytes); }
    else { for (var i = 0; i < 8; i++) { bytes[i] = MATH.floor(MATH.random() * 256); } }
    return Array.prototype.map.call(bytes, function (b) { return ('0' + b.toString(16)).slice(-2); }).join('');
  }
  function safeFileStem(title) {
    var s = String(title || '').replace(/[^A-Za-z0-9._-]+/g, '-').replace(/^[-.]+|[-.]+$/g, '').slice(0, 80);
    return s || 'snapshot';
  }
  function download(name, mime, text) {
    var blob = new Blob([text], { type: mime });
    var url = URL.createObjectURL(blob);
    var a = el('a', { href: url, download: name, className: 'mdd-download-link', hidden: true });
    DOC.body.appendChild(a);
    a.click();
    DOC.body.removeChild(a);
    /* Revoke late: revoking while the browser still resolves the file name breaks the download. */
    WIN.setTimeout(function () { URL.revokeObjectURL(url); }, 60000);
  }

  /* ---------- comment validation (same rules as CommentableHtmlSnapshotService.TryParseCommentsJson) ---------- */
  function parseTime(s) {
    if (typeof s !== 'string' || s.length === 0 || s.length > 40) { return NaN; }
    return Date.parse(s);
  }
  function validateComment(c) {
    if (!c || typeof c !== 'object' || Array.isArray(c)) { return 'is not an object'; }
    if (typeof c.id !== 'string' || !ID_RE.test(c.id)) { return 'has an invalid id'; }
    if (typeof c.number !== 'number' || !Number.isInteger(c.number) || c.number < 1 || c.number > 1000000) { return 'has an invalid number'; }
    if (typeof c.x !== 'number' || !isFinite(c.x) || typeof c.y !== 'number' || !isFinite(c.y)) { return 'has invalid coordinates'; }
    var author = c.author === undefined || c.author === null ? '' : c.author;
    if (typeof author !== 'string' || author.length > MAX_AUTHOR) { return 'has an invalid author'; }
    if (typeof c.text !== 'string' || c.text.trim().length === 0 || c.text.length > MAX_TEXT) { return 'has invalid text'; }
    var created = parseTime(c.createdUtc);
    if (isNaN(created)) { return 'has an invalid createdUtc'; }
    var updated = c.updatedUtc === undefined || c.updatedUtc === null ? created : parseTime(c.updatedUtc);
    if (isNaN(updated)) { return 'has an invalid updatedUtc'; }
    if (c.resolved !== undefined && c.resolved !== null && typeof c.resolved !== 'boolean') { return 'has an invalid resolved flag'; }
    var resolvedAt = null;
    if (c.resolvedUtc !== undefined && c.resolvedUtc !== null) {
      resolvedAt = parseTime(c.resolvedUtc);
      if (isNaN(resolvedAt)) { return 'has an invalid resolvedUtc'; }
    }
    var resolved = c.resolved === true;
    return {
      id: c.id,
      number: c.number,
      x: clamp(c.x, 0, 1),
      y: clamp(c.y, 0, 1),
      author: author,
      text: c.text,
      createdUtc: new Date(created).toISOString(),
      updatedUtc: new Date(updated).toISOString(),
      resolved: resolved,
      resolvedUtc: resolved && resolvedAt !== null ? new Date(resolvedAt).toISOString() : null
    };
  }
  /* Duplicate ids: the newer updatedUtc wins. Duplicate numbers: later ones are renumbered after the max. */
  function normalizeList(list) {
    var byId = {};
    var order = [];
    list.forEach(function (c) {
      var prev = byId[c.id];
      if (!prev) { byId[c.id] = c; order.push(c.id); }
      else if (Date.parse(c.updatedUtc) > Date.parse(prev.updatedUtc)) { byId[c.id] = c; }
    });
    var out = order.map(function (id) { return byId[id]; });
    var used = {};
    var max = 0;
    out.forEach(function (c) { if (c.number > max) { max = c.number; } });
    out.forEach(function (c) {
      if (used[c.number]) { max += 1; c.number = max; }
      used[c.number] = true;
    });
    return out;
  }
  function parseCommentsFile(text) {
    if (typeof text !== 'string' || text.length > MAX_IMPORT_CHARS) { return { error: 'The file is too large.' }; }
    var obj;
    try { obj = JSON.parse(text); } catch (e) { return { error: 'The file isn\'t valid JSON.' }; }
    if (!obj || typeof obj !== 'object' || Array.isArray(obj)) { return { error: 'The file isn\'t a comments export.' }; }
    if (obj.schema !== 1) { return { error: 'Unsupported comments schema.' }; }
    if (!Array.isArray(obj.comments)) { return { error: 'The file has no comments list.' }; }
    if (obj.comments.length > MAX_COMMENTS) { return { error: 'Too many comments (the limit is 2,000).' }; }
    var list = [];
    for (var i = 0; i < obj.comments.length; i++) {
      var v = validateComment(obj.comments[i]);
      if (typeof v === 'string') { return { error: 'Comment ' + (i + 1) + ' ' + v + '.' }; }
      list.push(v);
    }
    return { comments: normalizeList(list) };
  }
  function validatePayload(p) {
    if (!p || typeof p !== 'object' || Array.isArray(p) || p.schema !== 1) { return null; }
    if (typeof p.svg !== 'string' || p.svg.length === 0) { return null; }
    var comments = [];
    if (Array.isArray(p.comments)) {
      p.comments.slice(0, MAX_COMMENTS).forEach(function (c) {
        var v = validateComment(c);
        if (typeof v !== 'string') { comments.push(v); }
      });
    }
    return {
      schema: 1,
      snapshotId: typeof p.snapshotId === 'string' ? p.snapshotId.slice(0, 64) : '',
      title: typeof p.title === 'string' && p.title.length ? p.title.slice(0, MAX_TITLE) : 'Review snapshot',
      createdUtc: typeof p.createdUtc === 'string' ? p.createdUtc.slice(0, 40) : '',
      appVersion: typeof p.appVersion === 'string' ? p.appVersion.slice(0, 20) : '',
      diagramType: typeof p.diagramType === 'string' ? p.diagramType.slice(0, 40) : null,
      theme: THEMES.indexOf(p.theme) >= 0 ? p.theme : 'system',
      note: typeof p.note === 'string' && p.note.length ? p.note.slice(0, MAX_NOTE) : null,
      svg: p.svg,
      source: typeof p.source === 'string' ? p.source : null,
      comments: normalizeList(comments)
    };
  }

  /* ---------- SVG re-check ---------- */
  function compact(v) { return String(v).replace(/[\s\u0000-\u001f]+/g, '').toLowerCase(); }
  function hasBadUrl(v) {
    var c = compact(v);
    if (c.indexOf('javascript:') >= 0 || c.indexOf('vbscript:') >= 0 || c.indexOf('expression(') >= 0) { return true; }
    var re = /url\(/g;
    var m;
    while ((m = re.exec(c)) !== null) {
      var rest = c.slice(m.index + 4).replace(/^['"]/, '');
      if (rest.charAt(0) !== '#') { return true; }
    }
    return false;
  }
  function cleanAttributes(node, inForeign) {
    var tag = node.localName.toLowerCase();
    Array.prototype.slice.call(node.attributes).forEach(function (attr) {
      var name = attr.name.toLowerCase();
      var local = (attr.localName || attr.name).toLowerCase();
      var value = attr.value;
      var drop = false;
      if (inForeign) {
        drop = !(name === 'class' || name === 'style' || name === 'xmlns');
      }
      if (local.indexOf('on') === 0) { drop = true; }
      if (local === 'href') {
        var okImage = tag === 'image' && /^data:image\/(png|jpeg|gif|webp);base64,/i.test(value);
        if (!(value.charAt(0) === '#' || okImage)) { drop = true; }
      } else if (!drop && hasBadUrl(value)) {
        drop = true;
      } else if (!drop && local !== 'xmlns' && name.indexOf('xmlns') !== 0 && compact(value).indexOf('data:') >= 0) {
        drop = true;
      }
      if (drop) { node.removeAttributeNode(attr); }
    });
  }
  function cleanStyleText(text) {
    return String(text)
      .replace(/@import[^;]*;?/gi, '')
      .replace(/url\(\s*(?!['"]?#)[^)]*\)/gi, 'none')
      .replace(/expression\(/gi, 'x(')
      .replace(/javascript:/gi, '');
  }
  function cleanTree(parent, inForeign) {
    Array.prototype.slice.call(parent.childNodes).forEach(function (child) {
      if (child.nodeType === 3) { return; }
      if (child.nodeType !== 1) { parent.removeChild(child); return; }
      var name = child.localName.toLowerCase();
      var ns = child.namespaceURI;
      if (inForeign) {
        if (ns !== XHTML_NS || !XHTML_OK[name]) { parent.removeChild(child); return; }
        cleanAttributes(child, true);
        cleanTree(child, true);
        return;
      }
      if (ns !== SVG_NS || SVG_DROP[name]) { parent.removeChild(child); return; }
      if (name === 'a') {
        cleanTree(child, false);
        while (child.firstChild) { parent.insertBefore(child.firstChild, child); }
        parent.removeChild(child);
        return;
      }
      cleanAttributes(child, false);
      if (name === 'style') { child.textContent = cleanStyleText(child.textContent); return; }
      cleanTree(child, name === 'foreignobject');
    });
  }
  function importSvg(svgText) {
    var parsed;
    try { parsed = new DOMParser().parseFromString(svgText, 'image/svg+xml'); } catch (e) { return null; }
    var root = parsed && parsed.documentElement;
    if (!root || root.localName !== 'svg' || root.namespaceURI !== SVG_NS) { return null; }
    if (parsed.getElementsByTagName('parsererror').length > 0) { return null; }
    cleanAttributes(root, false);
    cleanTree(root, false);
    return DOC.importNode(root, true);
  }
  function measureSvg(svg) {
    var vb = (svg.getAttribute('viewBox') || '').trim().split(/[\s,]+/).map(Number);
    var w = 0;
    var h = 0;
    if (vb.length === 4 && vb.every(isFinite) && vb[2] > 0 && vb[3] > 0) { w = vb[2]; h = vb[3]; }
    else {
      w = parseFloat(svg.getAttribute('width'));
      h = parseFloat(svg.getAttribute('height'));
      if (!(w > 0 && h > 0)) { w = 800; h = 600; }
      svg.setAttribute('viewBox', '0 0 ' + w + ' ' + h);
    }
    svg.setAttribute('width', String(w));
    svg.setAttribute('height', String(h));
    svg.style.maxWidth = 'none';
    svg.setAttribute('id', svg.getAttribute('id') || 'mdd-diagram-svg');
    svg.classList.add('mdd-diagram-svg');
    state.width = w;
    state.height = h;
  }

  /* ---------- boot ---------- */
  function start() {
    if (!app) { return; }
    var plain = DOC.getElementById('mdd-snapshot-data');
    var sealed = DOC.getElementById('mdd-snapshot-sealed');
    if (plain) {
      var payload = null;
      try { payload = validatePayload(JSON.parse(plain.textContent)); } catch (e) { payload = null; }
      if (!payload) { showFatal(MSG_DAMAGED); return; }
      renderViewer(payload);
    } else if (sealed) {
      showUnlock(sealed.textContent);
    } else {
      showFatal(MSG_DAMAGED);
    }
  }
  function showFatal(message) {
    clear(app);
    app.appendChild(el('p', { id: 'mdd-error', className: 'mdd-error', role: 'alert' }, message));
    app.hidden = false;
  }

  /* ---------- unlock (sealed snapshots) ---------- */
  function parseEnvelope(text) {
    var env;
    try { env = JSON.parse(text); } catch (e) { return null; }
    if (!env || typeof env !== 'object' || Array.isArray(env)) { return null; }
    if (env.v !== 1 || env.alg !== 'AES-GCM' || env.kdf !== 'PBKDF2-SHA256') { return null; }
    if (typeof env.iter !== 'number' || !Number.isInteger(env.iter) || env.iter < MIN_ITER || env.iter > MAX_ITER) { return null; }
    var salt = b64ToBytes(env.salt);
    var iv = b64ToBytes(env.iv);
    var ct = b64ToBytes(env.ct);
    if (!salt || salt.length !== 16 || !iv || iv.length !== 12 || !ct || ct.length < 16) { return null; }
    return { iter: env.iter, saltB64: env.salt, salt: salt, iv: iv, ct: ct };
  }
  function showUnlock(sealedText) {
    clear(app);
    var box = el('section', { id: 'mdd-unlock', className: 'mdd-unlock', 'aria-labelledby': 'mdd-unlock-heading' });
    box.appendChild(el('h1', { id: 'mdd-unlock-heading' }, 'Protected review snapshot'));
    box.appendChild(el('p', { className: 'mdd-unlock-hint' }, 'Enter the passphrase to view this diagram and its comments.'));
    var form = el('form', { id: 'mdd-unlock-form', className: 'mdd-unlock-form', novalidate: true });
    form.appendChild(el('label', { 'for': 'mdd-unlock-passphrase' }, 'Passphrase'));
    var input = el('input', { id: 'mdd-unlock-passphrase', type: 'password', autocomplete: 'off', spellcheck: 'false' });
    form.appendChild(input);
    var go = el('button', { id: 'mdd-unlock-button', type: 'submit', className: 'mdd-btn mdd-btn-primary' }, 'Unlock');
    form.appendChild(go);
    box.appendChild(form);
    var status = el('p', { id: 'mdd-unlock-status', className: 'mdd-unlock-status', 'aria-live': 'polite' });
    var error = el('p', { id: 'mdd-unlock-error', className: 'mdd-unlock-error', role: 'alert' });
    box.appendChild(status);
    box.appendChild(error);
    app.appendChild(box);
    app.hidden = false;

    function disable(message) {
      error.textContent = message;
      input.disabled = true;
      go.disabled = true;
    }
    var env = parseEnvelope(sealedText);
    if (!env) { disable(MSG_DAMAGED); return; }
    if (!(WIN.isSecureContext && WIN.crypto && WIN.crypto.subtle)) { disable(MSG_INSECURE); return; }
    input.focus();

    var busy = false;
    on(form, 'submit', function (ev) {
      ev.preventDefault();
      if (busy) { return; }
      var pass = input.value;
      if (!pass) { error.textContent = 'Enter the passphrase.'; return; }
      busy = true;
      go.disabled = true;
      error.textContent = '';
      status.textContent = 'Unlocking\u2026';
      var subtle = WIN.crypto.subtle;
      var derivedKey = null;
      subtle.importKey('raw', utf8(pass.normalize('NFC')), 'PBKDF2', false, ['deriveKey'])
        .then(function (base) {
          return subtle.deriveKey({ name: 'PBKDF2', salt: env.salt, iterations: env.iter, hash: 'SHA-256' },
            base, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
        })
        .then(function (key) {
          derivedKey = key;
          return subtle.decrypt({ name: 'AES-GCM', iv: env.iv, additionalData: utf8(AAD_TEXT), tagLength: 128 }, key, env.ct);
        })
        .then(function (plainBuf) {
          var payload = null;
          try {
            payload = validatePayload(JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(plainBuf)));
          } catch (e) { payload = null; }
          if (!payload) { throw new Error('damaged'); }
          state.sealed = { key: derivedKey, iter: env.iter, saltB64: env.saltB64 };
          input.value = '';
          renderViewer(payload);
        })
        .catch(function (e) {
          busy = false;
          go.disabled = false;
          status.textContent = '';
          error.textContent = e && e.message === 'damaged' ? MSG_DAMAGED : MSG_WRONG;
          input.select();
        });
    });
  }

  /* ---------- main viewer ---------- */
  function renderViewer(payload) {
    state.payload = payload;
    state.comments = payload.comments.slice();
    state.theme = payload.theme;
    clear(app);
    DOC.title = payload.title;

    var header = el('header', { id: 'mdd-header', className: 'mdd-header' });
    var titles = el('div', { className: 'mdd-titles' });
    titles.appendChild(el('h1', { id: 'mdd-title', className: 'mdd-title' }, payload.title));
    if (payload.note) { titles.appendChild(el('p', { id: 'mdd-note', className: 'mdd-note' }, payload.note)); }
    ui.counts = el('p', { id: 'mdd-counts', className: 'mdd-counts', 'aria-live': 'polite' });
    titles.appendChild(ui.counts);
    header.appendChild(titles);

    var bar = el('div', { id: 'mdd-toolbar', className: 'mdd-toolbar', role: 'toolbar', 'aria-label': 'Snapshot tools' });
    ui.fit = button('mdd-btn-fit', 'Fit', { title: 'Fit to screen (0)' });
    ui.reset = button('mdd-btn-reset', 'Reset', { title: 'Actual size' });
    ui.zoomOut = button('mdd-btn-zoom-out', '\u2212', { 'aria-label': 'Zoom out', title: 'Zoom out (-)' });
    ui.zoomIn = button('mdd-btn-zoom-in', '+', { 'aria-label': 'Zoom in', title: 'Zoom in (+)' });
    ui.themeBtn = button('mdd-btn-theme', '', { title: 'Switch theme' });
    ui.sourceBtn = payload.source !== null ? button('mdd-btn-source', 'Source', { 'aria-pressed': 'false', 'aria-controls': 'mdd-source-panel' }) : null;
    ui.commentBtn = button('mdd-btn-comment-mode', 'Add comment', { 'aria-pressed': 'false', title: 'Add comment (C)' });
    ui.panelBtn = button('mdd-btn-panel', 'Comments', { 'aria-pressed': 'true', 'aria-controls': 'mdd-panel' });
    ui.exportBtn = button('mdd-btn-export', 'Export comments JSON');
    ui.importBtn = button('mdd-btn-import', 'Import comments JSON');
    ui.saveBtn = button('mdd-btn-save-copy', 'Save copy with comments');
    ui.importFile = el('input', { id: 'mdd-import-file', type: 'file', accept: '.json,application/json', hidden: true, 'aria-hidden': 'true', tabindex: '-1' });
    [ui.fit, ui.reset, ui.zoomOut, ui.zoomIn, ui.themeBtn, ui.sourceBtn, ui.commentBtn, ui.panelBtn, ui.exportBtn, ui.importBtn, ui.saveBtn, ui.importFile]
      .forEach(function (b) { if (b) { bar.appendChild(b); } });
    header.appendChild(bar);
    app.appendChild(header);

    ui.status = el('p', { id: 'mdd-status', className: 'mdd-status', role: 'status', 'aria-live': 'polite' });
    app.appendChild(ui.status);

    var main = el('div', { id: 'mdd-main', className: 'mdd-main' });
    var column = el('div', { className: 'mdd-column' });
    ui.stage = el('div', { id: 'mdd-stage', className: 'mdd-stage', tabindex: '0', role: 'application',
      'aria-label': 'Diagram. Arrow keys pan, plus and minus zoom, 0 fits, C adds a comment.' });
    ui.viewport = el('div', { id: 'mdd-viewport', className: 'mdd-viewport' });
    ui.diagram = el('div', { id: 'mdd-diagram', className: 'mdd-diagram' });
    ui.viewport.appendChild(ui.diagram);
    ui.stage.appendChild(ui.viewport);
    ui.pins = el('div', { id: 'mdd-pins', className: 'mdd-pins' });
    ui.stage.appendChild(ui.pins);
    ui.editor = buildEditor();
    ui.stage.appendChild(ui.editor);
    column.appendChild(ui.stage);
    if (payload.source !== null) {
      ui.sourcePanel = el('section', { id: 'mdd-source-panel', className: 'mdd-source-panel', hidden: true, 'aria-label': 'Diagram source' });
      ui.sourcePanel.appendChild(el('pre', { id: 'mdd-source', className: 'mdd-source' }, payload.source));
      column.appendChild(ui.sourcePanel);
    }
    main.appendChild(column);
    ui.panel = buildPanel();
    main.appendChild(ui.panel);
    app.appendChild(main);
    app.hidden = false;

    var svg = importSvg(payload.svg);
    if (!svg) {
      ui.diagram.appendChild(el('p', { id: 'mdd-error', className: 'mdd-error', role: 'alert' }, MSG_DAMAGED));
    } else {
      ui.diagram.appendChild(svg);
      measureSvg(svg);
    }
    ui.viewport.style.width = state.width + 'px';
    ui.viewport.style.height = state.height + 'px';

    wireToolbar();
    wireStage();
    applyTheme();
    renderComments();
    fit();
    on(WIN, 'resize', function () { if (!state.userZoomed) { fit(); } else { positionPins(); } });
    on(DOC, 'keydown', onKey);
  }

  /* ---------- pan / zoom ---------- */
  function applyTransform() {
    ui.viewport.style.transform = 'translate(' + state.tx + 'px, ' + state.ty + 'px) scale(' + state.scale + ')';
    ui.viewport.setAttribute('data-scale', String(state.scale));
    positionPins();
    positionEditor();
  }
  function stageSize() {
    var r = ui.stage.getBoundingClientRect();
    return { w: r.width, h: r.height, left: r.left, top: r.top };
  }
  function fit() {
    var s = stageSize();
    var pad = 24;
    var scale = MATH.min((s.w - pad * 2) / state.width, (s.h - pad * 2) / state.height);
    if (!(scale > 0) || !isFinite(scale)) { scale = 1; }
    state.scale = clamp(scale, 0.05, 8);
    state.tx = (s.w - state.width * state.scale) / 2;
    state.ty = (s.h - state.height * state.scale) / 2;
    state.userZoomed = false;
    applyTransform();
  }
  function resetView() {
    var s = stageSize();
    state.scale = 1;
    state.tx = (s.w - state.width) / 2;
    state.ty = MATH.max(0, (s.h - state.height) / 2);
    state.userZoomed = true;
    applyTransform();
  }
  function zoomAt(factor, px, py) {
    var next = clamp(state.scale * factor, 0.05, 8);
    var k = next / state.scale;
    state.tx = px - (px - state.tx) * k;
    state.ty = py - (py - state.ty) * k;
    state.scale = next;
    state.userZoomed = true;
    applyTransform();
  }
  function zoomCenter(factor) {
    var s = stageSize();
    zoomAt(factor, s.w / 2, s.h / 2);
  }
  function panBy(dx, dy) {
    state.tx += dx;
    state.ty += dy;
    state.userZoomed = true;
    applyTransform();
  }
  /* Stage pixel -> normalized [0,1] viewBox coordinates (null when outside the diagram). */
  function toNormalized(px, py) {
    var x = (px - state.tx) / state.scale / state.width;
    var y = (py - state.ty) / state.scale / state.height;
    if (!(x >= 0 && x <= 1 && y >= 0 && y <= 1)) { return null; }
    return { x: x, y: y };
  }
  function toStage(nx, ny) {
    return { x: state.tx + nx * state.width * state.scale, y: state.ty + ny * state.height * state.scale };
  }

  function wireToolbar() {
    on(ui.fit, 'click', fit);
    on(ui.reset, 'click', resetView);
    on(ui.zoomIn, 'click', function () { zoomCenter(1.25); });
    on(ui.zoomOut, 'click', function () { zoomCenter(0.8); });
    on(ui.themeBtn, 'click', function () {
      state.theme = THEMES[(THEMES.indexOf(state.theme) + 1) % THEMES.length];
      applyTheme();
    });
    if (ui.sourceBtn) {
      on(ui.sourceBtn, 'click', function () {
        var show = ui.sourcePanel.hidden;
        ui.sourcePanel.hidden = !show;
        ui.sourceBtn.setAttribute('aria-pressed', show ? 'true' : 'false');
        if (!state.userZoomed) { fit(); } else { positionPins(); }
      });
    }
    on(ui.commentBtn, 'click', function () { setCommentMode(!state.commentMode); });
    on(ui.panelBtn, 'click', function () {
      var show = ui.panel.hidden;
      ui.panel.hidden = !show;
      ui.panelBtn.setAttribute('aria-pressed', show ? 'true' : 'false');
      if (!state.userZoomed) { fit(); } else { positionPins(); }
    });
    on(ui.exportBtn, 'click', exportComments);
    on(ui.importBtn, 'click', function () { ui.importFile.value = ''; ui.importFile.click(); });
    on(ui.importFile, 'change', function () {
      var file = ui.importFile.files && ui.importFile.files[0];
      if (!file) { return; }
      if (file.size > MAX_IMPORT_CHARS) { setStatus('That file isn\'t a valid comments export: The file is too large.'); return; }
      file.text().then(importCommentsText, function () { setStatus('The file couldn\'t be read.'); });
    });
    on(ui.saveBtn, 'click', saveCopy);
  }
  function applyTheme() {
    DOC.documentElement.setAttribute('data-theme', state.theme);
    ui.themeBtn.textContent = 'Theme: ' + THEME_LABELS[state.theme];
  }
  function setCommentMode(onMode) {
    state.commentMode = onMode;
    ui.commentBtn.setAttribute('aria-pressed', onMode ? 'true' : 'false');
    ui.stage.classList.toggle('mdd-comment-mode', onMode);
    setStatus(onMode ? 'Click the diagram to place a comment. Esc cancels.' : '');
  }

  function wireStage() {
    on(ui.stage, 'wheel', function (ev) {
      ev.preventDefault();
      var s = stageSize();
      if (ev.shiftKey) { panBy(-(ev.deltaX || ev.deltaY), 0); return; }
      zoomAt(MATH.exp(-ev.deltaY * 0.0015), ev.clientX - s.left, ev.clientY - s.top);
    }, { passive: false });
    on(ui.stage, 'pointerdown', function (ev) {
      if (ev.button !== 0 || isInside(ev.target, ui.editor) || isPin(ev.target)) { return; }
      state.drag = { id: ev.pointerId, x: ev.clientX, y: ev.clientY, tx: state.tx, ty: state.ty, moved: false };
      try { ui.stage.setPointerCapture(ev.pointerId); } catch (e) { /* ignore */ }
    });
    on(ui.stage, 'pointermove', function (ev) {
      var d = state.drag;
      if (!d || d.id !== ev.pointerId) { return; }
      var dx = ev.clientX - d.x;
      var dy = ev.clientY - d.y;
      if (!d.moved && MATH.abs(dx) + MATH.abs(dy) > 4) { d.moved = true; ui.stage.classList.add('mdd-panning'); }
      if (d.moved) {
        state.tx = d.tx + dx;
        state.ty = d.ty + dy;
        state.userZoomed = true;
        applyTransform();
      }
    });
    function endDrag(ev, cancelled) {
      var d = state.drag;
      if (!d || d.id !== ev.pointerId) { return; }
      state.drag = null;
      ui.stage.classList.remove('mdd-panning');
      if (!cancelled && !d.moved && state.commentMode) {
        var s = stageSize();
        var p = toNormalized(ev.clientX - s.left, ev.clientY - s.top);
        if (p) { openEditor(null, p); }
      }
    }
    on(ui.stage, 'pointerup', function (ev) { endDrag(ev, false); });
    on(ui.stage, 'pointercancel', function (ev) { endDrag(ev, true); });
  }
  function isInside(node, container) { return !!(container && node && container.contains(node)); }
  function isPin(node) { return !!(node && node.closest && node.closest('.mdd-pin')); }
  function isTyping(target) {
    if (!target) { return false; }
    var tag = (target.tagName || '').toLowerCase();
    return tag === 'input' || tag === 'textarea' || tag === 'select' || target.isContentEditable;
  }
  function onKey(ev) {
    if (ev.key === 'Escape') {
      if (state.editing) { closeEditor(); ev.preventDefault(); return; }
      if (state.commentMode) { setCommentMode(false); ev.preventDefault(); }
      return;
    }
    if (isTyping(ev.target) || ev.ctrlKey || ev.metaKey || ev.altKey) { return; }
    var step = 40;
    switch (ev.key) {
      case 'ArrowLeft': panBy(step, 0); break;
      case 'ArrowRight': panBy(-step, 0); break;
      case 'ArrowUp': panBy(0, step); break;
      case 'ArrowDown': panBy(0, -step); break;
      case '+': case '=': zoomCenter(1.25); break;
      case '-': case '_': zoomCenter(0.8); break;
      case '0': fit(); break;
      case 'c': case 'C': setCommentMode(!state.commentMode); break;
      default: return;
    }
    ev.preventDefault();
  }

  /* ---------- comments: pins ---------- */
  function sortedComments() {
    return state.comments.slice().sort(function (a, b) { return a.number - b.number; });
  }
  function maxNumber() {
    var m = 0;
    state.comments.forEach(function (c) { if (c.number > m) { m = c.number; } });
    return m;
  }
  function findComment(id) {
    for (var i = 0; i < state.comments.length; i++) { if (state.comments[i].id === id) { return state.comments[i]; } }
    return null;
  }
  function displayAuthor(c) { return c.author && c.author.trim() ? c.author : 'Anonymous'; }
  function pinLabel(c) {
    var text = c.text.length > 80 ? c.text.slice(0, 80) + '\u2026' : c.text;
    return 'Comment ' + c.number + ' by ' + displayAuthor(c) + (c.resolved ? ' (resolved)' : '') + ': ' + text;
  }
  function renderPins() {
    clear(ui.pins);
    sortedComments().forEach(function (c) {
      var pin = el('button', {
        type: 'button',
        className: 'mdd-pin' + (c.resolved ? ' mdd-pin-resolved' : ''),
        'data-comment-id': c.id,
        'data-number': c.number,
        'aria-label': pinLabel(c),
        title: pinLabel(c)
      }, c.number);
      on(pin, 'click', function (ev) { ev.stopPropagation(); openEditor(c.id, null); });
      ui.pins.appendChild(pin);
    });
    positionPins();
  }
  function positionPins() {
    if (!ui.pins) { return; }
    Array.prototype.forEach.call(ui.pins.children, function (pin) {
      var c = findComment(pin.getAttribute('data-comment-id'));
      if (!c) { return; }
      var p = toStage(c.x, c.y);
      pin.style.left = p.x + 'px';
      pin.style.top = p.y + 'px';
    });
  }
  function flashPin(id) {
    var pin = ui.pins.querySelector('.mdd-pin[data-comment-id="' + id + '"]');
    if (!pin) { return; }
    pin.classList.remove('mdd-pin-flash');
    void pin.offsetWidth;
    pin.classList.add('mdd-pin-flash');
    WIN.setTimeout(function () { pin.classList.remove('mdd-pin-flash'); }, 1200);
  }
  function panToComment(c) {
    var s = stageSize();
    state.tx = s.w / 2 - c.x * state.width * state.scale;
    state.ty = s.h / 2 - c.y * state.height * state.scale;
    state.userZoomed = true;
    applyTransform();
    flashPin(c.id);
  }

  /* ---------- comments: inline editor ---------- */
  function buildEditor() {
    var box = el('div', { id: 'mdd-editor', className: 'mdd-editor', hidden: true, role: 'dialog', 'aria-labelledby': 'mdd-editor-heading' });
    box.appendChild(el('h2', { id: 'mdd-editor-heading', className: 'mdd-editor-heading' }, 'New comment'));
    box.appendChild(el('label', { 'for': 'mdd-editor-author' }, 'Author'));
    ui.editorAuthor = el('input', { id: 'mdd-editor-author', type: 'text', maxlength: String(MAX_AUTHOR), autocomplete: 'off' });
    box.appendChild(ui.editorAuthor);
    box.appendChild(el('label', { 'for': 'mdd-editor-text' }, 'Comment'));
    ui.editorText = el('textarea', { id: 'mdd-editor-text', rows: '4', maxlength: String(MAX_TEXT) });
    box.appendChild(ui.editorText);
    ui.editorError = el('p', { id: 'mdd-editor-error', className: 'mdd-editor-error', role: 'alert' });
    box.appendChild(ui.editorError);
    var actions = el('div', { className: 'mdd-editor-actions' });
    ui.editorSave = button('mdd-editor-save', 'Save', { className: 'mdd-btn mdd-btn-primary' });
    ui.editorCancel = button('mdd-editor-cancel', 'Cancel');
    actions.appendChild(ui.editorSave);
    actions.appendChild(ui.editorCancel);
    box.appendChild(actions);
    on(ui.editorSave, 'click', saveEditor);
    on(ui.editorCancel, 'click', closeEditor);
    on(ui.editorText, 'keydown', function (ev) {
      if (ev.key === 'Enter' && (ev.ctrlKey || ev.metaKey)) { ev.preventDefault(); saveEditor(); }
    });
    on(box, 'pointerdown', function (ev) { ev.stopPropagation(); });
    on(box, 'wheel', function (ev) { ev.stopPropagation(); });
    return box;
  }
  function openEditor(id, point) {
    var c = id ? findComment(id) : null;
    state.editing = c ? { id: c.id, x: c.x, y: c.y } : { id: null, x: point.x, y: point.y };
    ui.editor.querySelector('#mdd-editor-heading').textContent = c ? 'Edit comment ' + c.number : 'New comment';
    ui.editorAuthor.value = c ? c.author : state.author;
    ui.editorText.value = c ? c.text : '';
    ui.editorError.textContent = '';
    ui.editor.hidden = false;
    positionEditor();
    (ui.editorAuthor.value ? ui.editorText : ui.editorAuthor).focus();
  }
  function positionEditor() {
    if (!state.editing || !ui.editor || ui.editor.hidden) { return; }
    var s = stageSize();
    var p = toStage(state.editing.x, state.editing.y);
    var w = ui.editor.offsetWidth || 280;
    var h = ui.editor.offsetHeight || 220;
    ui.editor.style.left = clamp(p.x + 16, 8, MATH.max(8, s.w - w - 8)) + 'px';
    ui.editor.style.top = clamp(p.y + 16, 8, MATH.max(8, s.h - h - 8)) + 'px';
  }
  function closeEditor() {
    state.editing = null;
    ui.editor.hidden = true;
    ui.stage.focus();
  }
  function saveEditor() {
    var e = state.editing;
    if (!e) { return; }
    var author = ui.editorAuthor.value.trim().slice(0, MAX_AUTHOR);
    var text = ui.editorText.value;
    if (!text.trim()) { ui.editorError.textContent = 'Write a comment first.'; return; }
    if (text.length > MAX_TEXT) { ui.editorError.textContent = 'Comments can be up to 4,000 characters.'; return; }
    var now = new Date().toISOString();
    state.author = author;
    var c = e.id ? findComment(e.id) : null;
    if (c) {
      c.author = author;
      c.text = text;
      c.updatedUtc = now;
    } else {
      if (state.comments.length >= MAX_COMMENTS) { ui.editorError.textContent = 'This snapshot already has 2,000 comments.'; return; }
      c = { id: randomId(), number: maxNumber() + 1, x: e.x, y: e.y, author: author, text: text,
        createdUtc: now, updatedUtc: now, resolved: false, resolvedUtc: null };
      state.comments.push(c);
    }
    closeEditor();
    renderComments();
    setStatus('Comment ' + c.number + ' saved.');
  }

  /* ---------- comments: side panel ---------- */
  function buildPanel() {
    var panel = el('aside', { id: 'mdd-panel', className: 'mdd-panel', 'aria-label': 'Comments' });
    panel.appendChild(el('h2', { className: 'mdd-panel-heading' }, 'Comments'));
    var filters = el('div', { id: 'mdd-filters', className: 'mdd-filters', role: 'group', 'aria-label': 'Filter comments' });
    ui.filterButtons = {};
    [['open', 'Open'], ['resolved', 'Resolved'], ['all', 'All']].forEach(function (f) {
      var b = button('mdd-filter-' + f[0], f[1], { className: 'mdd-btn mdd-filter', 'data-filter': f[0], 'aria-pressed': 'false' });
      on(b, 'click', function () { state.filter = f[0]; renderList(); });
      ui.filterButtons[f[0]] = b;
      filters.appendChild(b);
    });
    panel.appendChild(filters);
    ui.list = el('ol', { id: 'mdd-comment-list', className: 'mdd-comment-list' });
    panel.appendChild(ui.list);
    ui.empty = el('p', { id: 'mdd-panel-empty', className: 'mdd-panel-empty' });
    panel.appendChild(ui.empty);
    var tools = el('div', { className: 'mdd-panel-tools' });
    ui.deleteAll = button('mdd-btn-delete-all', 'Delete all', { className: 'mdd-btn mdd-btn-danger' });
    ui.deleteAllConfirm = button('mdd-btn-delete-all-confirm', 'Confirm delete all', { className: 'mdd-btn mdd-btn-danger', hidden: true });
    tools.appendChild(ui.deleteAll);
    tools.appendChild(ui.deleteAllConfirm);
    panel.appendChild(tools);
    on(ui.deleteAll, 'click', function () {
      if (!state.comments.length) { return; }
      ui.deleteAll.hidden = true;
      ui.deleteAllConfirm.hidden = false;
      ui.deleteAllConfirm.focus();
      setStatus('Select "Confirm delete all" to remove every comment.');
    });
    on(ui.deleteAllConfirm, 'click', function () {
      state.comments = [];
      ui.deleteAllConfirm.hidden = true;
      ui.deleteAll.hidden = false;
      renderComments();
      setStatus('All comments deleted.');
    });
    return panel;
  }
  function relativeTime(iso) {
    var t = Date.parse(iso);
    if (isNaN(t)) { return ''; }
    var diff = (Date.now() - t) / 1000;
    if (diff < 60) { return 'just now'; }
    if (diff < 3600) { return MATH.floor(diff / 60) + ' min ago'; }
    if (diff < 86400) { return MATH.floor(diff / 3600) + ' h ago'; }
    if (diff < 86400 * 30) { return MATH.floor(diff / 86400) + ' d ago'; }
    return new Date(t).toLocaleDateString();
  }
  function renderList() {
    clear(ui.list);
    Object.keys(ui.filterButtons).forEach(function (k) {
      ui.filterButtons[k].setAttribute('aria-pressed', k === state.filter ? 'true' : 'false');
    });
    var items = sortedComments().filter(function (c) {
      return state.filter === 'all' || (state.filter === 'open' ? !c.resolved : c.resolved);
    });
    items.forEach(function (c) { ui.list.appendChild(buildItem(c)); });
    ui.empty.textContent = items.length ? '' : (state.filter === 'resolved' ? 'No resolved comments.' :
      state.filter === 'open' ? 'No open comments.' : 'No comments yet. Select "Add comment" and click the diagram.');
    ui.empty.hidden = items.length > 0;
    ui.deleteAll.disabled = state.comments.length === 0;
  }
  function buildItem(c) {
    var li = el('li', { className: 'mdd-comment-item' + (c.resolved ? ' mdd-comment-resolved' : ''), 'data-comment-id': c.id });
    var head = el('div', { className: 'mdd-comment-head' });
    head.appendChild(el('span', { className: 'mdd-comment-number' }, '#' + c.number));
    head.appendChild(el('span', { className: 'mdd-comment-author' }, displayAuthor(c)));
    head.appendChild(el('time', { className: 'mdd-comment-time', datetime: c.updatedUtc, title: c.updatedUtc }, relativeTime(c.updatedUtc)));
    li.appendChild(head);
    var text = el('button', { type: 'button', className: 'mdd-comment-text', 'aria-label': 'Show comment ' + c.number + ' on the diagram' });
    text.textContent = c.text;
    on(text, 'click', function () { panToComment(c); });
    li.appendChild(text);
    var actions = el('div', { className: 'mdd-comment-actions' });
    var resolve = el('button', { type: 'button', className: 'mdd-btn mdd-comment-resolve' }, c.resolved ? 'Reopen' : 'Resolve');
    on(resolve, 'click', function () {
      c.resolved = !c.resolved;
      c.resolvedUtc = c.resolved ? new Date().toISOString() : null;
      c.updatedUtc = new Date().toISOString();
      renderComments();
      setStatus('Comment ' + c.number + (c.resolved ? ' resolved.' : ' reopened.'));
    });
    var del = el('button', { type: 'button', className: 'mdd-btn mdd-btn-danger mdd-comment-delete' }, 'Delete');
    var confirmBtn = el('button', { type: 'button', className: 'mdd-btn mdd-btn-danger mdd-comment-delete-confirm', hidden: true }, 'Confirm delete');
    var keep = el('button', { type: 'button', className: 'mdd-btn mdd-comment-delete-cancel', hidden: true }, 'Keep');
    on(del, 'click', function () { del.hidden = true; resolve.hidden = true; confirmBtn.hidden = false; keep.hidden = false; confirmBtn.focus(); });
    on(keep, 'click', function () { del.hidden = false; resolve.hidden = false; confirmBtn.hidden = true; keep.hidden = true; del.focus(); });
    on(confirmBtn, 'click', function () {
      state.comments = state.comments.filter(function (x) { return x.id !== c.id; });
      if (state.editing && state.editing.id === c.id) { closeEditor(); }
      renderComments();
      setStatus('Comment ' + c.number + ' deleted.');
    });
    [resolve, del, confirmBtn, keep].forEach(function (b) { actions.appendChild(b); });
    li.appendChild(actions);
    return li;
  }
  function renderComments() {
    var open = 0;
    var resolved = 0;
    state.comments.forEach(function (c) { if (c.resolved) { resolved++; } else { open++; } });
    ui.counts.textContent = open + ' open \u00b7 ' + resolved + ' resolved';
    renderPins();
    renderList();
  }

  /* ---------- export / import / save copy ---------- */
  function commentsForExport() {
    return sortedComments().map(function (c) {
      return { id: c.id, number: c.number, x: c.x, y: c.y, author: c.author, text: c.text,
        createdUtc: c.createdUtc, updatedUtc: c.updatedUtc, resolved: c.resolved, resolvedUtc: c.resolvedUtc };
    });
  }
  function exportComments() {
    var p = state.payload;
    var doc = { schema: 1, snapshotId: p.snapshotId, title: p.title, comments: commentsForExport() };
    download(safeFileStem(p.title) + '-comments.json', 'application/json', JSON.stringify(doc, null, 2));
    setStatus('Exported ' + doc.comments.length + ' comments.');
  }
  function importCommentsText(text) {
    var result = parseCommentsFile(text);
    if (result.error) { setStatus('That file isn\'t a valid comments export: ' + result.error); return; }
    var byId = {};
    state.comments.forEach(function (c) { byId[c.id] = c; });
    var fresh = result.comments.filter(function (c) { return !byId[c.id]; });
    if (state.comments.length + fresh.length > MAX_COMMENTS) { setStatus('Importing would exceed 2,000 comments.'); return; }
    var updated = 0;
    result.comments.forEach(function (c) {
      var ex = byId[c.id];
      if (ex && Date.parse(c.updatedUtc) > Date.parse(ex.updatedUtc)) {
        ['x', 'y', 'author', 'text', 'createdUtc', 'updatedUtc', 'resolved', 'resolvedUtc'].forEach(function (k) { ex[k] = c[k]; });
        updated++;
      }
    });
    fresh.sort(function (a, b) { return a.number - b.number; });
    var next = maxNumber() + 1;
    fresh.forEach(function (c) { c.number = next++; state.comments.push(c); });
    renderComments();
    setStatus('Imported ' + fresh.length + ' new and ' + updated + ' updated comments.');
  }
  function buildDocument(dataId, dataText) {
    return '<!DOCTYPE html>\n' +
      '<html lang="en" data-theme="' + escapeAttr(ORIG_THEME) + '">\n' +
      '<head>\n' +
      '<meta charset="utf-8">\n' +
      '<meta name="viewport" content="width=device-width, initial-scale=1">\n' +
      '<meta http-equiv="Content-Security-Policy" content="' + escapeAttr(CSP_TEXT) + '">\n' +
      '<meta name="generator" content="' + escapeAttr(GENERATOR) + '">\n' +
      '<meta name="referrer" content="no-referrer">\n' +
      '<' + 'title>' + escapeHtml(ORIG_TITLE) + '<' + '/title>\n' +
      '<style>' + CSS_TEXT + '</style>\n' +
      '</head>\n' +
      '<body>\n' +
      '<noscript>This review snapshot needs JavaScript.</noscript>\n' +
      '<div id="mdd-app" hidden></div>\n' +
      '<' + 'script type="application/json" id="' + dataId + '">' + dataText + '<' + '/script>\n' +
      '<' + 'script>' + SCRIPT_TEXT + '<' + '/script>\n' +
      '</body>\n' +
      '</html>\n';
  }
  function saveCopy() {
    var p = state.payload;
    var payload = {
      schema: 1, snapshotId: p.snapshotId, title: p.title, createdUtc: p.createdUtc, appVersion: p.appVersion,
      diagramType: p.diagramType, theme: p.theme, note: p.note, svg: p.svg, source: p.source, comments: commentsForExport()
    };
    var name = safeFileStem(p.title) + '-commented.html';
    var json = safeJson(payload);
    if (!state.sealed) {
      download(name, 'text/html', buildDocument('mdd-snapshot-data', json));
      setStatus('Saved a copy with ' + payload.comments.length + ' comments.');
      return;
    }
    var sealed = state.sealed;
    var iv = new Uint8Array(12);
    WIN.crypto.getRandomValues(iv);
    WIN.crypto.subtle.encrypt({ name: 'AES-GCM', iv: iv, additionalData: utf8(AAD_TEXT), tagLength: 128 }, sealed.key, utf8(json))
      .then(function (buf) {
        var env = { v: 1, alg: 'AES-GCM', kdf: 'PBKDF2-SHA256', iter: sealed.iter, salt: sealed.saltB64,
          iv: bytesToB64(iv), ct: bytesToB64(new Uint8Array(buf)) };
        download(name, 'text/html', buildDocument('mdd-snapshot-sealed', safeJson(env)));
        setStatus('Saved a protected copy with ' + payload.comments.length + ' comments.');
      }, function () { setStatus('The copy couldn\'t be encrypted.'); });
  }

  if (DOC.readyState === 'loading') { on(DOC, 'DOMContentLoaded', start); } else { start(); }
})();
""""; // end of RawViewerScript

        private const string RawViewerCss = """"
:root {
  color-scheme: light;
  --mdd-bg: #f6f7f9;
  --mdd-surface: #ffffff;
  --mdd-surface-2: #eef0f3;
  --mdd-text: #1b1f24;
  --mdd-muted: #5b6470;
  --mdd-border: #d3d8de;
  --mdd-accent: #0b63c5;
  --mdd-accent-text: #ffffff;
  --mdd-danger: #b3261e;
  --mdd-stage: #e9ecf0;
  --mdd-paper: #ffffff;
  --mdd-pin: #d9480f;
  --mdd-pin-resolved: #6b7280;
  --mdd-focus: #0b63c5;
}
:root[data-theme="dark"] {
  color-scheme: dark;
  --mdd-bg: #15181c;
  --mdd-surface: #1e2227;
  --mdd-surface-2: #272c33;
  --mdd-text: #e7eaee;
  --mdd-muted: #a3acb8;
  --mdd-border: #3a414b;
  --mdd-accent: #5aa2f0;
  --mdd-accent-text: #0b1420;
  --mdd-danger: #f2837b;
  --mdd-stage: #0f1215;
  --mdd-paper: #f4f5f7;
  --mdd-pin: #ff8a4c;
  --mdd-pin-resolved: #9aa3ae;
  --mdd-focus: #8cc2ff;
}
@media (prefers-color-scheme: dark) {
  :root[data-theme="system"] {
    color-scheme: dark;
    --mdd-bg: #15181c;
    --mdd-surface: #1e2227;
    --mdd-surface-2: #272c33;
    --mdd-text: #e7eaee;
    --mdd-muted: #a3acb8;
    --mdd-border: #3a414b;
    --mdd-accent: #5aa2f0;
    --mdd-accent-text: #0b1420;
    --mdd-danger: #f2837b;
    --mdd-stage: #0f1215;
    --mdd-paper: #f4f5f7;
    --mdd-pin: #ff8a4c;
    --mdd-pin-resolved: #9aa3ae;
    --mdd-focus: #8cc2ff;
  }
}
* { box-sizing: border-box; }
[hidden] { display: none !important; }
html, body { height: 100%; margin: 0; }
body {
  background: var(--mdd-bg);
  color: var(--mdd-text);
  font: 14px/1.45 "Segoe UI", system-ui, -apple-system, sans-serif;
}
noscript { display: block; padding: 24px; }
#mdd-app { display: flex; flex-direction: column; height: 100vh; }
.mdd-btn {
  font: inherit;
  color: var(--mdd-text);
  background: var(--mdd-surface-2);
  border: 1px solid var(--mdd-border);
  border-radius: 6px;
  padding: 4px 10px;
  cursor: pointer;
}
.mdd-btn:hover { border-color: var(--mdd-accent); }
.mdd-btn[aria-pressed="true"], .mdd-btn-primary { background: var(--mdd-accent); color: var(--mdd-accent-text); border-color: var(--mdd-accent); }
.mdd-btn-danger { color: var(--mdd-danger); }
.mdd-btn:disabled { opacity: 0.5; cursor: default; }
button:focus-visible, input:focus-visible, textarea:focus-visible, .mdd-stage:focus-visible {
  outline: 2px solid var(--mdd-focus);
  outline-offset: 2px;
}
.mdd-header {
  display: flex;
  flex-wrap: wrap;
  align-items: flex-start;
  justify-content: space-between;
  gap: 8px 16px;
  padding: 10px 16px;
  background: var(--mdd-surface);
  border-bottom: 1px solid var(--mdd-border);
}
.mdd-title { margin: 0; font-size: 18px; font-weight: 600; overflow-wrap: anywhere; }
.mdd-note { margin: 2px 0 0; color: var(--mdd-text); white-space: pre-wrap; overflow-wrap: anywhere; max-width: 70ch; }
.mdd-counts { margin: 2px 0 0; color: var(--mdd-muted); font-size: 12px; }
.mdd-toolbar { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.mdd-status { margin: 0; padding: 0 16px; min-height: 20px; font-size: 12px; color: var(--mdd-muted); background: var(--mdd-surface); }
.mdd-main { flex: 1; display: flex; min-height: 0; }
.mdd-column { flex: 1; display: flex; flex-direction: column; min-width: 0; }
.mdd-stage {
  position: relative;
  flex: 1;
  overflow: hidden;
  background: var(--mdd-stage);
  touch-action: none;
  cursor: grab;
  min-height: 200px;
}
.mdd-stage.mdd-panning { cursor: grabbing; }
.mdd-stage.mdd-comment-mode { cursor: crosshair; }
.mdd-viewport { position: absolute; left: 0; top: 0; transform-origin: 0 0; }
.mdd-diagram { width: 100%; height: 100%; background: var(--mdd-paper); border-radius: 4px; box-shadow: 0 1px 4px rgba(0, 0, 0, 0.2); }
.mdd-diagram > svg { display: block; }
.mdd-pins { position: absolute; left: 0; top: 0; width: 0; height: 0; }
.mdd-pin {
  position: absolute;
  transform: translate(-50%, -50%);
  min-width: 26px;
  height: 26px;
  padding: 0 6px;
  border-radius: 13px;
  border: 2px solid var(--mdd-surface);
  background: var(--mdd-pin);
  color: #ffffff;
  font: 600 12px/22px "Segoe UI", system-ui, sans-serif;
  cursor: pointer;
  box-shadow: 0 1px 3px rgba(0, 0, 0, 0.35);
}
.mdd-pin-resolved { background: var(--mdd-pin-resolved); opacity: 0.8; }
.mdd-pin-flash { animation: mdd-flash 0.4s ease-in-out 3; }
@keyframes mdd-flash { 50% { transform: translate(-50%, -50%) scale(1.35); } }
@media (prefers-reduced-motion: reduce) { .mdd-pin-flash { animation: none; outline: 3px solid var(--mdd-focus); } }
.mdd-editor {
  position: absolute;
  width: 280px;
  padding: 10px;
  background: var(--mdd-surface);
  border: 1px solid var(--mdd-border);
  border-radius: 8px;
  box-shadow: 0 4px 16px rgba(0, 0, 0, 0.25);
  cursor: default;
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.mdd-editor-heading { margin: 0 0 4px; font-size: 14px; }
.mdd-editor input, .mdd-editor textarea, .mdd-unlock input {
  font: inherit;
  color: var(--mdd-text);
  background: var(--mdd-bg);
  border: 1px solid var(--mdd-border);
  border-radius: 4px;
  padding: 4px 6px;
  width: 100%;
}
.mdd-editor textarea { resize: vertical; min-height: 72px; }
.mdd-editor-error, .mdd-unlock-error, .mdd-error { color: var(--mdd-danger); margin: 0; min-height: 1em; }
.mdd-editor-actions { display: flex; gap: 6px; justify-content: flex-end; }
.mdd-panel {
  width: 320px;
  max-width: 45vw;
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 10px 12px;
  background: var(--mdd-surface);
  border-left: 1px solid var(--mdd-border);
  overflow-y: auto;
}
.mdd-panel-heading { margin: 0; font-size: 15px; }
.mdd-filters { display: flex; gap: 4px; }
.mdd-comment-list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
.mdd-comment-item { border: 1px solid var(--mdd-border); border-radius: 6px; padding: 8px; background: var(--mdd-bg); }
.mdd-comment-resolved { opacity: 0.75; }
.mdd-comment-head { display: flex; gap: 8px; align-items: baseline; font-size: 12px; }
.mdd-comment-number { font-weight: 600; color: var(--mdd-pin); }
.mdd-comment-author { font-weight: 600; }
.mdd-comment-time { color: var(--mdd-muted); margin-left: auto; }
.mdd-comment-text {
  display: block;
  width: 100%;
  margin: 4px 0;
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--mdd-text);
  font: inherit;
  text-align: left;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  cursor: pointer;
}
.mdd-comment-actions { display: flex; gap: 6px; }
.mdd-panel-empty { color: var(--mdd-muted); margin: 0; }
.mdd-panel-tools { margin-top: auto; }
.mdd-source-panel { max-height: 40%; overflow: auto; border-top: 1px solid var(--mdd-border); background: var(--mdd-surface); }
.mdd-source { margin: 0; padding: 10px 16px; font: 12px/1.5 Consolas, "Cascadia Mono", ui-monospace, monospace; white-space: pre; }
.mdd-unlock {
  margin: 12vh auto 0;
  width: min(420px, 92vw);
  padding: 24px;
  background: var(--mdd-surface);
  border: 1px solid var(--mdd-border);
  border-radius: 10px;
}
.mdd-unlock h1 { margin: 0 0 8px; font-size: 18px; }
.mdd-unlock-form { display: flex; flex-direction: column; gap: 8px; margin-top: 12px; }
.mdd-unlock-status { color: var(--mdd-muted); margin: 8px 0 0; min-height: 1em; }
.mdd-error { padding: 24px; }
@media (max-width: 720px) {
  .mdd-main { flex-direction: column; }
  .mdd-panel { width: auto; max-width: none; max-height: 40%; border-left: 0; border-top: 1px solid var(--mdd-border); }
}
""""; // end of RawViewerCss
    }
}
