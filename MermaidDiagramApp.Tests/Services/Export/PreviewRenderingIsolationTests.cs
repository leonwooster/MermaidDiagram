using System.IO;
using System.Reflection;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Rendering;

namespace MermaidDiagramApp.Tests.Services.Export;

/// <summary>
/// Smoke tests verifying that the Word export pipeline changes do not affect
/// the WebView2 live preview rendering. The preview uses KaTeX + markdown-it-texmath
/// (JavaScript-side) while the export uses Markdig (server-side C#).
/// Validates: Requirements 7.1, 7.2, 7.3
/// </summary>
public class PreviewRenderingIsolationTests
{
    private readonly string _unifiedRendererPath;

    public PreviewRenderingIsolationTests()
    {
        _unifiedRendererPath = FindSourceFile("UnifiedRenderer.html");
    }

    /// <summary>
    /// Finds a source file by name, searching upward from the current directory.
    /// </summary>
    private static string FindSourceFile(string fileName)
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, "MermaidDiagramApp", "Assets", fileName);
            if (File.Exists(candidate))
                return candidate;

            candidate = Path.Combine(dir, "MermaidDiagramApp", fileName);
            if (File.Exists(candidate))
                return candidate;

            dir = Directory.GetParent(dir)?.FullName;
        }

        // Fallback: try relative paths from the test assembly location
        var relativePaths = new[]
        {
            Path.Combine("..", "..", "..", "..", "MermaidDiagramApp", "Assets", fileName),
            Path.Combine("..", "..", "..", "..", "..", "MermaidDiagramApp", "Assets", fileName),
            Path.Combine("..", "MermaidDiagramApp", "Assets", fileName),
        };

        foreach (var path in relativePaths)
        {
            if (File.Exists(path))
                return Path.GetFullPath(path);
        }

        throw new FileNotFoundException(
            $"Could not find '{fileName}'. Searched upward from '{Directory.GetCurrentDirectory()}'.");
    }

    [Fact]
    public void PreviewHtml_ReferencesKaTeX()
    {
        // Requirement 7.2: Preview SHALL continue to use KaTeX for math rendering
        var htmlContent = File.ReadAllText(_unifiedRendererPath);

        Assert.Contains("katex.min.js", htmlContent);
        Assert.Contains("katex.min.css", htmlContent);
        Assert.Contains("katex", htmlContent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PreviewHtml_ReferencesMarkdownItTexmath()
    {
        // Requirement 7.2: Preview SHALL continue to use markdown-it-texmath for math rendering
        var htmlContent = File.ReadAllText(_unifiedRendererPath);

        Assert.Contains("texmath.min.js", htmlContent);
        Assert.Contains("markdown-it-texmath", htmlContent);
    }

    [Fact]
    public void PreviewHtml_UsesTexmathPluginWithKaTeXEngine()
    {
        // Requirement 7.2: The preview uses KaTeX as the engine for markdown-it-texmath
        var htmlContent = File.ReadAllText(_unifiedRendererPath);

        // Verify the plugin registration code is present
        Assert.Contains("window.md.use(texmath", htmlContent);
        Assert.Contains("engine: katex", htmlContent);
    }

    [Fact]
    public void MermaidRenderer_IsNotModifiedByExportPipeline()
    {
        // Requirement 7.1: Export changes SHALL NOT modify the preview rendering pipeline
        // Verify MermaidRenderer is still a pure preview component with no export dependencies
        var rendererType = typeof(MermaidRenderer);

        // MermaidRenderer should implement IContentRenderer (preview interface)
        Assert.True(typeof(IContentRenderer).IsAssignableFrom(rendererType));

        // MermaidRenderer should NOT reference any export-specific types
        var methods = rendererType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (var method in methods)
        {
            var returnType = method.ReturnType;
            Assert.DoesNotContain("Export", returnType.FullName ?? "");
            Assert.DoesNotContain("OpenXml", returnType.FullName ?? "");
            Assert.DoesNotContain("Markdig", returnType.FullName ?? "");
        }
    }

    [Fact]
    public void MarkdownRenderer_IsNotModifiedByExportPipeline()
    {
        // Requirement 7.1: Export changes SHALL NOT modify the preview rendering pipeline
        // Verify MarkdownRenderer is still a pure preview component with no export dependencies
        var rendererType = typeof(MarkdownRenderer);

        // MarkdownRenderer should implement IContentRenderer (preview interface)
        Assert.True(typeof(IContentRenderer).IsAssignableFrom(rendererType));

        // MarkdownRenderer should NOT reference any export-specific types
        var methods = rendererType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (var method in methods)
        {
            var returnType = method.ReturnType;
            Assert.DoesNotContain("Export", returnType.FullName ?? "");
            Assert.DoesNotContain("OpenXml", returnType.FullName ?? "");
            Assert.DoesNotContain("Markdig", returnType.FullName ?? "");
        }
    }

    [Fact]
    public void MarkdigPipeline_IsOnlyUsedInExportPath()
    {
        // Requirement 7.3: Markdig pipeline changes SHALL only affect server-side export parsing
        // Verify MarkdigMarkdownParser is in the Export namespace (not Rendering)
        var parserType = typeof(MarkdigMarkdownParser);

        Assert.Contains("Export", parserType.Namespace!);
        Assert.DoesNotContain("Rendering", parserType.Namespace!);
    }

    [Fact]
    public void ExportService_DoesNotDependOnRenderingServices()
    {
        // Requirement 7.1: Export changes SHALL be limited to the Word export code path
        // Verify MarkdownToWordExportService does not reference MarkdownRenderer or MermaidRenderer
        var exportServiceType = typeof(MarkdownToWordExportService);
        var constructor = exportServiceType.GetConstructors().First();
        var parameters = constructor.GetParameters();

        foreach (var param in parameters)
        {
            // The export service should not depend on preview rendering classes
            Assert.NotEqual(typeof(MarkdownRenderer), param.ParameterType);
            Assert.NotEqual(typeof(MermaidRenderer), param.ParameterType);
        }
    }

    [Fact]
    public void PreviewHtml_HasMathRenderingWithoutMarkdigDependency()
    {
        // Requirement 7.3: Preview math rendering is JavaScript-side, independent of server-side Markdig
        var htmlContent = File.ReadAllText(_unifiedRendererPath);

        // Preview uses JavaScript-side rendering (markdown-it + texmath + KaTeX)
        Assert.Contains("markdown-it", htmlContent);
        Assert.Contains("texmath", htmlContent);
        Assert.Contains("katex", htmlContent, StringComparison.OrdinalIgnoreCase);

        // Preview does NOT reference Markdig (server-side C# library)
        Assert.DoesNotContain("Markdig", htmlContent);
        Assert.DoesNotContain("markdig", htmlContent);
    }
}
