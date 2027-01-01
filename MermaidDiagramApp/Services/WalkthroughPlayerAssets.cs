namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The inline player of the standalone walkthrough HTML (spec §5.6): reads the steps from
    /// <c>#mdd-walkthrough-data</c>, toggles the visibility of the sanitized SVG's <c>data-ast</c> elements,
    /// spotlights the focus (CSS transform, 350 ms, instant with reduced motion), shows captions, a counter,
    /// a progress bar and a notes drawer, and routes with <c>#/n</c>. Keys as in Walkthrough mode
    /// (→ ↓ PgDn Space Enter next; ← ↑ PgUp Shift+Space Backspace previous; Home/End; N notes; F fit;
    /// Esc closes the notes / fits). No network, no <c>innerHTML</c>, no <c>eval</c>. Its SHA-256 is
    /// pinned by the page CSP, so any byte change here changes the hash (computed at runtime).
    /// </summary>
    public static class WalkthroughPlayerAssets
    {
        /// <summary>Maximum size of <see cref="Script"/> in UTF-8 bytes (pinned by a test).</summary>
        public const int MaxScriptBytes = 8 * 1024;

        public const string Script = """
(function(){'use strict';
var d=document,M=window.Math,data={};
try{data=JSON.parse(d.getElementById('mdd-walkthrough-data').textContent||'{}')||{};}catch(e){data={};}
var steps=Array.isArray(data.steps)?data.steps:[];
var vp=d.getElementById('wt-viewport'),stage=d.getElementById('wt-stage');
var svg=stage?stage.querySelector('svg'):null;
var cap=d.getElementById('wt-caption'),cnt=d.getElementById('wt-counter');
var prog=d.getElementById('wt-progress'),bar=d.getElementById('wt-progress-bar'),notes=d.getElementById('wt-notes');
var idx=0,fit=false;
var reduce=!!(window.matchMedia&&window.matchMedia('(prefers-reduced-motion: reduce)').matches);
var els=svg?Array.prototype.slice.call(svg.querySelectorAll('[data-ast]')):[];
var map={},msgs=[],EDGE=/^e:(.+?)>(.+?)(?:#(\d+))?$/;
els.forEach(function(el){
var a=el.getAttribute('data-ast')||'',m=EDGE.exec(a),k=m?'e:'+m[1]+'>'+m[2]+'#'+(m[3]||'1'):a;
if(a.indexOf('m:')===0&&el.tagName.toLowerCase()==='g'&&!(el.parentElement&&el.parentElement.closest('[data-ast^="m:"]')))msgs.push(el);
(map[k]=map[k]||[]).push(el);});
function isAll(t){return t&&t.kind==='all';}
function res(t){
if(!t)return [];var id=String(t.id);
switch(t.kind){
case 'node':return map['n:'+id]||[];
case 'cluster':return map['s:'+id]||[];
case 'participant':return map['p:'+id]||[];
case 'edge':return map['e:'+t.from+'>'+t.to+'#'+(t.occurrence||1)]||[];
case 'message':var n=(t.occurrence|0)-1;return n>=0&&n<msgs.length?[msgs[n]]:[];
default:return [];}}
function clamp(i){return M.max(0,M.min(steps.length-1,i|0));}
function fromHash(){var m=/^#\/(\d+)$/.exec(location.hash||'');return m?parseInt(m[1],10)-1:0;}
function box(list){var r=null;list.forEach(function(e){var b=e.getBoundingClientRect();if(!b.width&&!b.height)return;
r=r?{l:M.min(r.l,b.left),t:M.min(r.t,b.top),r:M.max(r.r,b.right),b:M.max(r.b,b.bottom)}:{l:b.left,t:b.top,r:b.right,b:b.bottom};});return r;}
function spot(s,fo){
if(!stage||!vp)return;
stage.style.transition='none';stage.style.transform='none';
var z=String(s.zoom||'auto'),tr='none';
if(!fit&&z!=='fit'&&fo.length){
var v=vp.getBoundingClientRect(),sb=stage.getBoundingClientRect(),b=box(fo);
if(b){var w=M.max(1,b.r-b.l),h=M.max(1,b.b-b.t),cx=(b.l+b.r)/2-sb.left,cy=(b.t+b.b)/2-sb.top;
var sc=z==='auto'?M.min(3,M.max(1,M.min(v.width/(w*1.3),v.height/(h*1.3)))):M.min(4,M.max(1,parseFloat(z)||1));
var tx=v.width/2-cx*sc-(sb.left-v.left),ty=v.height/2-cy*sc-(sb.top-v.top);
tr='translate('+tx.toFixed(1)+'px,'+ty.toFixed(1)+'px) scale('+sc.toFixed(3)+')';}}
void stage.offsetWidth;
stage.style.transition=reduce?'none':'transform 350ms ease';
stage.style.transform=tr;}
function render(){
if(!steps.length){if(cap)cap.textContent='No steps';return;}
idx=clamp(idx);
var s=steps[idx]||{},vis=Array.isArray(s.visible)?s.visible:[],foc=Array.isArray(s.focus)?s.focus:[];
var all=vis.some(isAll),on=new Set(),fs=new Set(),fo=[],miss=0;
vis.forEach(function(t){if(isAll(t))return;var r=res(t);if(!r.length)miss++;r.forEach(function(e){on.add(e);});});
var focusAll=foc.some(isAll);
foc.forEach(function(t){if(isAll(t))return;res(t).forEach(function(e){if(!fs.has(e)){fs.add(e);fo.push(e);}});});
var dim=fs.size>0&&!focusAll;
els.forEach(function(el){var shown=all||on.has(el),c=el.classList;
c.toggle('mdd-wt-hidden',!shown);c.toggle('mdd-wt-on',shown);
c.toggle('mdd-wt-focus',fs.has(el));c.toggle('mdd-wt-dim',shown&&dim&&!fs.has(el));});
if(cap)cap.textContent=String(s.title||('Step '+(idx+1)));
if(cnt)cnt.textContent=(idx+1)+' / '+steps.length;
if(bar)bar.style.width=(100*(idx+1)/steps.length).toFixed(2)+'%';
if(prog){prog.setAttribute('aria-valuenow',String(idx+1));prog.setAttribute('aria-valuemax',String(steps.length));}
if(notes){var t=(idx===0&&data.introNotes?String(data.introNotes)+'\n\n':'')+(s.notes?String(s.notes):'');notes.textContent=t;}
d.documentElement.setAttribute('data-missing',String(miss));
spot(s,focusAll?[]:fo);}
function go(i){i=clamp(i);var h='#/'+(i+1);if(location.hash!==h){location.hash=h;}else{idx=i;render();}}
function toggleNotes(v){if(!notes)return;notes.hidden=typeof v==='boolean'?!v:!notes.hidden;}
function bind(id,f){var e=d.getElementById(id);if(e)e.addEventListener('click',f);}
bind('wt-prev',function(){go(idx-1);});
bind('wt-next',function(){go(idx+1);});
bind('wt-fit',function(){fit=!fit;render();});
bind('wt-notes-btn',function(){toggleNotes();});
window.addEventListener('hashchange',function(){idx=clamp(fromHash());render();});
window.addEventListener('resize',function(){render();});
d.addEventListener('keydown',function(e){
if(e.ctrlKey||e.altKey||e.metaKey)return;
var k=e.key,h=true;
if(k==='ArrowRight'||k==='ArrowDown'||k==='PageDown'||k==='Enter'||(k===' '&&!e.shiftKey))go(idx+1);
else if(k==='ArrowLeft'||k==='ArrowUp'||k==='PageUp'||k==='Backspace'||(k===' '&&e.shiftKey))go(idx-1);
else if(k==='Home')go(0);
else if(k==='End')go(steps.length-1);
else if(k==='n'||k==='N')toggleNotes();
else if(k==='f'||k==='F'){fit=!fit;render();}
else if(k==='Escape'){if(notes&&!notes.hidden)toggleNotes(false);else{fit=true;render();}}
else h=false;
if(h){e.preventDefault();e.stopPropagation();}},true);
idx=clamp(fromHash());
render();
})();
""";

        public const string Css = """
:root{--mdd-wt-bg:#ffffff;--mdd-wt-fg:#1f2328;--mdd-wt-bar:#f3f4f6;--mdd-wt-accent:#2563eb;--mdd-wt-focus:#2563eb;--mdd-wt-dim-opacity:.22;--mdd-wt-notes-bg:#f8fafc;--mdd-wt-notes-fg:#1f2328;color-scheme:light}
html[data-theme="dark"]{--mdd-wt-bg:#111418;--mdd-wt-fg:#e6e6e6;--mdd-wt-bar:#1c2128;--mdd-wt-accent:#60a5fa;--mdd-wt-focus:#60a5fa;--mdd-wt-notes-bg:#161b22;--mdd-wt-notes-fg:#e6e6e6;color-scheme:dark}
*{box-sizing:border-box}
html,body{margin:0;height:100%;background:var(--mdd-wt-bg);color:var(--mdd-wt-fg);font:14px/1.45 "Segoe UI",system-ui,sans-serif}
.wt{display:flex;flex-direction:column;height:100vh}
.wt-viewport{position:relative;flex:1;overflow:hidden}
.wt-stage{position:absolute;inset:0;transform-origin:0 0}
.wt-stage>svg{width:100%!important;height:100%!important;max-width:none!important;display:block}
.wt-bar{display:flex;align-items:center;gap:8px;padding:8px 12px;background:var(--mdd-wt-bar)}
.wt-info{flex:1;min-width:0}
#wt-caption{font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
#wt-counter{opacity:.75;font-size:12px}
.wt-bar button{font:inherit;color:inherit;background:transparent;border:1px solid currentColor;border-radius:6px;padding:4px 10px;cursor:pointer}
.wt-bar button:focus-visible{outline:2px solid var(--mdd-wt-accent);outline-offset:2px}
.wt-progress{height:3px;background:var(--mdd-wt-bar)}
#wt-progress-bar{height:100%;width:0;background:var(--mdd-wt-accent)}
.wt-notes{max-height:28vh;overflow:auto;padding:12px 16px;white-space:pre-wrap;background:var(--mdd-wt-notes-bg);color:var(--mdd-wt-notes-fg);border-top:1px solid var(--mdd-wt-bar)}
.wt-notes[hidden]{display:none}
.mdd-wt-hidden{visibility:hidden}
.mdd-wt-on{visibility:visible}
.mdd-wt-dim{opacity:var(--mdd-wt-dim-opacity)}
.mdd-wt-focus{outline:2px solid var(--mdd-wt-focus);outline-offset:3px}
@media (prefers-reduced-motion: reduce){.wt-stage{transition:none!important}}
""";
    }
}
