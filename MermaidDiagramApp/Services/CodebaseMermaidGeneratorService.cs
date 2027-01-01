using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services;

/// <summary>What <see cref="CodebaseMermaidGeneratorService"/> draws. Stored by name in <c>Generator.Mode</c>.</summary>
public enum CodebaseDiagramMode
{
    /// <summary>Pick one of the others from what the scan found (<see cref="CodebaseMermaidGeneratorService.DetectMode"/>).</summary>
    Auto,
    /// <summary><c>erDiagram</c> from Prisma models and SQL <c>CREATE TABLE</c> statements.</summary>
    ErDiagram,
    /// <summary><c>classDiagram</c> from C#, TypeScript/JavaScript and Python types.</summary>
    ClassDiagram,
    /// <summary><c>flowchart LR</c> of imports between files (or C# namespaces).</summary>
    DependencyGraph,
    /// <summary><c>flowchart TD</c> of the folder tree.</summary>
    FolderArchitecture,
    /// <summary>v2.0: <c>flowchart LR</c> of .sln/.slnx/.csproj projects and their project references.</summary>
    ProjectDependencies,
    /// <summary>v2.0: <c>sequenceDiagram</c> of an OpenAPI 3 specification's operations.</summary>
    ApiSequence,
    /// <summary>v2.0: <c>flowchart LR</c> of an OpenAPI 3 specification's endpoints and schemas.</summary>
    ApiEndpoints
}

/// <summary>
/// What to scan and how much. Every limit is clamped on assignment, so out-of-range settings or
/// dialog values can never produce a runaway scan.
/// </summary>
/// <param name="RootPath">The folder to scan.</param>
public sealed record CodebaseGenerationOptions(string RootPath)
{
    public const int MinMaxDepth = 1, MaxMaxDepth = 20, DefaultMaxDepth = 6;
    public const int MinMaxFiles = 10, MaxMaxFiles = 20000, DefaultMaxFiles = 2000;
    public const int MinMaxNodes = 10, MaxMaxNodes = 500, DefaultMaxNodes = 150;
    public const long MinMaxFileBytes = 1024, MaxMaxFileBytes = 64L * 1024 * 1024, DefaultMaxFileBytes = 512 * 1024;

    private readonly int _maxDepth = DefaultMaxDepth;
    private readonly int _maxFiles = DefaultMaxFiles;
    private readonly int _maxNodes = DefaultMaxNodes;
    private readonly long _maxFileBytes = DefaultMaxFileBytes;

    public CodebaseDiagramMode Mode { get; init; } = CodebaseDiagramMode.Auto;

    /// <summary>Folder levels below the root that are walked (1..20).</summary>
    public int MaxDepth { get => _maxDepth; init => _maxDepth = System.Math.Clamp(value, MinMaxDepth, MaxMaxDepth); }

    /// <summary>Files taken from the walk before it stops with a warning (10..20000).</summary>
    public int MaxFiles { get => _maxFiles; init => _maxFiles = System.Math.Clamp(value, MinMaxFiles, MaxMaxFiles); }

    /// <summary>Nodes emitted before the diagram is ranked or collapsed (10..500).</summary>
    public int MaxNodes { get => _maxNodes; init => _maxNodes = System.Math.Clamp(value, MinMaxNodes, MaxMaxNodes); }

    /// <summary>Source files larger than this are skipped (1 KB..64 MB).</summary>
    public long MaxFileBytes { get => _maxFileBytes; init => _maxFileBytes = System.Math.Clamp(value, MinMaxFileBytes, MaxMaxFileBytes); }

    public bool RespectGitIgnore { get; init; } = true;

    /// <summary>Dependency graph only: draw bare package / external namespace imports as nodes.</summary>
    public bool IncludeExternalDependencies { get; init; }

    /// <summary>
    /// v2.0 single-file import: when set, only this file is parsed and <see cref="RootPath"/> should be
    /// its folder (a <c>.sln</c>/<c>.slnx</c> also reads the project files it lists, inside that folder).
    /// </summary>
    public string? SourceFile { get; init; }

    /// <summary>v2.0: write the <c>%% mermaid-import:</c> metadata as line 2 (API default false; the dialog default is true).</summary>
    public bool EmbedImportMetadata { get; init; }
}

/// <summary>Counts for the dialog's status line ("214 files · 37 classes · 41 relations").</summary>
/// <param name="FilesScanned">Files taken from the walk, minus unreadable/binary/oversize source files.</param>
/// <param name="FilesSkipped">Ignored files plus binary, oversize or unreadable source files.</param>
/// <param name="DirectoriesSkipped">Directories pruned (always-skipped names, dot-folders, .gitignore).</param>
public sealed record CodebaseScanStats(int FilesScanned, int FilesSkipped, int DirectoriesSkipped, int NodeCount, int EdgeCount, bool Truncated, TimeSpan Elapsed);

/// <summary>Reported every 50 files and once at the end of the walk.</summary>
public sealed record CodebaseScanProgress(int FilesScanned, string? CurrentPath);

/// <summary>
/// The generated diagram. When <see cref="Success"/> is false, <see cref="MermaidSource"/> is empty
/// and <see cref="ErrorMessage"/> says why (shown inline in the dialog).
/// </summary>
public sealed record CodebaseGenerationResult(bool Success, string MermaidSource, CodebaseDiagramMode ResolvedMode, CodebaseScanStats Stats,
                                              IReadOnlyList<string> Warnings, string? ErrorMessage)
{
    /// <summary>v2.0: <see cref="ImportMetadataService.ComputeInputsHash"/> of the files that contributed (empty on failure before a scan).</summary>
    public string InputsHash { get; init; } = string.Empty;

    /// <summary>v2.0: root-relative paths of the files that contributed, ordinal order.</summary>
    public IReadOnlyList<string> InputFiles { get; init; } = Array.Empty<string>();
}

