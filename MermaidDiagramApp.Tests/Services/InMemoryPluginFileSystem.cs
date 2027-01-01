using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// In-memory <see cref="IPluginFileSystem"/> for plugin tests. Paths are separator-insensitive ('/' and '\'
/// are the same) and case-sensitive, so both <c>/data/plugins/x</c> and <c>C:\data\plugins\x</c> roots work on
/// every OS (G3). Folders are implied by files; empty folders can be added with <see cref="AddFolder"/>.
/// </summary>
public sealed class InMemoryPluginFileSystem : IPluginFileSystem
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _folders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reparsePoints = new(StringComparer.Ordinal);

    /// <summary>Number of <see cref="OpenRead"/> calls (for laziness assertions).</summary>
    public int OpenReadCount { get; private set; }

    /// <summary>Paths passed to <see cref="ReadAllTextLimited"/>.</summary>
    public List<string> TextReads { get; } = new();

    public static string Key(string path) => path.Replace('\\', '/').TrimEnd('/');

    public InMemoryPluginFileSystem AddFile(string path, string text) => AddFile(path, Encoding.UTF8.GetBytes(text));

    public InMemoryPluginFileSystem AddFile(string path, byte[] bytes)
    {
        var key = Key(path);
        _files[key] = bytes;
        AddParents(key);
        return this;
    }

    /// <summary>Adds a file of <paramref name="length"/> zero bytes (size-limit tests).</summary>
    public InMemoryPluginFileSystem AddFileOfSize(string path, long length) => AddFile(path, new byte[length]);

    public InMemoryPluginFileSystem AddFolder(string path)
    {
        var key = Key(path);
        _folders.Add(key);
        AddParents(key);
        return this;
    }

    /// <summary>Marks a file or folder as a symlink/junction.</summary>
    public InMemoryPluginFileSystem MarkReparsePoint(string path)
    {
        var key = Key(path);
        _reparsePoints.Add(key);
        if (!_files.ContainsKey(key)) AddFolder(path);
        return this;
    }

    public void Remove(string path)
    {
        var key = Key(path);
        _files.Remove(key);
        _folders.Remove(key);
        foreach (var f in _files.Keys.Where(k => k.StartsWith(key + "/", StringComparison.Ordinal)).ToList()) _files.Remove(f);
        foreach (var f in _folders.Where(k => k.StartsWith(key + "/", StringComparison.Ordinal)).ToList()) _folders.Remove(f);
    }

    private void AddParents(string key)
    {
        var index = key.LastIndexOf('/');
        while (index > 0)
        {
            var parent = key.Substring(0, index);
            if (parent.EndsWith(":", StringComparison.Ordinal)) break; // "C:"
            _folders.Add(parent);
            index = parent.LastIndexOf('/');
        }
    }

    public bool FileExists(string path) => _files.ContainsKey(Key(path));

    public bool DirectoryExists(string path) => _folders.Contains(Key(path));

    public long GetLength(string path) => _files.TryGetValue(Key(path), out var bytes) ? bytes.LongLength : -1;

    public bool IsReparsePoint(string path) => _reparsePoints.Contains(Key(path));

    public string? ReadAllTextLimited(string path, long maxBytes)
    {
        TextReads.Add(path);
        if (!_files.TryGetValue(Key(path), out var bytes) || bytes.LongLength > maxBytes) return null;
        return new UTF8Encoding(false).GetString(bytes).TrimStart('\uFEFF');
    }

    public byte[]? ReadAllBytesLimited(string path, long maxBytes) =>
        _files.TryGetValue(Key(path), out var bytes) && bytes.LongLength <= maxBytes ? bytes.ToArray() : null;

    public IReadOnlyList<string> EnumerateDirectories(string folder)
    {
        var prefix = Key(folder) + "/";
        return _folders
            .Where(f => f.StartsWith(prefix, StringComparison.Ordinal) && f.IndexOf('/', prefix.Length) < 0)
            .Select(f => Join(folder, f.Substring(prefix.Length)))
            .ToList();
    }

    public IReadOnlyList<string> EnumerateFiles(string folder)
    {
        var prefix = Key(folder) + "/";
        return _files.Keys
            .Where(f => f.StartsWith(prefix, StringComparison.Ordinal) && f.IndexOf('/', prefix.Length) < 0)
            .Select(f => Join(folder, f.Substring(prefix.Length)))
            .ToList();
    }

    public Stream OpenRead(string path)
    {
        OpenReadCount++;
        if (!_files.TryGetValue(Key(path), out var bytes)) throw new FileNotFoundException(path);
        return new MemoryStream(bytes, writable: false);
    }

    /// <summary>Joins in the folder's own separator style.</summary>
    private static string Join(string folder, string name)
    {
        var separator = folder.Contains('\\') && !folder.Contains('/') ? '\\' : '/';
        return folder.TrimEnd('/', '\\') + separator + name;
    }
}
