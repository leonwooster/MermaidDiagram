using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 "Local Versions" (C3): per-file snapshots kept under the data folder
    /// (<c>GetDataFile("diagram-versions")</c> on the host). Layout: <c>&lt;root&gt;/&lt;fileKey&gt;/index.json</c>
    /// (<c>{"v":1,"path":…,"entries":[…]}</c>) plus one <c>&lt;id&gt;.txt</c> per version. Writes are atomic
    /// (temp file + move). A corrupt index is renamed <c>.bad-&lt;ticks&gt;</c> and rebuilt from the file names.
    /// Not thread-safe across processes; the host serializes calls.
    /// </summary>
    public sealed class LocalVersionStore
    {
        public const string FolderName = "diagram-versions";
        public const string IndexFileName = "index.json";
        public const int MaxLabelLength = 200;
        public const int MaxTextBytes = 5 * 1024 * 1024;

        private static readonly Regex IdPattern = new(@"^[0-9]{8}T[0-9]{9}Z-[0-9a-f]{12}(?:-[0-9]{1,4})?\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly string _root;
        private readonly TimeProvider _clock;
        private readonly LocalVersionRetention _retention;
        private readonly object _gate = new();

        public LocalVersionStore(string rootFolder, TimeProvider? clock = null, LocalVersionRetention? retention = null)
        {
            if (string.IsNullOrWhiteSpace(rootFolder)) throw new ArgumentException("A root folder is required.", nameof(rootFolder));
            _root = Path.GetFullPath(rootFolder);
            _clock = clock ?? TimeProvider.System;
            _retention = retention ?? new LocalVersionRetention();
        }

        public string RootFolder => _root;

        /// <summary>First 16 hex of SHA-256 of the normalized full path (lower-cased on Windows).</summary>
        public static string GetFileKey(string fullPath) => GetFileKey(fullPath, OperatingSystem.IsWindows());

        internal static string GetFileKey(string fullPath, bool caseInsensitive)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) throw new ArgumentException("A path is required.", nameof(fullPath));
            var normalized = Path.GetFullPath(fullPath);
            normalized = Path.TrimEndingDirectorySeparator(normalized);
            if (caseInsensitive) normalized = normalized.ToLowerInvariant();
            return Sha256Hex(Encoding.UTF8.GetBytes(normalized)).Substring(0, 16);
        }

        /// <summary>True for ids this store creates (used to refuse path tricks in <see cref="Read"/>/<see cref="Delete"/>).</summary>
        public static bool IsValidId(string? id) => id != null && IdPattern.IsMatch(id);

        /// <summary>
        /// Saves <paramref name="text"/> as a new version. Returns null (nothing written) when it equals the newest
        /// version (same SHA-256) or exceeds <see cref="MaxTextBytes"/>. Applies the per-file count limit afterwards.
        /// </summary>
        public LocalVersionEntry? Capture(string fullPath, string text, LocalVersionReason reason, string? label = null)
        {
            text ??= string.Empty;
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length > MaxTextBytes) return null;
            var hash = Sha256Hex(bytes);

            lock (_gate)
            {
                var key = GetFileKey(fullPath);
                var folder = Path.Combine(_root, key);
                var index = LoadIndex(folder, fullPath);
                var newest = index.Entries.OrderByDescending(e => e.SavedUtc).ThenByDescending(e => e.Id, StringComparer.Ordinal).FirstOrDefault();
                if (newest != null && string.Equals(newest.Sha256, hash, StringComparison.Ordinal)) return null;

                Directory.CreateDirectory(folder);
                var now = _clock.GetUtcNow().ToUniversalTime();
                var baseId = now.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture) + "-" + hash.Substring(0, 12);
                var id = baseId;
                for (var n = 2; File.Exists(Path.Combine(folder, id + ".txt")) || index.Entries.Any(e => e.Id == id); n++) id = baseId + "-" + n.ToString(CultureInfo.InvariantCulture);

                WriteAtomic(Path.Combine(folder, id + ".txt"), bytes);
                var entry = new LocalVersionEntry(id, key, TruncateToMilliseconds(now), hash, bytes.Length, reason, CleanLabel(label));
                index.Entries.Add(entry);
                index.Path = Path.GetFullPath(fullPath);

                // Count limit for this file right away (age/total bytes in Prune)
                foreach (var old in OldestFirst(index.Entries).Take(System.Math.Max(0, index.Entries.Count - System.Math.Max(1, _retention.MaxPerFile))).ToList())
                {
                    RemoveEntry(folder, index, old);
                }

                SaveIndex(folder, index);
                return entry;
            }
        }

        /// <summary>Versions of <paramref name="fullPath"/>, newest first.</summary>
        public IReadOnlyList<LocalVersionEntry> List(string fullPath)
        {
            lock (_gate)
            {
                var folder = Path.Combine(_root, GetFileKey(fullPath));
                if (!Directory.Exists(folder)) return Array.Empty<LocalVersionEntry>();
                var index = LoadIndex(folder, fullPath);
                return index.Entries.OrderByDescending(e => e.SavedUtc).ThenByDescending(e => e.Id, StringComparer.Ordinal).ToList();
            }
        }

        /// <summary>Text of a version; null for unknown/invalid ids or a missing file.</summary>
        public string? Read(string fullPath, string id)
        {
            if (!IsValidId(id)) return null;
            var file = Path.Combine(_root, GetFileKey(fullPath), id + ".txt");
            try
            {
                return File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Deletes one version; false when it doesn't exist.</summary>
        public bool Delete(string fullPath, string id)
        {
            if (!IsValidId(id)) return false;
            lock (_gate)
            {
                var folder = Path.Combine(_root, GetFileKey(fullPath));
                if (!Directory.Exists(folder)) return false;
                var index = LoadIndex(folder, fullPath);
                var entry = index.Entries.FirstOrDefault(e => e.Id == id);
                if (entry == null) return false;
                RemoveEntry(folder, index, entry);
                SaveIndex(folder, index);
                return true;
            }
        }

        /// <summary>Deletes every version of <paramref name="fullPath"/>; returns how many were removed.</summary>
        public int Clear(string fullPath)
        {
            lock (_gate)
            {
                var folder = Path.Combine(_root, GetFileKey(fullPath));
                if (!Directory.Exists(folder)) return 0;
                var count = LoadIndex(folder, fullPath).Entries.Count;
                TryDeleteDirectory(folder);
                return count;
            }
        }

        /// <summary>
        /// Applies <see cref="LocalVersionRetention"/> over every file: versions older than MaxAgeDays, beyond MaxPerFile,
        /// then the globally oldest until the total is within MaxTotalBytes. The newest version of each file is kept.
        /// Returns the number of versions removed.
        /// </summary>
        public int Prune()
        {
            lock (_gate)
            {
                if (!Directory.Exists(_root)) return 0;
                var removed = 0;
                var cutoff = _clock.GetUtcNow().ToUniversalTime().AddDays(-System.Math.Max(0, _retention.MaxAgeDays));
                var indexes = new List<(string Folder, IndexData Index)>();

                foreach (var folder in Directory.EnumerateDirectories(_root).OrderBy(f => f, StringComparer.Ordinal))
                {
                    var index = LoadIndex(folder, null);
                    var newest = NewestFirst(index.Entries).FirstOrDefault();
                    foreach (var entry in OldestFirst(index.Entries).ToList())
                    {
                        if (entry == newest) continue;
                        var tooMany = index.Entries.Count > System.Math.Max(1, _retention.MaxPerFile);
                        if (entry.SavedUtc < cutoff || tooMany)
                        {
                            RemoveEntry(folder, index, entry);
                            removed++;
                        }
                    }

                    indexes.Add((folder, index));
                }

                long total = indexes.Sum(i => i.Index.Entries.Sum(e => (long)e.Bytes));
                if (total > _retention.MaxTotalBytes)
                {
                    var candidates = indexes
                        .SelectMany(i => i.Index.Entries.Where(e => e != NewestFirst(i.Index.Entries).First()).Select(e => (i.Folder, i.Index, Entry: e)))
                        .OrderBy(c => c.Entry.SavedUtc).ThenBy(c => c.Entry.Id, StringComparer.Ordinal)
                        .ToList();
                    foreach (var c in candidates)
                    {
                        if (total <= _retention.MaxTotalBytes) break;
                        RemoveEntry(c.Folder, c.Index, c.Entry);
                        total -= c.Entry.Bytes;
                        removed++;
                    }
                }

                foreach (var (folder, index) in indexes)
                {
                    if (index.Entries.Count == 0) TryDeleteDirectory(folder);
                    else if (index.Dirty) SaveIndex(folder, index);
                }

                return removed;
            }
        }

        #region Index

        private sealed class IndexData
        {
            public string? Path { get; set; }
            public List<LocalVersionEntry> Entries { get; } = new();
            public bool Dirty { get; set; }
        }

        private static IEnumerable<LocalVersionEntry> OldestFirst(IEnumerable<LocalVersionEntry> entries) =>
            entries.OrderBy(e => e.SavedUtc).ThenBy(e => e.Id, StringComparer.Ordinal);

        private static IEnumerable<LocalVersionEntry> NewestFirst(IEnumerable<LocalVersionEntry> entries) =>
            entries.OrderByDescending(e => e.SavedUtc).ThenByDescending(e => e.Id, StringComparer.Ordinal);

        private static void RemoveEntry(string folder, IndexData index, LocalVersionEntry entry)
        {
            index.Entries.Remove(entry);
            index.Dirty = true;
            try
            {
                File.Delete(Path.Combine(folder, entry.Id + ".txt"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Local version file not deleted: {ex.Message}");
            }
        }

        private IndexData LoadIndex(string folder, string? fullPath)
        {
            var indexFile = Path.Combine(folder, IndexFileName);
            var data = new IndexData { Path = fullPath == null ? null : Path.GetFullPath(fullPath) };
            if (!File.Exists(indexFile))
            {
                if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.txt").Any()) return Rebuild(folder, data);
                return data;
            }

            try
            {
                var bytes = File.ReadAllBytes(indexFile);
                using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || v.GetInt32() != 1
                    || !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                {
                    throw new JsonException("Unsupported index.");
                }

                if (root.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String) data.Path ??= p.GetString();
                var key = System.IO.Path.GetFileName(folder);
                foreach (var e in entries.EnumerateArray())
                {
                    var id = e.GetProperty("id").GetString();
                    if (!IsValidId(id)) continue;
                    var saved = DateTimeOffset.Parse(e.GetProperty("savedUtc").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                    var sha = e.GetProperty("sha256").GetString() ?? string.Empty;
                    var size = e.GetProperty("bytes").GetInt32();
                    var reason = Enum.TryParse<LocalVersionReason>(e.TryGetProperty("reason", out var r) ? r.GetString() : null, false, out var parsed)
                        && Enum.IsDefined(parsed) ? parsed : LocalVersionReason.Save;
                    string? label = e.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
                    data.Entries.Add(new LocalVersionEntry(id!, key, saved, sha, size, reason, label));
                }

                return data;
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or IOException or ArgumentException)
            {
                try
                {
                    File.Move(indexFile, indexFile + ".bad-" + _clock.GetUtcNow().UtcTicks.ToString(CultureInfo.InvariantCulture), overwrite: true);
                }
                catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine($"Corrupt local version index not renamed: {moveEx.Message}");
                }

                data.Entries.Clear();
                return Rebuild(folder, data);
            }
        }

        /// <summary>Recreates entries from <c>&lt;id&gt;.txt</c> names (reason Save, no label) and saves the index.</summary>
        private IndexData Rebuild(string folder, IndexData data)
        {
            var key = Path.GetFileName(folder);
            foreach (var file in Directory.EnumerateFiles(folder, "*.txt").OrderBy(f => f, StringComparer.Ordinal))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (!IsValidId(id)) continue;
                if (!DateTimeOffset.TryParseExact(id.Substring(0, 19), "yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var saved)) continue;
                try
                {
                    var bytes = File.ReadAllBytes(file);
                    data.Entries.Add(new LocalVersionEntry(id, key, saved, Sha256Hex(bytes), bytes.Length, LocalVersionReason.Save, null));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine($"Local version not recovered: {ex.Message}");
                }
            }

            data.Dirty = true;
            if (data.Entries.Count > 0) SaveIndex(folder, data);
            return data;
        }

        private static void SaveIndex(string folder, IndexData index)
        {
            Directory.CreateDirectory(folder);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, EngineJson.WriterOptions()))
            {
                writer.WriteStartObject();
                writer.WriteNumber("v", 1);
                writer.WriteString("path", index.Path ?? string.Empty);
                writer.WriteStartArray("entries");
                foreach (var e in OldestFirst(index.Entries))
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", e.Id);
                    writer.WriteString("savedUtc", e.SavedUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
                    writer.WriteString("sha256", e.Sha256);
                    writer.WriteNumber("bytes", e.Bytes);
                    writer.WriteString("reason", e.Reason.ToString());
                    if (e.Label != null) writer.WriteString("label", e.Label);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            var json = EngineJson.NormalizeNewlines(Encoding.UTF8.GetString(stream.ToArray())) + "\n";
            WriteAtomic(Path.Combine(folder, IndexFileName), Encoding.UTF8.GetBytes(json));
            index.Dirty = false;
        }

        #endregion

        private static void WriteAtomic(string path, byte[] bytes)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch (IOException) { }
                }
            }
        }

        private static void TryDeleteDirectory(string folder)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Local version folder not deleted: {ex.Message}");
            }
        }

        private static string? CleanLabel(string? label)
        {
            if (string.IsNullOrWhiteSpace(label)) return null;
            var clean = new string(label.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (clean.Length == 0) return null;
            return clean.Length <= MaxLabelLength ? clean : clean.Substring(0, MaxLabelLength);
        }

        private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset value) =>
            new(value.UtcTicks - value.UtcTicks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);

        private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
