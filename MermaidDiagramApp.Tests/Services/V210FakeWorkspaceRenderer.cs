using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Fake <see cref="IWorkspaceDiagramRenderer"/>: SVG echoes the code; optional failures and cancellation hooks.</summary>
internal sealed class V210FakeWorkspaceRenderer : IWorkspaceDiagramRenderer
{
    public List<string> Rendered { get; } = new();
    public int Rasterized { get; private set; }
    public Func<string, bool>? FailWhen { get; init; }
    public Action<string>? OnRender { get; init; }

    public Task<string> RenderSvgAsync(string mermaidCode, string theme, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Rendered.Add(mermaidCode);
        OnRender?.Invoke(mermaidCode);
        if (FailWhen?.Invoke(mermaidCode) == true) throw new InvalidOperationException("Parse error in diagram");
        return Task.FromResult("<svg xmlns=\"http://www.w3.org/2000/svg\" data-theme=\"" + theme + "\"><text>" + System.Net.WebUtility.HtmlEncode(mermaidCode) + "</text></svg>");
    }

    public Task<byte[]> RasterizePngAsync(string svg, int scale, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Rasterized++;
        return Task.FromResult(PptxDeckBuilderServiceTests.FakePng(10 * scale, 5 * scale));
    }
}

/// <summary>In-memory atomic writer for export tests.</summary>
internal sealed class V210MemoryWriter
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    public Func<string, bool>? FailWhen { get; init; }

    public void Write(string path, byte[] bytes)
    {
        if (FailWhen?.Invoke(path) == true) throw new IOException("Disk full");
        Files[Path.GetFullPath(path)] = bytes;
    }

    public string? Text(string root, string relative) =>
        Files.TryGetValue(Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))), out var b) ? System.Text.Encoding.UTF8.GetString(b) : null;
}
