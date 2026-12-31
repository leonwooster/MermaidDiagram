using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services.Export;

namespace MermaidDiagramApp.Services
{
    /// <summary>Inputs of <see cref="SlideDeckHtmlBuilder.Build"/> besides the slides.</summary>
    public sealed class SlideDeckOptions
    {
        /// <summary>Page title; null = the deck's front-matter title, else "Presentation".</summary>
        public string? Title { get; init; }

        /// <summary>Theme Studio export variant (slide colours, font, Mermaid config).</summary>
        public MermaidThemeConfig Theme { get; init; } = MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset);

        /// <summary>
        /// Pre-rendered diagram SVGs keyed by the 0-based diagram ordinal across the whole deck
        /// (document order). Diagrams without an entry fall back to client-side Mermaid.
        /// </summary>
        public IReadOnlyDictionary<int, string>? RenderedSvgs { get; init; }

        /// <summary>Contents of mermaid.min.js inlined for the fallback; null = diagrams stay as source.</summary>
        public string? MermaidScript { get; init; }

        /// <summary>Reads a local image so it can be embedded as a data URI; null = images are left as they are.</summary>
        public Func<string, byte[]?>? LoadLocalImage { get; init; }
    }

    /// <summary>
    /// Builds the offline HTML slide deck: one self-contained file with every slide laid out (only
    /// the active one visible), embedded SVGs or an inline Mermaid fallback, Theme Studio colours,
    /// keyboard / click / <c>#/n</c> navigation, a counter and progress bar, and a print layout of
    /// one slide per page. Never references external URLs itself.
    /// </summary>
    public static class SlideDeckHtmlBuilder
    {
        public const string DefaultAccent = "#0969da";

        public const string DefaultFontStack = "-apple-system, BlinkMacSystemFont, 'Segoe UI', Helvetica, Arial, sans-serif";

        /// <summary>Shown when diagrams can't be rendered (no pre-rendered SVG and no inline Mermaid).</summary>
        public const string MissingRendererNote = "Diagrams are shown as source: the Mermaid renderer was not available when this deck was exported.";

        /// <summary>Deck runtime: keyboard, edge clicks, <c>#/n</c> deep links, counter and progress bar.</summary>
        public const string DeckScript = @"(function(){
var s=[].slice.call(document.querySelectorAll('.slide')),n=s.length,i=0,c=document.getElementById('deck-counter'),b=document.getElementById('deck-progress-bar');
function fromHash(){var m=/^#\/(\d+)$/.exec(location.hash);return m?Math.min(Math.max(parseInt(m[1],10)-1,0),n-1):0;}
function show(k,h){if(!n)return;k=Math.min(Math.max(k,0),n-1);s[i].classList.remove('active');s[i].setAttribute('aria-hidden','true');i=k;s[i].classList.add('active');s[i].removeAttribute('aria-hidden');
if(c)c.textContent=(i+1)+' / '+n;if(b)b.style.width=((i+1)/n*100)+'%';
if(h!==false&&location.hash!=='#/'+(i+1)){try{history.replaceState(null,'','#/'+(i+1));}catch(e){location.hash='#/'+(i+1);}}}
document.addEventListener('keydown',function(e){if(e.ctrlKey||e.metaKey||e.altKey)return;var k=e.key,d=0;
if(k==='ArrowRight'||k==='ArrowDown'||k==='PageDown'||k==='Enter'||(k===' '&&!e.shiftKey))d=1;
else if(k==='ArrowLeft'||k==='ArrowUp'||k==='PageUp'||k==='Backspace'||(k===' '&&e.shiftKey))d=-1;
else if(k==='Home'){show(0);e.preventDefault();return;}
else if(k==='End'){show(n-1);e.preventDefault();return;}
if(d){show(i+d);e.preventDefault();}});
document.addEventListener('click',function(e){var t=e.target;if(t&&t.closest&&t.closest('a,button,input,select,textarea,summary'))return;
var x=e.clientX/window.innerWidth;if(x>0.8)show(i+1);else if(x<0.2)show(i-1);});
window.addEventListener('hashchange',function(){show(fromHash(),false);});
for(var j=1;j<n;j++)s[j].setAttribute('aria-hidden','true');
show(fromHash(),false);
})();";

        /// <summary>The self-contained deck HTML for <paramref name="deck"/>.</summary>
        public static string Build(SlideDeck deck, SlideDeckOptions options)
        {
            if (deck == null) throw new ArgumentNullException(nameof(deck));
            options ??= new SlideDeckOptions();
            var theme = options.Theme ?? MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset);

            var title = !string.IsNullOrWhiteSpace(options.Title) ? options.Title!
                : !string.IsNullOrWhiteSpace(deck.Title) ? deck.Title!
                : "Presentation";

            var ordinal = 0;
            var needsMermaid = false;
            var sections = new StringBuilder();
            for (var i = 0; i < deck.Slides.Count; i++)
            {
                var slide = deck.Slides[i];
                var slideNumber = i + 1;
                var diagramOnSlide = 0;
                var html = Markdown.ToHtml(slide.Markdown ?? string.Empty, BatchExportService.MarkdownPipeline);
                html = BatchExportService.MermaidCodeBlockHtml.Replace(html, match =>
                {
                    var current = ordinal++;
                    diagramOnSlide++;
                    if (options.RenderedSvgs != null
                        && options.RenderedSvgs.TryGetValue(current, out var svg)
                        && !string.IsNullOrWhiteSpace(svg))
                    {
                        return "<div class=\"diagram\">" + DocumentExportService.PrefixSvgIds(svg, $"s{slideNumber}d{diagramOnSlide}-") + "</div>";
                    }
                    needsMermaid = true;
                    return "<pre class=\"mermaid\">" + match.Groups["code"].Value.TrimEnd('\n') + "</pre>";
                });
                if (options.LoadLocalImage != null) html = DocumentExportService.EmbedLocalImages(html, options.LoadLocalImage);

                sections.Append("<section class=\"slide").Append(i == 0 ? " active" : string.Empty)
                    .Append("\" id=\"slide-").Append(slideNumber)
                    .Append("\" data-start-line=\"").Append(slide.StartLine)
                    .Append("\" aria-label=\"").Append(WebUtility.HtmlEncode($"Slide {slideNumber}: {slide.Title}")).Append("\">\n")
                    .Append("<div class=\"slide-inner\">\n").Append(html).Append("</div>\n</section>\n");
            }

            var hasScript = needsMermaid && !string.IsNullOrEmpty(options.MermaidScript);
            var total = deck.Slides.Count;

            var builder = new StringBuilder();
            builder.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n");
            builder.Append("<meta charset=\"utf-8\">\n");
            builder.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            builder.Append("<meta name=\"generator\" content=\"Mermaid Diagram App\">\n");
            builder.Append("<title>").Append(WebUtility.HtmlEncode(title)).Append("</title>\n");
            builder.Append("<style>\n").Append(DeckCss(theme)).Append("\n</style>\n");
            builder.Append("</head>\n<body>\n");
            builder.Append("<main id=\"deck\" aria-roledescription=\"slide deck\">\n").Append(sections).Append("</main>\n");
            if (needsMermaid && !hasScript)
            {
                builder.Append("<p class=\"deck-note deck-chrome\" role=\"note\">").Append(WebUtility.HtmlEncode(MissingRendererNote)).Append("</p>\n");
            }
            builder.Append("<div class=\"deck-chrome\" id=\"deck-counter\" aria-live=\"polite\">")
                .Append(total == 0 ? 0 : 1).Append(" / ").Append(total).Append("</div>\n");
            builder.Append("<div class=\"deck-chrome\" id=\"deck-progress\"><div id=\"deck-progress-bar\"></div></div>\n");

            if (hasScript)
            {
                builder.Append("<script>\n")
                    .Append(options.MermaidScript!.Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase))
                    .Append("\n</script>\n");
                builder.Append("<script>try { mermaid.initialize(")
                    .Append(MermaidThemeConfigBuilder.ToMermaidInitializeJson(theme, startOnLoad: false))
                    .Append("); mermaid.run(); } catch (e) { console.error(e); }</script>\n");
            }

            builder.Append("<script>\n").Append(DeckScript).Append("\n</script>\n");
            builder.Append("</body>\n</html>\n");
            return builder.ToString();
        }

        /// <summary>Deck styles: slide colours and font from <paramref name="theme"/>, layout, chrome, reduced motion and print.</summary>
        public static string DeckCss(MermaidThemeConfig theme)
        {
            theme ??= MermaidThemeConfigBuilder.ForExport(ThemePresetService.DefaultPreset);

            var background = SafeColor(theme.Background, MermaidThemeConfigBuilder.DefaultLightBackground);
            var foreground = SafeColor(theme.Foreground, MermaidThemeConfigBuilder.DefaultLightForeground);
            var accent = theme.IsDefaultTheme || !theme.ThemeVariables.TryGetValue("lineColor", out var line)
                ? DefaultAccent
                : SafeColor(line, DefaultAccent);
            var font = SafeFont(theme.FontFamily) ?? DefaultFontStack;

            var builder = new StringBuilder();
            builder.Append(":root { --slide-bg: ").Append(background)
                .Append("; --slide-fg: ").Append(foreground)
                .Append("; --accent: ").Append(accent)
                .Append("; --slide-font: ").Append(font).Append("; }\n");
            builder.Append(BaseCss);
            return builder.ToString();
        }

        /// <summary><c>{stem}.deck.html</c> for the source file; <c>Presentation.deck.html</c> for Untitled.</summary>
        public static string GetSuggestedFileName(string? sourcePath)
        {
            string? stem = null;
            if (!string.IsNullOrWhiteSpace(sourcePath))
            {
                try { stem = Path.GetFileNameWithoutExtension(sourcePath.Trim()); }
                catch (ArgumentException) { stem = null; }
            }
            return (string.IsNullOrWhiteSpace(stem) ? "Presentation" : stem) + ".deck.html";
        }

        private static string SafeColor(string? value, string fallback) =>
            ThemeColor.TryParse(value, out var color) ? color.Hex : fallback;

        /// <summary>Font stack without characters that could end the declaration or the style element.</summary>
        private static string? SafeFont(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var cleaned = Regex.Replace(value, @"[^\p{L}\p{N} '"",\-]", string.Empty).Trim();
            return cleaned.Trim(',', ' ').Length == 0 ? null : cleaned;
        }

        private const string BaseCss = @"html, body { margin: 0; height: 100%; overflow: hidden; background: var(--slide-bg); color: var(--slide-fg); font-family: var(--slide-font); line-height: 1.5; }
