using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace MermaidDiagramApp.Services;

/// <summary>
/// v2.0 single-file import: an <see cref="ICodebaseFileSource"/> whose walk yields exactly one file
/// (<see cref="FilePath"/>, relative path = its file name, depth 1). Reads go to the inner source
/// (the disk by default), so a <c>.sln</c> can still read the project files it lists.
/// The path is used as given (not normalised), which keeps in-memory test sources working.
/// </summary>
public sealed class SingleFileCodebaseFileSource : ICodebaseFileSource
{
    private readonly ICodebaseFileSource _inner;

    /// <param name="filePath">The file to import (absolute, or as understood by <paramref name="inner"/>).</param>
    /// <param name="inner">Null uses <see cref="PhysicalCodebaseFileSource"/>.</param>
    public SingleFileCodebaseFileSource(string filePath, ICodebaseFileSource? inner = null)
    {
        FilePath = (filePath ?? string.Empty).Trim();
        _inner = inner ?? new PhysicalCodebaseFileSource();
        var slash = System.Math.Max(FilePath.LastIndexOf('/'), FilePath.LastIndexOf('\\'));
        FileName = slash < 0 ? FilePath : FilePath.Substring(slash + 1);
        Root = slash < 0 ? string.Empty : (slash == 0 ? FilePath.Substring(0, 1) : FilePath.Substring(0, slash));
        if (Root.Length == 2 && Root[1] == ':') Root += Path.DirectorySeparatorChar; // "C:" → "C:\"
    }

    /// <summary>The file, as given.</summary>
    public string FilePath { get; }

    /// <summary>Its name: the relative path reported by the walk.</summary>
    public string FileName { get; }

    /// <summary>Its folder (the scan root); empty for a bare file name.</summary>
    public string Root { get; }

    /// <summary>True when the extension is one the importer reads (code, schema, project or OpenAPI candidate).</summary>
    public bool IsSupported => FileName.Length > 0 && IsSupportedFile(FileName);

    /// <summary>Extensions offered by the dialog's file picker.</summary>
    public static IReadOnlyList<string> SupportedExtensions { get; } = Array.AsReadOnly(new[]
    {
        ".cs", ".ts", ".tsx", ".js", ".py", ".sql", ".prisma", ".sln", ".slnx", ".csproj", ".json", ".yaml", ".yml"
    });

    /// <summary>True for files <see cref="CodebaseMermaidGeneratorService"/> can import on their own.</summary>
    public static bool IsSupportedFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var normalized = path.Replace('\\', '/');
        return CodebaseSourceFile.Classify(normalized) is not (CodebaseSourceKind.None or CodebaseSourceKind.TsConfig)
               || CodebaseSourceFile.ClassifyExtended(normalized) != CodebaseSourceKind.None;
    }

    public IEnumerable<CodebaseEntry> Enumerate(string root, Func<string, bool, bool> includeEntry, int maxDepth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (FileName.Length == 0 || includeEntry == null) yield break;
        if (!includeEntry(FileName, false)) yield break;
        yield return new CodebaseEntry(FilePath, FileName, false, 1);
    }

    public string? ReadText(string fullPath, long maxBytes) => _inner.ReadText(fullPath, maxBytes);
}
