using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace MermaidDiagramApp.Services;

/// <summary>
/// The real file system behind <see cref="CodebaseMermaidGeneratorService"/>. Walks the folder with
/// an explicit stack, one directory at a time, and prunes skipped directories before they are ever
/// enumerated (so a <c>node_modules</c> tree costs one name check). Reparse points (symlinks,
/// junctions) are never followed, so link cycles can't loop. Unreadable directories are skipped.
/// </summary>
public sealed class PhysicalCodebaseFileSource : ICodebaseFileSource
{
    /// <summary>A file with a NUL byte in its first 8 KB is treated as binary.</summary>
    public const int BinarySniffBytes = 8192;

    public IEnumerable<CodebaseEntry> Enumerate(string root, Func<string, bool, bool> includeEntry, int maxDepth, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("A folder is required.", nameof(root));
        if (includeEntry == null) throw new ArgumentNullException(nameof(includeEntry));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Folder not found: {root}");

        return EnumerateCore(Path.GetFullPath(root), includeEntry, System.Math.Max(1, maxDepth), ct);
    }

    private static IEnumerable<CodebaseEntry> EnumerateCore(string root, Func<string, bool, bool> includeEntry, int maxDepth, CancellationToken ct)
    {
        var stack = new Stack<(string FullPath, string RelativePath, int Depth)>();
        stack.Push((root, string.Empty, 0));

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (directory, relativeDirectory, depth) = stack.Pop();

            List<FileSystemInfo> children;
            try
            {
                children = new DirectoryInfo(directory).EnumerateFileSystemInfos()
                    .OrderBy(info => info.Name, StringComparer.Ordinal)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                System.Diagnostics.Debug.WriteLine($"Skipping unreadable folder '{directory}': {ex.Message}");
                continue;
            }

            var subdirectories = new List<(string, string, int)>();
            foreach (var child in children)
            {
                ct.ThrowIfCancellationRequested();
                if (IsReparsePoint(child)) continue;

                var isDirectory = (child.Attributes & FileAttributes.Directory) != 0;
                var relativePath = relativeDirectory.Length == 0 ? child.Name : relativeDirectory + "/" + child.Name;
                var childDepth = depth + 1;

                // The callback sees every candidate (it counts skips); the name rules apply regardless.
                var include = includeEntry(relativePath, isDirectory);
                if (isDirectory && CodebaseMermaidGeneratorService.IsSkippedDirectoryName(child.Name)) include = false;
                if (!include) continue;

                yield return new CodebaseEntry(child.FullName, relativePath, isDirectory, childDepth);
                if (isDirectory && childDepth < maxDepth)
                {
                    subdirectories.Add((child.FullName, relativePath, childDepth));
                }
            }

            // Reverse push so directories are walked in ordinal order.
            for (var i = subdirectories.Count - 1; i >= 0; i--) stack.Push(subdirectories[i]);
        }
    }

    public string? ReadText(string fullPath, long maxBytes)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists || info.Length > maxBytes || IsReparsePoint(info)) return null;

            var bytes = File.ReadAllBytes(fullPath);
            if (bytes.LongLength > maxBytes) return null;
            return DecodeText(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            System.Diagnostics.Debug.WriteLine($"Skipping unreadable file '{fullPath}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Text with BOM detection (UTF-8 default); null for binary content: a NUL in the first
    /// <see cref="BinarySniffBytes"/> bytes, unless the file starts with a UTF-16/32 BOM.
    /// </summary>
    internal static string? DecodeText(byte[] bytes)
    {
        var hasUnicodeBom = bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF));
        if (!hasUnicodeBom && Array.IndexOf(bytes, (byte)0, 0, System.Math.Min(bytes.Length, BinarySniffBytes)) >= 0) return null;

        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static bool IsReparsePoint(FileSystemInfo info)
    {
        try
        {
            return (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