#deck { position: relative; width: 100vw; height: 100vh; }
.slide { position: absolute; inset: 0; box-sizing: border-box; visibility: hidden; opacity: 0; transition: opacity 0.25s ease; display: flex; align-items: center; justify-content: center; padding: 4vh 5vw; overflow: auto; font-size: clamp(18px, 2.2vw, 32px); }
.slide.active { visibility: visible; opacity: 1; }
.slide-inner { width: 100%; max-width: min(1200px, 92vw); max-height: 100%; }
.slide h1, .slide h2 { margin-top: 0; line-height: 1.2; }
.diagram, pre.mermaid { text-align: center; margin: 0.5em 0; }
.diagram svg, pre.mermaid svg { max-width: 100%; width: auto; height: auto; max-height: 70vh; }
a { color: var(--accent); }
pre, code { font-family: 'Cascadia Mono', Consolas, Monaco, 'Courier New', monospace; }
pre { background: rgba(127, 127, 127, 0.12); padding: 12px; border-radius: 6px; overflow: auto; font-size: 0.6em; }
pre.mermaid { background: transparent; font-size: 0.5em; }
table { border-collapse: collapse; } th, td { border: 1px solid rgba(127, 127, 127, 0.4); padding: 6px 12px; }
blockquote { margin: 0; padding: 0 1em; opacity: 0.85; border-left: 4px solid var(--accent); }
img { max-width: 100%; max-height: 70vh; }
#deck-counter { position: fixed; right: 16px; bottom: 12px; padding: 2px 10px; border-radius: 12px; font-size: 12px; background: rgba(127, 127, 127, 0.18); opacity: 0.8; }
#deck-progress { position: fixed; left: 0; right: 0; bottom: 0; height: 3px; }
#deck-progress-bar { height: 100%; width: 0; background: var(--accent); transition: width 0.25s ease; }
.deck-note { position: fixed; left: 16px; bottom: 12px; margin: 0; font-size: 12px; opacity: 0.8; }
@media (prefers-reduced-motion: reduce) { .slide, #deck-progress-bar { transition: none; } }
@media print { .slide { position: static; visibility: visible; page-break-after: always; break-after: page; height: 100vh; } .deck-chrome { display:none } }
@media print { html, body { height: auto; overflow: visible; } #deck { height: auto; } .slide { opacity: 1; } }";
    }
}
