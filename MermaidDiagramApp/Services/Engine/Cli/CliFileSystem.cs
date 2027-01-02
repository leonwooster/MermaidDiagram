using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The file system seen by mermaid-diagram-cli. Paths are full paths; implementations never
    /// throw for missing files on reads (null instead). Writes are atomic (temp file + move) and create folders.
    /// </summary>
    public interface ICliFileSystem
    {
        bool FileExists(string path);
        bool DirectoryExists(string path);

        /// <summary>UTF-8 text; null when missing, unreadable or larger than <paramref name="maxBytes"/>.</summary>
        string? ReadAllText(string path, long maxBytes = CliFileSystem.DefaultMaxReadBytes);

        byte[]? ReadAllBytes(string path, long maxBytes = CliFileSystem.DefaultMaxReadBytes);
        void WriteAllText(string path, string text);
        void WriteAllBytes(string path, byte[] data);
        void CreateDirectory(string path);

        /// <summary>Folder walk used by <see cref="WorkspaceExplorerService"/> (gitignore, dot-folder and cap rules live there).</summary>
        ICodebaseFileSource AsCodebaseFileSource();
    }

    /// <summary>Helpers shared by the file-system implementations.</summary>
    public static class CliFileSystem
    {
        /// <summary>5 MB: the git show cap; workspace scans use their own 2 MB cap.</summary>
        public const long DefaultMaxReadBytes = 5L * 1024 * 1024;

        /// <summary>Forward-slash path of <paramref name="fullPath"/> relative to <paramref name="baseFolder"/> (the full path when outside).</summary>
        public static string ToDisplayPath(string fullPath, string baseFolder)
        {
            try
            {
                var relative = Path.GetRelativePath(baseFolder, fullPath);
                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)) return fullPath.Replace('\\', '/');
                return relative.Replace('\\', '/');
            }
            catch (ArgumentException)
            {
                return fullPath.Replace('\\', '/');
            }
        }

        /// <summary>True when <paramref name="path"/> is <paramref name="root"/> or inside it (trailing-separator rule).</summary>
        public static bool IsUnder(string path, string root)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(full, r, comparison) || full.StartsWith(r + Path.DirectorySeparatorChar, comparison);
        }
    }

    /// <summary>The real disk.</summary>
    public sealed class PhysicalCliFileSystem : ICliFileSystem
    {
        public static PhysicalCliFileSystem Instance { get; } = new();

        public bool FileExists(string path) => File.Exists(path);
        public bool DirectoryExists(string path) => Directory.Exists(path);

        public string? ReadAllText(string path, long maxBytes = CliFileSystem.DefaultMaxReadBytes)
        {
            var bytes = ReadAllBytes(path, maxBytes);
            return bytes == null ? null : DecodeUtf8(bytes);
        }

        public byte[]? ReadAllBytes(string path, long maxBytes = CliFileSystem.DefaultMaxReadBytes)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > maxBytes) return null;
                return File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                return null;
            }
        }

        public void WriteAllText(string path, string text) => WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text));

        public void WriteAllBytes(string path, byte[] data)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                File.WriteAllBytes(temp, data);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        public void CreateDirectory(string path) => Directory.CreateDirectory(path);

        public ICodebaseFileSource AsCodebaseFileSource() => new PhysicalCodebaseFileSource();

        internal static string DecodeUtf8(byte[] bytes)
        {
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        }
    }

    /// <summary>
    /// An in-memory file system for tests and dry runs. Keys are normalized with <see cref="Path.GetFullPath(string)"/>
    /// so "/work/a.md" works on Windows (C:\work\a.md) too.
    /// </summary>
    public sealed class InMemoryCliFileSystem : ICliFileSystem
    {
        private readonly Dictionary<string, byte[]> _files;
        private readonly HashSet<string> _folders;
        private readonly StringComparer _comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        public InMemoryCliFileSystem()
        {
            _files = new Dictionary<string, byte[]>(_comparer);
            _folders = new HashSet<string>(_comparer);
        }

        public IReadOnlyCollection<string> Files => _files.Keys.ToList();

        public static string Normalize(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) is { Length: > 0 } p ? p : Path.GetFullPath(path);

        public InMemoryCliFileSystem Add(string path, string text) { WriteAllText(path, text); return this; }

        public bool FileExists(string path) => _files.ContainsKey(Normalize(path));

        public bool DirectoryExists(string path)
        {
            var p = Normalize(path);
            return _folders.Contains(p) || _files.Keys.Any(f => f.StartsWith(p + Path.DirectorySeparatorChar, _comparer == StringComparer.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));
        }

        public string? ReadAllText(string path, long maxBytes = CliFileSystem.DefaultMaxReadBytes)
        {
            var bytes = ReadAllBytes(path, maxBytes);
            return bytes == null ? null : PhysicalCliFileSystem.DecodeUtf8(bytes);
        }

        public byte[]? ReadAllBytes(string path, long maxBytes = CliFileSystem.DefaultMaxReadBytes) =>
            _files.TryGetValue(Normalize(path), out var b) && b.LongLength <= maxBytes ? b : null;

        public void WriteAllText(string path, string text) => WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text));

        public void WriteAllBytes(string path, byte[] data)
        {
            var p = Normalize(path);
            _files[p] = data;
            var folder = Path.GetDirectoryName(p);
            while (!string.IsNullOrEmpty(folder) && _folders.Add(folder)) folder = Path.GetDirectoryName(folder);
        }

        public void CreateDirectory(string path)
        {
            var folder = Normalize(path);
            while (!string.IsNullOrEmpty(folder) && _folders.Add(folder)) folder = Path.GetDirectoryName(folder);
        }

        public ICodebaseFileSource AsCodebaseFileSource() => new Source(this);

        private sealed class Source : ICodebaseFileSource
        {
            private readonly InMemoryCliFileSystem _fs;
            public Source(InMemoryCliFileSystem fs) => _fs = fs;

            public IEnumerable<CodebaseEntry> Enumerate(string root, Func<string, bool, bool> includeEntry, int maxDepth, CancellationToken ct)
            {
                var r = Normalize(root);
                var prefix = r + Path.DirectorySeparatorChar;
                var cmp = _fs._comparer == StringComparer.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                var entries = new SortedDictionary<string, bool>(StringComparer.Ordinal); // relative -> isDirectory
                foreach (var file in _fs._files.Keys)
                {
                    if (!file.StartsWith(prefix, cmp)) continue;
                    var rel = file.Substring(prefix.Length).Replace('\\', '/');
                    var parts = rel.Split('/');
                    for (var i = 1; i < parts.Length; i++) entries[string.Join("/", parts.Take(i))] = true;
                    entries[rel] = false;
                }

                var rejected = new List<string>();
                foreach (var (rel, isDir) in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (rejected.Any(d => rel.StartsWith(d + "/", StringComparison.Ordinal))) continue;
                    var depth = rel.Count(c => c == '/') + 1;
                    if (depth > maxDepth) continue;
                    if (!includeEntry(rel, isDir))
                    {
                        if (isDir) rejected.Add(rel);
                        continue;
                    }

                    yield return new CodebaseEntry(Path.Combine(r, rel.Replace('/', Path.DirectorySeparatorChar)), rel, isDir, depth);
                }
            }

            public string? ReadText(string fullPath, long maxBytes)
            {
                var bytes = _fs.ReadAllBytes(fullPath, maxBytes);
                if (bytes == null) return null;
                for (var i = 0; i < bytes.Length && i < 8192; i++) if (bytes[i] == 0) return null;
                return PhysicalCliFileSystem.DecodeUtf8(bytes);
            }
        }
    }
}