/// <summary>v2.0: what a walk found, for the dialog's "Found: 12 C# files, 3 projects, 1 OpenAPI spec" line.</summary>
public sealed record CodebaseDetectedInputs(int CSharpFiles, int ScriptFiles, int PythonFiles, int SqlFiles, int PrismaFiles,
                                            int Solutions, int Projects, int OpenApiSpecs, bool Truncated)
{
    public static CodebaseDetectedInputs Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, false);

    /// <summary>"Found: 12 C# files, 3 projects, 1 OpenAPI spec" (zero counts omitted; "Found: no supported files").</summary>
    public string ToDisplayText()
    {
        static string Count(int n, string singular, string plural) =>
            n.ToString("N0", CultureInfo.InvariantCulture) + " " + (n == 1 ? singular : plural);

        var parts = new List<string>();
        if (CSharpFiles > 0) parts.Add(Count(CSharpFiles, "C# file", "C# files"));
        if (ScriptFiles > 0) parts.Add(Count(ScriptFiles, "TS/JS file", "TS/JS files"));
        if (PythonFiles > 0) parts.Add(Count(PythonFiles, "Python file", "Python files"));
        if (SqlFiles > 0) parts.Add(Count(SqlFiles, "SQL file", "SQL files"));
        if (PrismaFiles > 0) parts.Add(Count(PrismaFiles, "Prisma schema", "Prisma schemas"));
        if (Solutions > 0) parts.Add(Count(Solutions, "solution", "solutions"));
        if (Projects > 0) parts.Add(Count(Projects, "project", "projects"));
        if (OpenApiSpecs > 0) parts.Add(Count(OpenApiSpecs, "OpenAPI spec", "OpenAPI specs"));
        var text = parts.Count == 0 ? "Found: no supported files" : "Found: " + string.Join(", ", parts);
        return Truncated ? text + " (limit reached)" : text;
    }
}

/// <summary>Where the generator reads folders and files from: the disk by default, an in-memory tree in tests.</summary>
public interface ICodebaseFileSource
{
    /// <summary>
    /// Walks <paramref name="root"/>. <paramref name="includeEntry"/> (relative path with '/', is
    /// directory) is asked about every candidate before it is yielded; a directory it rejects must
    /// not be enumerated. Directories deeper than <paramref name="maxDepth"/> are not entered
    /// (root children have depth 1).
    /// </summary>
    IEnumerable<CodebaseEntry> Enumerate(string root, Func<string, bool, bool> includeEntry, int maxDepth, CancellationToken ct);

    /// <summary>The file's text; null when it is larger than <paramref name="maxBytes"/>, binary (NUL in the first 8 KB) or unreadable.</summary>
    string? ReadText(string fullPath, long maxBytes);
}

/// <summary>A file or folder found by <see cref="ICodebaseFileSource.Enumerate"/>.</summary>
/// <param name="RelativePath">Relative to the scanned root, '/' separators.</param>
/// <param name="Depth">1 for direct children of the root.</param>
public sealed record CodebaseEntry(string FullPath, string RelativePath, bool IsDirectory, int Depth);

/// <summary>
/// What a scan found, summarised as the counts <see cref="CodebaseMermaidGeneratorService.DetectMode"/>
/// needs (tests build these directly). The parsed models ride along internally for the emitters.
/// </summary>
/// <param name="FileCount">Files taken from the walk.</param>
/// <param name="PrismaModelCount">Prisma <c>model</c> blocks.</param>
/// <param name="SqlTableCount">Distinct SQL <c>CREATE TABLE</c> statements.</param>
/// <param name="TypeCount">Classes, interfaces, records, structs and enums (C#, TS/JS, Python).</param>
/// <param name="InheritanceRelationCount">Distinct extends/implements relations between drawn types.</param>
/// <param name="InternalImportEdgeCount">Distinct import edges between scanned files (or C# namespaces).</param>
public sealed record CodebaseInventory(int FileCount, int PrismaModelCount, int SqlTableCount, int TypeCount, int InheritanceRelationCount, int InternalImportEdgeCount)
{
    public static CodebaseInventory Empty { get; } = new(0, 0, 0, 0, 0, 0);

    internal ErModel Schema { get; init; } = new();
    internal TypeModel Types { get; init; } = new();
    internal DependencyModel Dependencies { get; init; } = new();
    internal IReadOnlyList<string> Files { get; init; } = Array.Empty<string>();

    /// <summary>v2.0: distinct projects (.csproj/.sln entries) found.</summary>
    public int ProjectCount { get; init; }

    /// <summary>v2.0: distinct project → project references.</summary>
    public int ProjectReferenceCount { get; init; }

    /// <summary>v2.0: operations of the chosen OpenAPI 3 specification.</summary>
    public int OpenApiOperationCount { get; init; }

    internal ProjectModel Projects { get; init; } = new();
    internal OpenApiModel? OpenApi { get; init; }
    internal string? OpenApiFile { get; init; }
}

/// <summary>
/// Offline codebase → Mermaid generator (Tools → Generate from Folder…). Walks a folder with
/// pruning, parses Prisma/SQL schemas, C#/TS/JS/Python types and imports with small lexers (no
/// Roslyn, no external tools, no network) and emits one of four diagrams. Output is deterministic:
/// no timestamps, ordinal sorting, generated ids, and only the folder's name (never its path).
/// </summary>
public sealed class CodebaseMermaidGeneratorService
{
    /// <summary>Progress is reported after every this many files.</summary>
    public const int ProgressInterval = 50;

