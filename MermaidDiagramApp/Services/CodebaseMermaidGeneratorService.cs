using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
    FolderArchitecture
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
                                              IReadOnlyList<string> Warnings, string? ErrorMessage);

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
    /// with an inheritance relation → Class; ≥ 3 internal import edges → Dependency; else Folder.
    /// </summary>
    public static CodebaseDiagramMode DetectMode(CodebaseInventory inventory)
    {
        if (inventory == null) throw new ArgumentNullException(nameof(inventory));
        if (inventory.PrismaModelCount > 0 || inventory.SqlTableCount >= 2) return CodebaseDiagramMode.ErDiagram;
        if (inventory.TypeCount >= 5 || (inventory.TypeCount >= 3 && inventory.InheritanceRelationCount >= 1)) return CodebaseDiagramMode.ClassDiagram;
        if (inventory.InternalImportEdgeCount >= 3) return CodebaseDiagramMode.DependencyGraph;
        return CodebaseDiagramMode.FolderArchitecture;
    }

    /// <summary>"ER Diagram", "Class Diagram", … for the header line and the dialog ("Auto → Class Diagram").</summary>
    public static string GetDisplayName(CodebaseDiagramMode mode) => mode switch
    {
        CodebaseDiagramMode.ErDiagram => "ER Diagram",
        CodebaseDiagramMode.ClassDiagram => "Class Diagram",
        CodebaseDiagramMode.DependencyGraph => "Dependency Graph",
        CodebaseDiagramMode.FolderArchitecture => "Folder Architecture",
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
        if (root.Length == 0)
        {
            return Failure(options.Mode, "Choose an existing folder.", stopwatch.Elapsed);
        }

        var folderName = GetFolderName(root);
        var scan = new ScanState();
        var warnings = new List<string>();

        try
        {
            Scan(root, options, scan, progress, ct);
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

        if (scan.Truncated)
        {
            warnings.Add($"Stopped after {options.MaxFiles.ToString("N0", CultureInfo.InvariantCulture)} files. Narrow the folder or raise the limit.");
        }

        ct.ThrowIfCancellationRequested();
        var inventory = BuildInventory(scan, options, warnings, ct);
        var resolved = options.Mode == CodebaseDiagramMode.Auto ? DetectMode(inventory) : options.Mode;
        var header = BuildHeader(folderName, resolved, scan.FilesScanned);

        ct.ThrowIfCancellationRequested();
        var emitted = resolved switch
        {
            CodebaseDiagramMode.ErDiagram => CodebaseMermaidEmitter.EmitEr(header, inventory.Schema, options.MaxNodes),
            CodebaseDiagramMode.ClassDiagram => CodebaseMermaidEmitter.EmitClass(header, inventory.Types, options.MaxNodes),
            CodebaseDiagramMode.DependencyGraph => CodebaseMermaidEmitter.EmitDependency(header, inventory.Dependencies, options.MaxNodes),
            _ => CodebaseMermaidEmitter.EmitFolder(header, folderName, inventory.Files, options.MaxNodes)
        };

        warnings.AddRange(emitted.Warnings);
        var stats = new CodebaseScanStats(scan.FilesScanned, scan.FilesSkipped, scan.DirectoriesSkipped, emitted.NodeCount, emitted.EdgeCount, scan.Truncated, stopwatch.Elapsed);

        if (emitted.IsEmpty)
        {
            return new CodebaseGenerationResult(false, string.Empty, resolved, stats, warnings, EmptyMessage(resolved));
        }

        return new CodebaseGenerationResult(true, emitted.Text, resolved, stats, warnings, null);
    }

    private void Scan(string root, CodebaseGenerationOptions options, ScanState scan, IProgress<CodebaseScanProgress>? progress, CancellationToken ct)
    {
        var matcher = options.RespectGitIgnore
            ? GitIgnoreMatcher.ForFileSource(root, _fileSource, ignoreCase: OperatingSystem.IsWindows())
            : null;
        var readSources = options.Mode != CodebaseDiagramMode.FolderArchitecture;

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
        foreach (var entry in _fileSource.Enumerate(root, Include, options.MaxDepth, ct))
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
            if (readSources && kind != CodebaseSourceKind.None)
            {
                var text = _fileSource.ReadText(entry.FullPath, options.MaxFileBytes);
                if (text == null)
                {
                    scan.FilesSkipped++;
                    scan.UnreadableFiles++;
                }
                else
                {
                    scan.Sources.Add(CodebaseSourceFile.Parse(relativePath, kind, text));
                }
            }

            if (scan.FilesScanned >= nextProgress)
            {
                nextProgress = scan.FilesScanned + ProgressInterval;
                progress?.Report(new CodebaseScanProgress(scan.FilesScanned, relativePath));
            }
        }

        progress?.Report(new CodebaseScanProgress(scan.FilesScanned, lastPath));
    }

    private static CodebaseInventory BuildInventory(ScanState scan, CodebaseGenerationOptions options, List<string> warnings, CancellationToken ct)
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

        return new CodebaseInventory(scan.FilesTaken, schema.PrismaModelCount, schema.SqlTableCount, types.Types.Count, types.InheritanceCount, dependencies.InternalEdgeCount)
        {
            Schema = schema,
            Types = types,
            Dependencies = dependencies,
            Files = files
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
internal enum CodebaseSourceKind { None, Prisma, Sql, CSharp, JavaScript, Python, TsConfig }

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

    public static CodebaseSourceKind Classify(string relativePath)
    {
        var name = relativePath.Substring(relativePath.LastIndexOf('/') + 1);
        if (name.StartsWith("tsconfig", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return CodebaseSourceKind.TsConfig;
        if (name.Equals("jsconfig.json", StringComparison.OrdinalIgnoreCase)) return CodebaseSourceKind.TsConfig;
        if (name.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase)) return CodebaseSourceKind.None;
        return KindsByExtension.TryGetValue(Path.GetExtension(name), out var kind) ? kind : CodebaseSourceKind.None;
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
                break;
        }

        return file;
    }
}
