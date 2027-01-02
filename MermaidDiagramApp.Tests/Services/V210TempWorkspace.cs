using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>A real temporary folder for v2.1 workspace tests (paths are real on every OS, so no root-form traps).</summary>
internal sealed class V210TempWorkspace : IDisposable
{
    public V210TempWorkspace()
    {
        Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mdd-v210-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Path_(string relative) => Path.GetFullPath(Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar)));

    public string Write(string relative, string text)
    {
        var full = Path_(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text, new UTF8Encoding(false));
        return full;
    }

    public WorkspaceLinkGraphService CreateService(Func<string, string?>? readText = null)
    {
        var resolver = new CrossFileLinkResolverService();
        return new WorkspaceLinkGraphService(new WorkspaceExplorerService(null, resolver), new SubDiagramNavigationService(resolver), resolver, readText);
    }

    public WorkspaceLinkGraph Build(bool reportOrphans = false, WorkspaceExplorerOptions? options = null)
    {
        var service = CreateService();
        service.ReportOrphanDocuments = reportOrphans;
        return service.BuildAsync(Root, options, null, CancellationToken.None).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