    private static readonly string[] SkippedDirectoryNames =
    {
        "node_modules", "bin", "obj", ".git", "dist", ".next", "__pycache__", ".venv", "target", "coverage", "packages"
    };

    private static readonly HashSet<string> SkippedDirectorySet = new(SkippedDirectoryNames, StringComparer.OrdinalIgnoreCase);

    private readonly ICodebaseFileSource _fileSource;

    /// <summary>Directory names never entered, at any depth (compared case-insensitively). Dot-folders are skipped too.</summary>
    public static IReadOnlyList<string> AlwaysSkippedDirectories { get; } = Array.AsReadOnly(SkippedDirectoryNames);

    /// <param name="fileSource">Null uses <see cref="PhysicalCodebaseFileSource"/>.</param>
    public CodebaseMermaidGeneratorService(ICodebaseFileSource? fileSource = null)
    {
        _fileSource = fileSource ?? new PhysicalCodebaseFileSource();
    }

    /// <summary>
    /// Scans and generates on a worker thread. Cancelling <paramref name="ct"/> throws
    /// <see cref="OperationCanceledException"/>; every other failure comes back as an unsuccessful result.
    /// </summary>
    public Task<CodebaseGenerationResult> GenerateAsync(CodebaseGenerationOptions options, IProgress<CodebaseScanProgress>? progress = null, CancellationToken ct = default)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        return Task.Run(() => Generate(options, progress, ct), ct);
    }

    /// <summary>
    /// Auto mode, first match wins: any Prisma model or ≥ 2 SQL tables → ER; ≥ 5 types, or ≥ 3 types
    /// with an inheritance relation → Class; ≥ 3 internal import edges → Dependency; v2.0: any
    /// OpenAPI operation → API Endpoints; ≥ 2 projects → Project Dependencies; else Folder.
    /// </summary>
    public static CodebaseDiagramMode DetectMode(CodebaseInventory inventory)
    {
        if (inventory == null) throw new ArgumentNullException(nameof(inventory));
        if (inventory.PrismaModelCount > 0 || inventory.SqlTableCount >= 2) return CodebaseDiagramMode.ErDiagram;
        if (inventory.TypeCount >= 5 || (inventory.TypeCount >= 3 && inventory.InheritanceRelationCount >= 1)) return CodebaseDiagramMode.ClassDiagram;
        if (inventory.InternalImportEdgeCount >= 3) return CodebaseDiagramMode.DependencyGraph;
        if (inventory.OpenApiOperationCount > 0) return CodebaseDiagramMode.ApiEndpoints;
        if (inventory.ProjectCount >= 2) return CodebaseDiagramMode.ProjectDependencies;
        return CodebaseDiagramMode.FolderArchitecture;
    }

    /// <summary>"ER Diagram", "Class Diagram", … for the header line and the dialog ("Auto → Class Diagram").</summary>
    public static string GetDisplayName(CodebaseDiagramMode mode) => mode switch
    {
        CodebaseDiagramMode.ErDiagram => "ER Diagram",
        CodebaseDiagramMode.ClassDiagram => "Class Diagram",
        CodebaseDiagramMode.DependencyGraph => "Dependency Graph",
        CodebaseDiagramMode.FolderArchitecture => "Folder Architecture",
        CodebaseDiagramMode.ProjectDependencies => "Project Dependencies",
        CodebaseDiagramMode.ApiSequence => "API Sequence",
        CodebaseDiagramMode.ApiEndpoints => "API Endpoints",
        _ => "Auto"
    };

    /// <summary>True for <see cref="AlwaysSkippedDirectories"/> names and hidden dot-folders.</summary>
    public static bool IsSkippedDirectoryName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name[0] == '.' || SkippedDirectorySet.Contains(name);
    }

    /// <summary>Joins the scanned root and a '/'-separated relative path with the platform separator.</summary>
    internal static string CombinePath(string root, string relativePath)
    {
        var relative = relativePath.Replace('/', Path.DirectorySeparatorChar);
        return string.IsNullOrEmpty(root) ? relative : Path.Combine(root, relative);
    }

    internal CodebaseGenerationResult Generate(CodebaseGenerationOptions options, IProgress<CodebaseScanProgress>? progress, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var root = options.RootPath?.Trim() ?? string.Empty;
        var fileSource = _fileSource;
        var singleFile = string.IsNullOrWhiteSpace(options.SourceFile) ? null : options.SourceFile.Trim();
        if (singleFile != null)
        {
            // v2.0 single-file import: the file's folder is the root and only the file is walked.
            var single = new SingleFileCodebaseFileSource(singleFile, _fileSource);
            if (!single.IsSupported)
            {
                return Failure(options.Mode, "Choose a supported file (.cs, .ts, .tsx, .js, .py, .sql, .prisma, .sln, .slnx, .csproj, .json, .yaml or .yml).", stopwatch.Elapsed);
            }

            root = single.Root;
            fileSource = single;
        }

        if (root.Length == 0)
        {
            return Failure(options.Mode, singleFile != null ? "Choose an existing file." : "Choose an existing folder.", stopwatch.Elapsed);
        }

        var folderName = singleFile != null ? GetFolderName(singleFile) : GetFolderName(root);
        var scan = new ScanState();
        var warnings = new List<string>();

        try
        {
            Scan(root, options, scan, fileSource, singleFile != null, progress, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DirectoryNotFoundException)
        {
            return Failure(options.Mode, "Choose an existing folder.", stopwatch.Elapsed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return Failure(options.Mode, $"Couldn't read the folder: {ex.Message}", stopwatch.Elapsed);
        }

        if (singleFile != null && !scan.SingleFileRead)
        {
            return Failure(options.Mode, "Couldn't read the file. Choose an existing text file no larger than the size limit.", stopwatch.Elapsed);
        }

        if (scan.Truncated)
        {
            warnings.Add($"Stopped after {options.MaxFiles.ToString("N0", CultureInfo.InvariantCulture)} files. Narrow the folder or raise the limit.");
        }

        ct.ThrowIfCancellationRequested();
        var sideWarnings = new List<string>();
        var inventory = BuildInventory(scan, options, warnings, sideWarnings, ct);
        var resolved = options.Mode == CodebaseDiagramMode.Auto ? DetectMode(inventory) : options.Mode;
        if (!Enum.IsDefined(resolved)) resolved = CodebaseDiagramMode.FolderArchitecture;
        var isNewMode = resolved is CodebaseDiagramMode.ProjectDependencies or CodebaseDiagramMode.ApiSequence or CodebaseDiagramMode.ApiEndpoints;
        if (isNewMode) warnings.AddRange(sideWarnings);

        // C8: new-kind files are only counted when the resolved mode draws them.
        var filesScanned = resolved switch
        {
            CodebaseDiagramMode.ProjectDependencies => inventory.Projects.FileCount,
            CodebaseDiagramMode.ApiSequence or CodebaseDiagramMode.ApiEndpoints => inventory.OpenApi == null ? 0 : 1,
            _ => scan.FilesScanned
        };

        var headerName = resolved is CodebaseDiagramMode.ApiSequence or CodebaseDiagramMode.ApiEndpoints && inventory.OpenApi != null
            ? (string.IsNullOrWhiteSpace(inventory.OpenApi.Title) ? GetFolderName(inventory.OpenApiFile ?? folderName) : inventory.OpenApi.Title.Trim())
            : folderName;
        var header = BuildHeader(headerName, resolved, filesScanned);

        ct.ThrowIfCancellationRequested();
        var emitted = resolved switch
        {
            CodebaseDiagramMode.ErDiagram => CodebaseMermaidEmitter.EmitEr(header, inventory.Schema, options.MaxNodes),
            CodebaseDiagramMode.ClassDiagram => CodebaseMermaidEmitter.EmitClass(header, inventory.Types, options.MaxNodes),
            CodebaseDiagramMode.DependencyGraph => CodebaseMermaidEmitter.EmitDependency(header, inventory.Dependencies, options.MaxNodes),
            CodebaseDiagramMode.ProjectDependencies => CodebaseMermaidEmitter.EmitProjects(header, inventory.Projects, options.IncludeExternalDependencies, options.MaxNodes),
            CodebaseDiagramMode.ApiSequence or CodebaseDiagramMode.ApiEndpoints => EmitOpenApi(header, inventory.OpenApi, resolved),
            _ => CodebaseMermaidEmitter.EmitFolder(header, folderName, inventory.Files, options.MaxNodes)
        };

        warnings.AddRange(emitted.Warnings);
        var stats = new CodebaseScanStats(filesScanned, scan.FilesSkipped, scan.DirectoriesSkipped, emitted.NodeCount, emitted.EdgeCount, scan.Truncated, stopwatch.Elapsed);
        var inputs = ContributingInputs(scan, resolved, inventory);
        var inputsHash = ImportMetadataService.ComputeInputsHash(inputs);
        var inputFiles = inputs.Select(i => i.RelativePath).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToList();

        if (emitted.IsEmpty)
        {
            return new CodebaseGenerationResult(false, string.Empty, resolved, stats, DistinctWarnings(warnings), EmptyMessage(resolved))
            {
                InputsHash = inputsHash,
                InputFiles = inputFiles
            };
        }

        var text = emitted.Text;
        if (options.EmbedImportMetadata)
        {
            var metadataLine = ImportMetadataService.Format(ImportMetadataService.FromOptions(options, resolved, inputsHash));
            var firstBreak = text.IndexOf('\n');
            text = firstBreak < 0 ? text + "\n" + metadataLine + "\n" : text.Substring(0, firstBreak + 1) + metadataLine + "\n" + text.Substring(firstBreak + 1);
        }

        return new CodebaseGenerationResult(true, text, resolved, stats, isNewMode ? DistinctWarnings(warnings) : warnings, null)
        {
            InputsHash = inputsHash,
            InputFiles = inputFiles
        };
    }

    /// <summary>
    /// v2.0: walks <paramref name="options"/>' folder (or file) without parsing sources, for the
    /// dialog's "Found: …" line. OpenAPI candidates (.json/.yaml/.yml) are sniffed (first 4 KB rule).
    /// Cancelling throws <see cref="OperationCanceledException"/>; other failures give <see cref="CodebaseDetectedInputs.Empty"/>.
    /// </summary>
    public Task<CodebaseDetectedInputs> DetectInputsAsync(CodebaseGenerationOptions options, CancellationToken ct = default)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        return Task.Run(() =>
        {
            var probe = options with { Mode = CodebaseDiagramMode.Auto };
            var root = probe.RootPath?.Trim() ?? string.Empty;
            var fileSource = _fileSource;
            var single = string.IsNullOrWhiteSpace(probe.SourceFile) ? null : new SingleFileCodebaseFileSource(probe.SourceFile!.Trim(), _fileSource);
            if (single != null)
            {
                if (!single.IsSupported) return CodebaseDetectedInputs.Empty;
                root = single.Root;
                fileSource = single;
            }

            if (root.Length == 0) return CodebaseDetectedInputs.Empty;
            var scan = new ScanState { CountOnly = true };
            try
            {
                Scan(root, probe, scan, fileSource, single != null, null, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
            {
                return CodebaseDetectedInputs.Empty;
            }

            int Count(CodebaseSourceKind kind) => scan.KindCounts.TryGetValue(kind, out var n) ? n : 0;
            return new CodebaseDetectedInputs(Count(CodebaseSourceKind.CSharp), Count(CodebaseSourceKind.JavaScript), Count(CodebaseSourceKind.Python),
                Count(CodebaseSourceKind.Sql), Count(CodebaseSourceKind.Prisma), Count(CodebaseSourceKind.Solution), Count(CodebaseSourceKind.CsProject),
                scan.OpenApiSpecs.Count, scan.Truncated);
        }, ct);
    }

    private static CodebaseEmitResult EmitOpenApi(string header, OpenApiModel? model, CodebaseDiagramMode mode)
    {
        var warnings = new List<string>();
        if (model == null || model.Operations.Count == 0) return new CodebaseEmitResult(string.Empty, 0, 0, warnings, true);

        IReadOnlyList<string> body;
        try
        {
            body = mode == CodebaseDiagramMode.ApiSequence ? OpenApiMermaidEmitter.EmitSequence(model, warnings) : OpenApiMermaidEmitter.EmitEndpoints(model, warnings);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add("The OpenAPI diagram couldn't be drawn: " + ex.Message);
            return new CodebaseEmitResult(string.Empty, 0, 0, warnings, true);
        }

        var lines = (body ?? Array.Empty<string>()).Select(l => (l ?? string.Empty).Replace("\r", string.Empty).Replace("\n", " ")).ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count <= 1) return new CodebaseEmitResult(string.Empty, 0, 0, warnings, true);

        var sb = new StringBuilder();
        sb.Append(header).Append('\n');
        foreach (var line in lines) sb.Append(line).Append('\n');
        var operations = mode == CodebaseDiagramMode.ApiSequence ? System.Math.Min(model.Operations.Count, OpenApiMermaidEmitter.MaxSequenceOperations) : model.Operations.Count;
        return new CodebaseEmitResult(sb.ToString(), operations, operations, warnings, false);
    }

    private static List<string> DistinctWarnings(List<string> warnings) => warnings.Distinct(StringComparer.Ordinal).ToList();

    /// <summary>(path, content hash) of the files the resolved mode depends on (folder mode: every walked file, no content).</summary>
    private static List<(string RelativePath, string? ContentSha256)> ContributingInputs(ScanState scan, CodebaseDiagramMode mode, CodebaseInventory inventory)
    {
        bool Contributes(CodebaseSourceKind kind) => mode switch
        {
            CodebaseDiagramMode.ErDiagram => kind is CodebaseSourceKind.Prisma or CodebaseSourceKind.Sql,
            CodebaseDiagramMode.ClassDiagram => kind is CodebaseSourceKind.CSharp or CodebaseSourceKind.JavaScript or CodebaseSourceKind.Python,
            CodebaseDiagramMode.DependencyGraph => kind is CodebaseSourceKind.CSharp or CodebaseSourceKind.JavaScript or CodebaseSourceKind.Python or CodebaseSourceKind.TsConfig,
            CodebaseDiagramMode.ProjectDependencies => kind is CodebaseSourceKind.Solution or CodebaseSourceKind.CsProject,
            _ => false
        };

        if (mode == CodebaseDiagramMode.FolderArchitecture)
        {
            return scan.Files.Select(f => (f, (string?)null)).ToList();
        }

        if (mode is CodebaseDiagramMode.ApiSequence or CodebaseDiagramMode.ApiEndpoints)
        {
            return scan.ContentHashes.Where(h => h.Kind == CodebaseSourceKind.OpenApi && string.Equals(h.Path, inventory.OpenApiFile, StringComparison.Ordinal))
                .Select(h => (h.Path, (string?)h.Hash)).ToList();
        }

        return scan.ContentHashes.Where(h => Contributes(h.Kind)).Select(h => (h.Path, (string?)h.Hash)).ToList();
    }

    private void Scan(string root, CodebaseGenerationOptions options, ScanState scan, ICodebaseFileSource fileSource, bool singleFile,
                      IProgress<CodebaseScanProgress>? progress, CancellationToken ct)
    {
        var matcher = options.RespectGitIgnore && !singleFile
            ? GitIgnoreMatcher.ForFileSource(root, fileSource, ignoreCase: OperatingSystem.IsWindows())
            : null;
        var mode = options.Mode;
        var readSources = !scan.CountOnly && mode is not (CodebaseDiagramMode.FolderArchitecture or CodebaseDiagramMode.ProjectDependencies
            or CodebaseDiagramMode.ApiSequence or CodebaseDiagramMode.ApiEndpoints);
        var readProjects = mode is CodebaseDiagramMode.Auto or CodebaseDiagramMode.ProjectDependencies;
        var readOpenApi = mode is CodebaseDiagramMode.Auto or CodebaseDiagramMode.ApiSequence or CodebaseDiagramMode.ApiEndpoints;

        bool Include(string relativePath, bool isDirectory)
        {
            ct.ThrowIfCancellationRequested();
            if (isDirectory && IsSkippedDirectoryName(LastSegment(relativePath)))
            {
                scan.DirectoriesSkipped++;
                return false;
            }

            if (matcher != null && matcher.IsIgnored(relativePath, isDirectory))
            {
                if (isDirectory) scan.DirectoriesSkipped++;
                else scan.FilesSkipped++;
                return false;
            }

            return true;
        }

        string? lastPath = null;
        var nextProgress = ProgressInterval;
        foreach (var entry in fileSource.Enumerate(root, Include, options.MaxDepth, ct))
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsDirectory) continue;

            if (scan.FilesTaken >= options.MaxFiles)
            {
                scan.Truncated = true;
                break;
            }

            scan.FilesTaken++;
            var relativePath = entry.RelativePath.Replace('\\', '/');
            lastPath = relativePath;
            scan.Files.Add(relativePath);

            var kind = CodebaseSourceFile.Classify(relativePath);
            if (scan.CountOnly && kind != CodebaseSourceKind.None) scan.CountKind(kind);
            if (readSources && kind != CodebaseSourceKind.None)
            {
                var text = fileSource.ReadText(entry.FullPath, options.MaxFileBytes);
                if (text == null)
                {
                    scan.FilesSkipped++;
                    scan.UnreadableFiles++;
                }
                else
                {
                    scan.Sources.Add(CodebaseSourceFile.Parse(relativePath, kind, text));
                    scan.ContentHashes.Add((relativePath, kind, ImportMetadataService.Sha256Hex(text)));
                    if (singleFile) scan.SingleFileRead = true;
                }
            }
            else if (kind == CodebaseSourceKind.None)
            {
                // v2.0 side list (C8): never touches FilesScanned / FilesSkipped.
                var extended = CodebaseSourceFile.ClassifyExtended(relativePath);
                if (scan.CountOnly && extended is CodebaseSourceKind.Solution or CodebaseSourceKind.CsProject) scan.CountKind(extended);
                var wanted = (readProjects && extended is CodebaseSourceKind.Solution or CodebaseSourceKind.CsProject)
                             || (readOpenApi && extended == CodebaseSourceKind.OpenApi && scan.OpenApiCandidatesRead < MaxOpenApiCandidates);
                if (wanted && !(scan.CountOnly && extended != CodebaseSourceKind.OpenApi))
                {
                    var limit = extended == CodebaseSourceKind.OpenApi ? System.Math.Min(options.MaxFileBytes, MaxOpenApiBytes) : System.Math.Min(options.MaxFileBytes, MaxProjectFileBytes);
                    if (extended == CodebaseSourceKind.OpenApi) scan.OpenApiCandidatesRead++;
                    var text = fileSource.ReadText(entry.FullPath, limit);
                    if (text != null)
                    {
                        if (singleFile) scan.SingleFileRead = true;
                        if (extended == CodebaseSourceKind.OpenApi)
                        {
                            var detection = OpenApiModelReader.Detect(text);
                            if (detection == OpenApiDetection.OpenApi3)
                            {
                                scan.OpenApiSpecs.Add((relativePath, scan.CountOnly ? string.Empty : text));
                                if (!scan.CountOnly) scan.ContentHashes.Add((relativePath, CodebaseSourceKind.OpenApi, ImportMetadataService.Sha256Hex(text)));
                            }
                            else if (detection == OpenApiDetection.Swagger2)
                            {
                                scan.SideWarnings.Add($"{relativePath}: Swagger 2.0 is not supported; convert to OpenAPI 3");
                            }
                            else if (singleFile)
                            {
                                scan.SideWarnings.Add($"{relativePath}: not an OpenAPI 3 specification");
                            }
                        }
                        else
                        {
                            // A single .csproj keeps its ancestor folders so "..\Lib\Lib.csproj" references stay drawable
                            // (they are only named, never read).
                            var parsePath = singleFile && extended == CodebaseSourceKind.CsProject ? AncestorRelativePath(entry.FullPath, 8) : relativePath;
                            scan.ProjectFiles.Add((parsePath, text));
                            scan.ContentHashes.Add((relativePath, extended, ImportMetadataService.Sha256Hex(text)));
                        }
                    }
                }
            }

            if (scan.FilesScanned >= nextProgress)
            {
                nextProgress = scan.FilesScanned + ProgressInterval;
                progress?.Report(new CodebaseScanProgress(scan.FilesScanned, relativePath));
            }
        }

        // Single-file .sln/.slnx: also read the listed project files (inside the solution's folder).
        if (singleFile && readProjects && !scan.CountOnly)
        {
            foreach (var (slnPath, slnText) in scan.ProjectFiles.Where(f => CodebaseProjectParsers.IsSolutionFile(f.RelativePath)).ToList())
            {
                foreach (var project in CodebaseProjectParsers.ParseSolutionFile(slnText, slnPath).Projects.Take(options.MaxFiles))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!CodebaseProjectParsers.IsProjectFile(project.RootRelativePath)) continue;
                    if (scan.ProjectFiles.Any(f => string.Equals(f.RelativePath, project.RootRelativePath, StringComparison.OrdinalIgnoreCase))) continue;
                    var text = _fileSource.ReadText(CombinePath(root, project.RootRelativePath), System.Math.Min(options.MaxFileBytes, MaxProjectFileBytes));
                    if (text == null) continue;
                    scan.ProjectFiles.Add((project.RootRelativePath, text));
                    scan.ContentHashes.Add((project.RootRelativePath, CodebaseSourceKind.CsProject, ImportMetadataService.Sha256Hex(text)));
                }
            }
        }

        progress?.Report(new CodebaseScanProgress(scan.FilesScanned, lastPath));
    }

    /// <summary>The last <paramref name="folders"/> folders plus the file name of <paramref name="fullPath"/>, '/'-separated (no root, no drive).</summary>
    private static string AncestorRelativePath(string fullPath, int folders)
    {
        var parts = fullPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !(p.Length == 2 && p[1] == ':')).ToList();
        return string.Join("/", parts.Skip(System.Math.Max(0, parts.Count - folders - 1)));
    }

    /// <summary>OpenAPI candidates (.json/.yaml/.yml) read per scan, and their byte cap (spec §8.2: YAML 2 MB).</summary>
    private const int MaxOpenApiCandidates = 200;
    private const long MaxOpenApiBytes = 2L * 1024 * 1024;
    private const long MaxProjectFileBytes = 4L * 1024 * 1024;

    private static CodebaseInventory BuildInventory(ScanState scan, CodebaseGenerationOptions options, List<string> warnings, List<string> sideWarnings, CancellationToken ct)
    {
        // Merge in path order so the result never depends on enumeration order.
        var sources = scan.Sources.OrderBy(s => s.RelativePath, StringComparer.Ordinal).ToList();
        var files = scan.Files.Distinct(StringComparer.Ordinal).OrderBy(f => f, StringComparer.Ordinal).ToList();

        var schema = CodebaseSchemaParsers.BuildErModel(sources);
        ct.ThrowIfCancellationRequested();
        var types = CodebaseTypeParsers.BuildTypeModel(sources);
        ct.ThrowIfCancellationRequested();
        var dependencies = CodebaseImportParsers.BuildDependencyModel(sources, files, options.IncludeExternalDependencies);
        warnings.AddRange(dependencies.Warnings);

        // v2.0 side list: projects and OpenAPI (their warnings only surface for the new modes).
        sideWarnings.AddRange(scan.SideWarnings);
        var projects = scan.ProjectFiles.Count == 0 ? new ProjectModel() : CodebaseProjectParsers.BuildProjectModel(scan.ProjectFiles);
        sideWarnings.AddRange(projects.Warnings);
        ct.ThrowIfCancellationRequested();

        OpenApiModel? openApi = null;
        string? openApiFile = null;
        var specs = scan.OpenApiSpecs.OrderBy(s => s.RelativePath, StringComparer.Ordinal).ToList();
        foreach (var (path, text) in specs)
        {
            ct.ThrowIfCancellationRequested();
            OpenApiModel? model;
            IReadOnlyList<string> readWarnings;
            try
            {
                model = OpenApiModelReader.TryReadText(text, out readWarnings);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                sideWarnings.Add($"{path}: couldn't read the OpenAPI specification ({ex.Message})");
                continue;
            }

            foreach (var w in readWarnings ?? Array.Empty<string>()) sideWarnings.Add($"{path}: {w}");
            if (model == null) continue;
            foreach (var w in model.Warnings) sideWarnings.Add($"{path}: {w}");
            if (openApi == null || model.Operations.Count > openApi.Operations.Count)
            {
                openApi = model;
                openApiFile = path;
            }
        }

        if (specs.Count > 1 && openApiFile != null)
        {
            sideWarnings.Add($"Found {specs.Count.ToString(CultureInfo.InvariantCulture)} OpenAPI specifications; using {openApiFile}.");
        }

        return new CodebaseInventory(scan.FilesTaken, schema.PrismaModelCount, schema.SqlTableCount, types.Types.Count, types.InheritanceCount, dependencies.InternalEdgeCount)
        {
            Schema = schema,
            Types = types,
            Dependencies = dependencies,
            Files = files,
            Projects = projects,
            ProjectCount = projects.Projects.Count,
            ProjectReferenceCount = projects.Edges.Count,
            OpenApi = openApi,
            OpenApiFile = openApiFile,
            OpenApiOperationCount = openApi?.Operations.Count ?? 0
        };
    }

    /// <summary><c>%% Generated by MermaidDiagram from "shop" (Class Diagram, 214 files)</c>.</summary>
    internal static string BuildHeader(string folderName, CodebaseDiagramMode mode, int fileCount)
    {
        var safeName = folderName.Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ');
        var files = fileCount == 1 ? "1 file" : fileCount.ToString(CultureInfo.InvariantCulture) + " files";
        return $"%% Generated by MermaidDiagram from \"{safeName}\" ({GetDisplayName(mode)}, {files})";
    }

    /// <summary>The folder's own name ("shop" for C:\src\shop\); a drive root keeps its letter.</summary>
    internal static string GetFolderName(string root)
    {
        var trimmed = root.TrimEnd('/', '\\');
        var name = trimmed.Length == 0 ? root : Path.GetFileName(trimmed.Replace('\\', '/').Split('/').Last());
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    private static string EmptyMessage(CodebaseDiagramMode mode) => mode switch
    {
        CodebaseDiagramMode.ErDiagram => "No Prisma models or SQL CREATE TABLE statements were found.",
        CodebaseDiagramMode.ClassDiagram => "No classes, interfaces, records or enums were found.",
        CodebaseDiagramMode.DependencyGraph => "No imports between the scanned files were found.",
        CodebaseDiagramMode.ProjectDependencies => "No .sln, .slnx or .csproj projects were found.",
        CodebaseDiagramMode.ApiSequence or CodebaseDiagramMode.ApiEndpoints => "No OpenAPI 3 specification with operations was found (.json, .yaml or .yml).",
        _ => "The folder has no files to show."
    };

    private static CodebaseGenerationResult Failure(CodebaseDiagramMode mode, string message, TimeSpan elapsed) =>
        new(false, string.Empty, mode, new CodebaseScanStats(0, 0, 0, 0, 0, false, elapsed), Array.Empty<string>(), message);

    private static string LastSegment(string relativePath)
    {
        var path = relativePath.Replace('\\', '/').TrimEnd('/');
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path.Substring(slash + 1);
    }

    private sealed class ScanState
    {
        public bool CountOnly;
        public bool SingleFileRead;
        public int OpenApiCandidatesRead;
        public readonly List<(string RelativePath, string Text)> ProjectFiles = new();
        public readonly List<(string RelativePath, string Text)> OpenApiSpecs = new();
        public readonly List<(string Path, CodebaseSourceKind Kind, string Hash)> ContentHashes = new();
        public readonly List<string> SideWarnings = new();
        public readonly Dictionary<CodebaseSourceKind, int> KindCounts = new();

        public void CountKind(CodebaseSourceKind kind) => KindCounts[kind] = (KindCounts.TryGetValue(kind, out var n) ? n : 0) + 1;

        public int FilesTaken;
        public int FilesSkipped;
        public int UnreadableFiles;
        public int DirectoriesSkipped;
        public bool Truncated;
        public readonly List<string> Files = new();
        public readonly List<CodebaseSourceFile> Sources = new();

        public int FilesScanned => FilesTaken - UnreadableFiles;
    }
}

