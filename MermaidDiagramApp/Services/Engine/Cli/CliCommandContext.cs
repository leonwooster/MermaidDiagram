using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>A usage / input problem that ends the run with exit code 2.</summary>
    public sealed class CliUsageException : Exception
    {
        public CliUsageException(string message) : base(message) { }
    }

    /// <summary>One input document resolved from the command line.</summary>
    /// <param name="FullPath">Absolute path.</param>
    /// <param name="DisplayPath">'/'-path relative to the working directory (absolute when outside).</param>
    /// <param name="ScanRoot">The folder argument it came from (null for a file argument).</param>
    public sealed record CliInputFile(string FullPath, string DisplayPath, string? ScanRoot)
    {
        public bool IsMarkdown => MermaidFileKinds.IsMarkdownPath(FullPath);
    }

    /// <summary>Shared state and helpers of one command run.</summary>
    public sealed class CliCommandContext
    {
        public CliCommandContext(CliOptions options, CliEnvironment environment, TextWriter stdout, TextWriter stderr, CancellationToken ct)
        {
            Options = options;
            Environment = environment;
            Stdout = stdout;
            Stderr = stderr;
            CancellationToken = ct;
            // Colour only when the report goes to the terminal (never into --output files)
            Color = options.Output == null && CliTextFormatter.UseColor(options.Color, environment.StdoutIsTerminal, environment.GetEnvironmentVariable);
        }

        public CliOptions Options { get; }
        public CliEnvironment Environment { get; }
        public TextWriter Stdout { get; }
        public TextWriter Stderr { get; }
        public CancellationToken CancellationToken { get; }
        public bool Color { get; }
        public ICliFileSystem Fs => Environment.FileSystem;

        public string ToolVersion => AppVersionInfo.GetInstalledVersion();

        public void Info(string message)
        {
            if (!Options.Quiet) Stderr.WriteLine(message);
        }

        public void Verbose(string message)
        {
            if (Options.Verbose) Stderr.WriteLine(message);
        }

        public string DisplayPath(string fullPath) => CliFileSystem.ToDisplayPath(fullPath, Environment.CurrentDirectory);

        /// <summary>Writes the report to <c>--output</c> (atomic) or stdout.</summary>
        public void WriteReport(string content)
        {
            if (Options.Output is { } output)
            {
                var path = Options.Resolve(output);
                try
                {
                    Fs.WriteAllText(path, content);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    throw new CliUsageException($"Could not write {DisplayPath(path)}: {ex.Message}");
                }

                Info($"Report written to {DisplayPath(path)}");
                return;
            }

            Stdout.Write(content);
        }

        public CrossFileLinkResolverService CreateResolver() =>
            Environment.FileSystem is PhysicalCliFileSystem
                ? new CrossFileLinkResolverService()
                : new CrossFileLinkResolverService(Fs.FileExists, _ => null);

        public WorkspaceExplorerService CreateExplorer() => new(Fs.AsCodebaseFileSource(), CreateResolver());

        public WorkspaceExplorerOptions ExplorerOptions() => new() { RespectGitIgnore = !Options.NoGitIgnore };

        /// <summary>
        /// Expands positional paths: files are taken as given (must be .mmd/.mermaid/.md/.markdown), folders are
        /// scanned with the Workspace Explorer rules (gitignore, dot-folders, 20k cap). Missing paths throw.
        /// </summary>
        public async Task<IReadOnlyList<CliInputFile>> ResolveInputsAsync(IEnumerable<string> positionals)
        {
            var result = new List<CliInputFile>();
            var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var raw in positionals)
            {
                var full = Options.Resolve(raw);
                if (Fs.FileExists(full))
                {
                    if (!MermaidFileKinds.IsDiagramDocumentPath(full))
                        throw new CliUsageException($"{DisplayPath(full)} is not a Mermaid (.mmd, .mermaid) or Markdown (.md) file.");
                    if (seen.Add(full)) result.Add(new CliInputFile(full, DisplayPath(full), null));
                    continue;
                }

                if (!Fs.DirectoryExists(full)) throw new CliUsageException($"Not found: {raw}");
                var snapshot = await CreateExplorer().ScanAsync(full, ExplorerOptions(), null, CancellationToken).ConfigureAwait(false);
                if (snapshot.Truncated) Info($"warning: {DisplayPath(full)} has more files than the scan limit; only the first {snapshot.Files.Count} were checked.");
                foreach (var file in snapshot.Files)
                {
                    if (!MermaidFileKinds.IsDiagramDocumentPath(file.FullPath)) continue;
                    if (seen.Add(file.FullPath)) result.Add(new CliInputFile(file.FullPath, DisplayPath(file.FullPath), snapshot.RootPath));
                }
            }

            return result.OrderBy(f => f.DisplayPath, StringComparer.Ordinal).ToList();
        }

        /// <summary>Reads an input document (5 MB cap) or throws a usage error.</summary>
        public string ReadInput(string fullPath) =>
            Fs.ReadAllText(fullPath) ?? throw new CliUsageException($"Could not read {DisplayPath(fullPath)} (missing, unreadable or larger than 5 MB).");
    }
}
