using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// Glue shared by File &gt; Batch Export Workspace… and the headless <c>--export</c> mode: the
/// local Mermaid bundle (inlined into exported HTML so it works offline) and an exporter that
/// gives each task renderers bound to its source folder (relative images in PDFs).
/// </summary>
public static class BatchExportHost
{
    /// <summary>The bundled Mermaid build (Assets\mermaid.min.js).</summary>
    public static string BundledMermaidScriptPath => Path.Combine(AppEnvironment.AssetsPath, "mermaid.min.js");

    /// <summary>
    /// Contents of the first existing script of <paramref name="preferredPath"/> and the bundled
    /// build; null when neither can be read (exported HTML then uses the pinned CDN build).
    /// </summary>
    public static string? LoadMermaidScript(string? preferredPath = null)
    {
        foreach (var path in new[] { preferredPath, BundledMermaidScriptPath })
        {
            if (string.IsNullOrEmpty(path)) continue;
            try
            {
                if (File.Exists(path)) return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Try the next candidate
            }
        }
        return null;
    }

    /// <summary>The first existing Mermaid script path (preferred, then bundled); null when none.</summary>
    public static string? ResolveMermaidScriptPath(string? preferredPath = null)
    {
        if (!string.IsNullOrEmpty(preferredPath) && File.Exists(preferredPath)) return preferredPath;
        return File.Exists(BundledMermaidScriptPath) ? BundledMermaidScriptPath : null;
    }

    /// <summary>
    /// The default exporter, with renderers created per task from the task's source folder
    /// (<paramref name="renderersForSourceFolder"/> receives the folder of the file being exported).
    /// </summary>
    public static Func<BatchExportTask, CancellationToken, Task<BatchExportItemResult>> CreateExporter(
        Func<string?, BatchExportRenderers> renderersForSourceFolder)
    {
        if (renderersForSourceFolder == null) throw new ArgumentNullException(nameof(renderersForSourceFolder));

        return (task, ct) =>
        {
            var renderers = renderersForSourceFolder(Path.GetDirectoryName(task.SourcePath));
            return BatchExportService.CreateDefaultExporter(renderers)(task, ct);
        };
    }

    /// <summary>Minimal page with Mermaid and a promise-to-poll bridge (ExecuteScriptAsync can't await).</summary>
    public static string BuildSvgRenderPage(string? mermaidScriptPath)
    {
        var scriptSource = mermaidScriptPath != null ? new Uri(mermaidScriptPath).AbsoluteUri : BatchExportService.MermaidCdnUrl;
        return "<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n" +
               "<script src=\"" + System.Net.WebUtility.HtmlEncode(scriptSource) + "\"></script>\n" +
               "</head>\n<body style=\"background:#ffffff\">\n<script>\n" +
               "window.__svgResults = {};\n" +
               "if (window.mermaid) { mermaid.initialize({ startOnLoad: false, theme: 'default', securityLevel: 'strict' }); }\n" +
               "window.__renderSvg = window.mermaid ? function (id, code) {\n" +
               "  window.__svgResults[id] = null;\n" +
               "  mermaid.render('batch-svg-' + id, code).then(\n" +
               "    function (result) { window.__svgResults[id] = { svg: result.svg }; },\n" +
               "    function (error) { window.__svgResults[id] = { error: String((error && error.message) || error) }; });\n" +
               "  return 'started';\n" +
               "} : undefined;\n" +
               "</script>\n</body>\n</html>\n";
    }

    /// <summary>Adds &lt;base href&gt; (the source folder) right after &lt;head&gt; so relative images resolve.</summary>
    public static string InjectBaseHref(string html, string? baseDirectory)
    {
        if (string.IsNullOrEmpty(baseDirectory)) return html;

        var folder = baseDirectory.EndsWith(Path.DirectorySeparatorChar) ? baseDirectory : baseDirectory + Path.DirectorySeparatorChar;
        var baseTag = "<base href=\"" + System.Net.WebUtility.HtmlEncode(new Uri(folder).AbsoluteUri) + "\">";
        var head = html.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
        return head < 0 ? baseTag + "\n" + html : html.Insert(head + "<head>".Length, "\n" + baseTag);
    }
}
