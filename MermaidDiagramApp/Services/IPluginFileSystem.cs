using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Minimal file checks the manifest parser needs for entry/asset validation. Implementations must accept
/// both '/' and '\' separators and never throw (missing → false / -1 / null).
/// </summary>
public interface IPluginFileProbe
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    /// <summary>File length in bytes, or -1 when the file doesn't exist or can't be read.</summary>
    long GetLength(string path);

    /// <summary>True for symlinks, junctions and other reparse points (file or folder).</summary>
    bool IsReparsePoint(string path);

    /// <summary>Reads a UTF-8 text file if it is at most <paramref name="maxBytes"/> long; otherwise (or on error) null.</summary>
    string? ReadAllTextLimited(string path, long maxBytes);

    /// <summary>Reads a file if it is at most <paramref name="maxBytes"/> long; otherwise (or on error) null.</summary>
    byte[]? ReadAllBytesLimited(string path, long maxBytes);
}

/// <summary>File access for discovery and hashing (one level at a time, so reparse points are never followed).</summary>
public interface IPluginFileSystem : IPluginFileProbe
{
    /// <summary>Full paths of the direct child folders (empty when missing).</summary>
    IReadOnlyList<string> EnumerateDirectories(string folder);

    /// <summary>Full paths of the direct child files (empty when missing).</summary>
    IReadOnlyList<string> EnumerateFiles(string folder);

    /// <summary>Opens a file for reading. May throw <see cref="IOException"/>.</summary>
    Stream OpenRead(string path);
}

/// <summary>The real file system.</summary>
public sealed class PhysicalPluginFileSystem : IPluginFileSystem
{
    public static PhysicalPluginFileSystem Instance { get; } = new();

    public bool FileExists(string path)
    {
        try { return File.Exists(path); } catch { return false; }
    }

    public bool DirectoryExists(string path)
    {
        try { return Directory.Exists(path); } catch { return false; }
    }

    public long GetLength(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : -1;
        }
        catch
        {
            return -1;
        }
    }

    public bool IsReparsePoint(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (!info.Exists) return false;
            return (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget != null;
        }
        catch
        {
            return false;
        }
    }

    public string? ReadAllTextLimited(string path, long maxBytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > maxBytes) return null;
            using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    public byte[]? ReadAllBytesLimited(string path, long maxBytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > maxBytes) return null;
            var buffer = new byte[stream.Length];
            stream.ReadExactly(buffer);
            return buffer;
        }
        catch
        {
            return null;
        }
    }

    public IReadOnlyList<string> EnumerateDirectories(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    public IReadOnlyList<string> EnumerateFiles(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    public Stream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
}

/// <summary>Path helpers shared by plugin services (separator-agnostic, G3).</summary>
public static class PluginPaths
{
    /// <summary>OrdinalIgnoreCase on Windows, Ordinal elsewhere (same as CrossFileLinkResolverService).</summary>
    public static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Joins a folder and manifest-relative segments using the folder's own separator style.</summary>
    public static string Combine(string folder, IEnumerable<string> segments)
    {
        var separator = folder.Contains('\\') && !folder.Contains('/') ? '\\' : Path.DirectorySeparatorChar;
        var builder = new StringBuilder(folder.TrimEnd('/', '\\'));
        foreach (var segment in segments)
        {
            builder.Append(separator).Append(segment);
        }
        return builder.ToString();
    }

    /// <summary>Last path segment, either separator style.</summary>
    public static string GetName(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        var index = trimmed.LastIndexOfAny(new[] { '/', '\\' });
        return index >= 0 ? trimmed.Substring(index + 1) : trimmed;
    }

    /// <summary>Relative path of <paramref name="path"/> under <paramref name="root"/> with '/' separators, or null if outside.</summary>
    public static string? RelativeTo(string root, string path)
    {
        var r = root.Replace('\\', '/').TrimEnd('/') + "/";
        var p = path.Replace('\\', '/');
        if (!p.StartsWith(r, PathComparison)) return null;
        return p.Substring(r.Length);
    }

    /// <summary>Separator-insensitive equality under the platform comparison.</summary>
    public static bool AreSame(string? left, string? right)
    {
        if (left == null || right == null) return left == right;
        return string.Equals(left.Replace('\\', '/').TrimEnd('/'), right.Replace('\\', '/').TrimEnd('/'), PathComparison);
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it (separator-insensitive).</summary>
    public static bool IsInside(string folder, string path) => AreSame(folder, path) || RelativeTo(folder, path) != null;
}
