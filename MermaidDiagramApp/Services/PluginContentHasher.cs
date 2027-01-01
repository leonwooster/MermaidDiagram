using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MermaidDiagramApp.Services;

/// <summary>One file of a plugin folder: '/'-separated relative path, full path, length.</summary>
public sealed record PluginFileEntry(string RelativePath, string FullPath, long Length);

/// <summary>Result of walking a plugin folder within the discovery caps.</summary>
public sealed record PluginFolderInventory(IReadOnlyList<PluginFileEntry> Files, long TotalBytes, bool ExceedsLimits, string? LimitReason);

/// <summary>
/// Content hash bound to consent (spec §3.5): SHA-256 over, for each file in ordinal-sorted relative path order
/// ('/' separators, '.' folders skipped, reparse points skipped), <c>path \0 length \0 sha256hex(content) \n</c>.
/// Capped by the discovery limits (200 MB, 5,000 files, depth 16). Pure apart from reads through
/// <see cref="IPluginFileSystem"/>; never throws.
/// </summary>
public static class PluginContentHasher
{
    public const long MaxFolderBytes = 200L * 1024 * 1024;
    public const int MaxFiles = 5000;
    public const int MaxDepth = 16;

    /// <summary>Lists the files that take part in the hash; stops early when a cap is exceeded.</summary>
    public static PluginFolderInventory Inventory(IPluginFileSystem files, string folder)
    {
        var list = new List<PluginFileEntry>();
        long total = 0;
        string? reason = null;
        try
        {
            Walk(folder, string.Empty, 0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            reason ??= "The plugin folder couldn't be read.";
        }
        list.Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));
        return new PluginFolderInventory(list, total, reason != null, reason);

        bool Walk(string current, string prefix, int depth)
        {
            if (depth > MaxDepth)
            {
                reason = "The plugin folder is nested more than 16 levels deep.";
                return false;
            }
            foreach (var file in files.EnumerateFiles(current))
            {
                if (files.IsReparsePoint(file)) continue;
                var name = PluginPaths.GetName(file);
                var length = System.Math.Max(0, files.GetLength(file));
                list.Add(new PluginFileEntry(prefix + name, file, length));
                total += length;
                if (list.Count > MaxFiles)
                {
                    reason = "The plugin folder has more than 5,000 files.";
                    return false;
                }
                if (total > MaxFolderBytes)
                {
                    reason = "The plugin folder is larger than 200 MB.";
                    return false;
                }
            }
            foreach (var directory in files.EnumerateDirectories(current))
            {
                var name = PluginPaths.GetName(directory);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                if (files.IsReparsePoint(directory)) continue;
                if (!Walk(directory, prefix + name + "/", depth + 1)) return false;
            }
            return true;
        }
    }

    /// <summary>The lowercase hex hash, or null when the folder exceeds the caps or can't be read.</summary>
    public static string? Compute(IPluginFileSystem files, string folder) =>
        TryCompute(files, folder, out var hash, out _) ? hash : null;

    public static bool TryCompute(IPluginFileSystem files, string folder, out string hash, out string? error)
    {
        hash = string.Empty;
        var inventory = Inventory(files, folder);
        if (inventory.ExceedsLimits)
        {
            error = inventory.LimitReason;
            return false;
        }
        try
        {
            using var outer = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var entry in inventory.Files)
            {
                string contentHash;
                long length;
                using (var stream = files.OpenRead(entry.FullPath))
                using (var sha = SHA256.Create())
                {
                    var counting = new CountingReadStream(stream);
                    contentHash = Convert.ToHexString(sha.ComputeHash(counting)).ToLowerInvariant();
                    length = counting.BytesRead;
                }
                var line = entry.RelativePath + "\0" + length.ToString(CultureInfo.InvariantCulture) + "\0" + contentHash + "\n";
                outer.AppendData(Encoding.UTF8.GetBytes(line));
            }
            hash = Convert.ToHexString(outer.GetHashAndReset()).ToLowerInvariant();
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = "The plugin folder couldn't be read.";
            return false;
        }
    }

    /// <summary>True for a 64-char lowercase hex SHA-256.</summary>
    public static bool IsValidHash(string? hash) =>
        hash != null && hash.Length == 64 && hash.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));

    private sealed class CountingReadStream : System.IO.Stream
    {
        private readonly System.IO.Stream _inner;

        public CountingReadStream(System.IO.Stream inner) => _inner = inner;

        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            BytesRead += read;
            if (BytesRead > MaxFolderBytes) throw new System.IO.IOException("File too large.");
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