/// <summary>Which parser family a file belongs to.</summary>
internal enum CodebaseSourceKind { None, Prisma, Sql, CSharp, JavaScript, Python, TsConfig, Solution, CsProject, OpenApi }

/// <summary>One read source file and everything the parsers extracted from it.</summary>
internal sealed class CodebaseSourceFile
{
    private static readonly Dictionary<string, CodebaseSourceKind> KindsByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".prisma"] = CodebaseSourceKind.Prisma,
        [".sql"] = CodebaseSourceKind.Sql,
        [".cs"] = CodebaseSourceKind.CSharp,
        [".ts"] = CodebaseSourceKind.JavaScript,
        [".tsx"] = CodebaseSourceKind.JavaScript,
        [".mts"] = CodebaseSourceKind.JavaScript,
        [".cts"] = CodebaseSourceKind.JavaScript,
        [".js"] = CodebaseSourceKind.JavaScript,
        [".jsx"] = CodebaseSourceKind.JavaScript,
        [".mjs"] = CodebaseSourceKind.JavaScript,
        [".cjs"] = CodebaseSourceKind.JavaScript,
        [".py"] = CodebaseSourceKind.Python,
    };

    private CodebaseSourceFile(string relativePath, CodebaseSourceKind kind)
    {
        RelativePath = relativePath;
        Kind = kind;
    }

    public string RelativePath { get; }
    public CodebaseSourceKind Kind { get; }
    public IReadOnlyList<PrismaModelDecl> PrismaModels { get; private set; } = Array.Empty<PrismaModelDecl>();
    public IReadOnlyList<string> PrismaEnums { get; private set; } = Array.Empty<string>();
    public SqlSchemaFragment? Sql { get; private set; }
    public IReadOnlyList<ParsedType> Types { get; private set; } = Array.Empty<ParsedType>();
    public FileImports? Imports { get; private set; }
    public bool DeclaresPathAliases { get; private set; }

    /// <summary>v2.0: tsconfig/jsconfig <c>compilerOptions.paths</c> (null when none could be read).</summary>
    public TsPathConfig? PathConfig { get; private set; }

    public static CodebaseSourceKind Classify(string relativePath)
    {
        var name = relativePath.Substring(relativePath.LastIndexOf('/') + 1);
        if (name.StartsWith("tsconfig", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return CodebaseSourceKind.TsConfig;
        if (name.Equals("jsconfig.json", StringComparison.OrdinalIgnoreCase)) return CodebaseSourceKind.TsConfig;
        if (name.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase)) return CodebaseSourceKind.None;
        return KindsByExtension.TryGetValue(Path.GetExtension(name), out var kind) ? kind : CodebaseSourceKind.None;
    }

    /// <summary>
    /// v2.0 side-list kinds for files <see cref="Classify"/> maps to None: <c>.sln</c>/<c>.slnx</c> → Solution,
    /// <c>.csproj</c> → CsProject, <c>.json</c>/<c>.yaml</c>/<c>.yml</c> → OpenApi (a candidate; the content decides).
    /// </summary>
    public static CodebaseSourceKind ClassifyExtended(string relativePath)
    {
        if (Classify(relativePath) != CodebaseSourceKind.None) return CodebaseSourceKind.None;
        var name = relativePath.Substring(relativePath.LastIndexOf('/') + 1);
        var extension = Path.GetExtension(name);
        if (extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) || extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase)) return CodebaseSourceKind.Solution;
        if (extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase)) return CodebaseSourceKind.CsProject;
        if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase) || extension.Equals(".yaml", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".yml", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Equals("package.json", StringComparison.OrdinalIgnoreCase) || name.Equals("package-lock.json", StringComparison.OrdinalIgnoreCase)) return CodebaseSourceKind.None;
            return CodebaseSourceKind.OpenApi;
        }

        return CodebaseSourceKind.None;
    }

    public static CodebaseSourceFile Parse(string relativePath, CodebaseSourceKind kind, string text)
    {
        var file = new CodebaseSourceFile(relativePath, kind);
        switch (kind)
        {
            case CodebaseSourceKind.Prisma:
                var prisma = CodebaseSchemaParsers.ParsePrisma(text);
                file.PrismaModels = prisma.Models;
                file.PrismaEnums = prisma.Enums;
                break;
            case CodebaseSourceKind.Sql:
                file.Sql = CodebaseSchemaParsers.ParseSql(text);
                break;
            case CodebaseSourceKind.CSharp:
                file.Types = CodebaseTypeParsers.ParseCSharp(text, relativePath);
                file.Imports = CodebaseImportParsers.ParseCSharp(text);
                break;
            case CodebaseSourceKind.JavaScript:
                file.Types = CodebaseTypeParsers.ParseTypeScript(text, relativePath);
                file.Imports = CodebaseImportParsers.ParseJavaScript(text);
                break;
            case CodebaseSourceKind.Python:
                file.Types = CodebaseTypeParsers.ParsePython(text, relativePath);
                file.Imports = CodebaseImportParsers.ParsePython(text);
                break;
            case CodebaseSourceKind.TsConfig:
                file.DeclaresPathAliases = text.Contains("\"paths\"", StringComparison.Ordinal);
                if (file.DeclaresPathAliases) file.PathConfig = CodebaseImportParsers.ParseTsConfigPaths(text, relativePath);
                break;
        }

        return file;
    }
}
