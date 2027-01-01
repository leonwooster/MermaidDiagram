using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace MermaidDiagramApp.Services
{
    /// <summary>One install-time problem (code + user-facing message). Converted to a plugin diagnostic by the install service.</summary>
    public sealed record PluginInstallIssue(string Code, string Message, bool IsWarning = false);

    /// <summary>Install-time problem codes (in addition to the manifest codes of <c>PluginManifestParser</c>).</summary>
    public static class PluginInstallCodes
    {
        public const string NoManifest = "E-NO-MANIFEST";
        public const string ZipInvalid = "E-ZIP-INVALID";
        public const string ZipTooLarge = "E-ZIP-TOO-LARGE";
        public const string ZipEntryCount = "E-ZIP-ENTRIES";
        public const string ZipEntryName = "E-ZIP-ENTRY-NAME";
        public const string ZipBomb = "E-ZIP-BOMB";
        public const string ZipSymlink = "E-ZIP-SYMLINK";
        public const string ZipDuplicate = "E-ZIP-DUPLICATE";
        public const string ZipEncrypted = "E-ZIP-ENCRYPTED";
        public const string FolderInvalid = "E-FOLDER-INVALID";
        public const string TooLarge = "E-TOO-LARGE";
        public const string Io = "E-IO";
        public const string Cancelled = "E-CANCELLED";
        public const string StorePolicy = "E-STORE-POLICY";
        public const string Reserved = "E-ID-RESERVED";
        public const string Invalid = "E-INVALID";
        public const string Bundled = "E-BUNDLED";

        public const string SkippedWarning = "W-SKIPPED";
        public const string DowngradeWarning = "W-DOWNGRADE";
    }

    /// <summary>Caps for zip extraction (spec §4.3 / §8.2). Tests pass smaller values.</summary>
    public sealed record PluginZipLimits(
        long MaxArchiveBytes = 50L * 1024 * 1024,
        int MaxEntries = 2000,
        long MaxTotalBytes = 200L * 1024 * 1024,
        long MaxEntryBytes = 50L * 1024 * 1024,
        double MaxCompressionRatio = 100,
        long RatioCheckThresholdBytes = 1024 * 1024,
        int MaxDepth = 16,
        int MaxNameLength = 260)
    {
        public static PluginZipLimits Default { get; } = new();
    }

    /// <summary>Outcome of <see cref="PluginZipInstaller.Extract(string, string, CancellationToken)"/>.</summary>
    public sealed record PluginZipExtractionResult(
        bool Success, string? PluginRoot, string? RootPrefix, int FileCount, long TotalBytes, IReadOnlyList<PluginInstallIssue> Issues)
    {
        public PluginInstallIssue? FirstError => Issues.FirstOrDefault(i => !i.IsWarning);

        internal static PluginZipExtractionResult Fail(string code, string message) =>
            new(false, null, null, 0, 0, new[] { new PluginInstallIssue(code, message) });
    }

    /// <summary>
    /// Path rules shared by the plugin installers (spec §4.3, G3, T1): entry / relative name validation with both
    /// separator styles, device-name segments, and <see cref="Path.GetFullPath(string)"/> containment with the
    /// platform comparison (OrdinalIgnoreCase on Windows, Ordinal elsewhere).
    /// </summary>
    internal static class PluginPathSafety
    {
        public static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "con", "prn", "aux", "nul",
            "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
            "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
        };

        private static readonly char[] InvalidNameChars = { '<', '>', '"', '|', '?', '*' };

        /// <summary>True when <paramref name="segment"/> (with or without extension) is a Windows device name.</summary>
        public static bool IsDeviceName(string segment)
        {
            if (string.IsNullOrEmpty(segment)) return false;
            var dot = segment.IndexOf('.');
            var stem = dot >= 0 ? segment.Substring(0, dot) : segment;
            return DeviceNames.Contains(stem.TrimEnd(' '));
        }

        /// <summary>
        /// Validates a relative archive/folder name. Accepts <c>/</c> and <c>\</c>; returns the segments
        /// (without a trailing empty segment for directory names). <paramref name="isDirectory"/> is set when the
        /// name ends with a separator.
        /// </summary>
        public static bool TryValidateRelativeName(string? name, int maxLength, int maxDepth,
            out string[] segments, out bool isDirectory, out string? reason)
        {
            segments = Array.Empty<string>();
            isDirectory = false;
            reason = null;

            if (string.IsNullOrEmpty(name)) { reason = "empty name"; return false; }
            if (name.Length > maxLength) { reason = "name too long"; return false; }
            foreach (var c in name)
            {
                if (c < 0x20 || c == 0x7F) { reason = "control character"; return false; }
            }
            if (name.IndexOf(':') >= 0) { reason = "':' (drive or alternate data stream)"; return false; }
            if (name.IndexOfAny(InvalidNameChars) >= 0) { reason = "character not allowed in file names"; return false; }
            if (name[0] == '/' || name[0] == '\\') { reason = "rooted path"; return false; }

            var normalized = name.Replace('\\', '/');
            if (normalized.EndsWith("/", StringComparison.Ordinal))
            {
                isDirectory = true;
                normalized = normalized.Substring(0, normalized.Length - 1);
                if (normalized.Length == 0) { reason = "empty name"; return false; }
            }

            var parts = normalized.Split('/');
            if (parts.Length > maxDepth) { reason = "nested too deeply"; return false; }
            foreach (var part in parts)
            {
                if (part.Length == 0) { reason = "empty path segment"; return false; }
                if (part == "." || part == "..") { reason = "'.' or '..' segment"; return false; }
                if (part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) || part.StartsWith(" ", StringComparison.Ordinal))
                {
                    reason = "segment ends with a dot or space";
                    return false;
                }
                if (IsDeviceName(part)) { reason = "device name"; return false; }
            }

            segments = parts;
            return true;
        }

        /// <summary>
        /// <c>Path.GetFullPath(Path.Combine(root, segments…))</c> when it stays strictly inside <paramref name="root"/>;
        /// null otherwise.
        /// </summary>
        public static string? ResolveInside(string root, IReadOnlyList<string> segments)
        {
            var fullRoot = Path.GetFullPath(root);
            var combined = fullRoot;
            foreach (var segment in segments) combined = Path.Combine(combined, segment);
            var full = Path.GetFullPath(combined);
            return IsStrictlyInside(fullRoot, full) ? full : null;
        }

        /// <summary>True when <paramref name="candidate"/> is below <paramref name="root"/> (not equal). Both are made full first.</summary>
        public static bool IsStrictlyInside(string root, string candidate)
        {
            var fullRoot = TrimSeparators(Path.GetFullPath(root));
            var full = Path.GetFullPath(candidate);
            return full.StartsWith(fullRoot + Path.DirectorySeparatorChar, PathComparison);
        }

        /// <summary>True when <paramref name="candidate"/> equals <paramref name="root"/> or is below it.</summary>
        public static bool IsSameOrInside(string root, string candidate)
        {
            var fullRoot = TrimSeparators(Path.GetFullPath(root));
            var full = TrimSeparators(Path.GetFullPath(candidate));
            return string.Equals(fullRoot, full, PathComparison) || full.StartsWith(fullRoot + Path.DirectorySeparatorChar, PathComparison);
        }

        /// <summary>Removes trailing separators except for a bare root (<c>/</c>, <c>C:\</c>).</summary>
        public static string TrimSeparators(string path)
        {
            var root = Path.GetPathRoot(path) ?? string.Empty;
            var trimmed = path;
            while (trimmed.Length > root.Length && (trimmed.EndsWith(Path.DirectorySeparatorChar) || trimmed.EndsWith(Path.AltDirectorySeparatorChar)))
            {
                trimmed = trimmed.Substring(0, trimmed.Length - 1);
            }
            return trimmed;
        }

        /// <summary>True for <c>\\?\</c>, <c>\\.\</c> and UNC (<c>\\server\share</c>, <c>//server/share</c>) paths, which installs refuse.</summary>
        public static bool IsDeviceOrUncPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
                || path.StartsWith(@"\/", StringComparison.Ordinal) || path.StartsWith(@"/\", StringComparison.Ordinal);
        }

        /// <summary>True when the file or folder is a symlink / junction / other reparse point. Missing → false.</summary>
        public static bool IsReparsePoint(FileSystemInfo info)
        {
            try
            {
                return (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget != null;
            }
            catch (Exception)
            {
                return true; // can't tell: treat as unsafe
            }
        }
    }

    /// <summary>
    /// Extracts a plugin <c>.zip</c> into a staging folder (spec §4.3 step 2, T1–T3). Never uses the
    /// framework's bulk extraction helpers: every entry is validated first (name, zip-slip containment via
    /// <see cref="Path.GetFullPath(string)"/>, symlink mode <c>0xA000</c>, encryption, case-insensitive duplicates,
    /// caps and compression ratio), the plugin root is detected (<c>plugin.json</c> at the archive root or inside a
    /// single top-level folder), and only then are files written, each through a counting copy that aborts past the
    /// declared length (lying headers). The plugin root's contents land directly in the staging folder. On failure
    /// nothing written is left behind inside the staging folder. Never throws.
    /// </summary>
    public sealed class PluginZipInstaller
    {
        public const string ManifestFileName = "plugin.json";

        private const int SymlinkMode = 0xA000;
        private const int FileTypeMask = 0xF000;

        private readonly PluginZipLimits _limits;

        public PluginZipInstaller(PluginZipLimits? limits = null)
        {
            _limits = limits ?? PluginZipLimits.Default;
        }

        public PluginZipLimits Limits => _limits;

        /// <summary>Validates and extracts <paramref name="zipPath"/> into <paramref name="stagingFolder"/> (created if missing; must be empty).</summary>
        public PluginZipExtractionResult Extract(string zipPath, string stagingFolder, CancellationToken cancellationToken = default)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
                {
                    return PluginZipExtractionResult.Fail(PluginInstallCodes.ZipInvalid, "The .zip file doesn't exist.");
                }
                var length = new FileInfo(zipPath).Length;
                if (length > _limits.MaxArchiveBytes)
                {
                    return PluginZipExtractionResult.Fail(PluginInstallCodes.ZipTooLarge, $"The .zip file is larger than {FormatMb(_limits.MaxArchiveBytes)}.");
                }

                using var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Extract(stream, stagingFolder, cancellationToken);
            }
            catch (Exception ex)
            {
                return PluginZipExtractionResult.Fail(PluginInstallCodes.Io, $"The .zip file couldn't be read ({ex.GetType().Name}).");
            }
        }

        /// <summary>Stream overload (seekable stream required for the central directory).</summary>
        public PluginZipExtractionResult Extract(Stream zipStream, string stagingFolder, CancellationToken cancellationToken = default)
        {
            if (zipStream == null || string.IsNullOrWhiteSpace(stagingFolder))
            {
                return PluginZipExtractionResult.Fail(PluginInstallCodes.ZipInvalid, "No archive or staging folder.");
            }

            try
            {
                if (zipStream.CanSeek && zipStream.Length > _limits.MaxArchiveBytes)
                {
                    return PluginZipExtractionResult.Fail(PluginInstallCodes.ZipTooLarge, $"The .zip file is larger than {FormatMb(_limits.MaxArchiveBytes)}.");
                }

                using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
                var plan = Plan(archive, out var failure);
                if (plan == null) return failure!;

                cancellationToken.ThrowIfCancellationRequested();
                return Write(plan, stagingFolder, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                TryCleanStaging(stagingFolder);
                return PluginZipExtractionResult.Fail(PluginInstallCodes.Cancelled, "The install was cancelled.");
            }
            catch (InvalidDataException)
            {
                TryCleanStaging(stagingFolder);
                return PluginZipExtractionResult.Fail(PluginInstallCodes.ZipInvalid, "The file isn't a valid .zip archive.");
            }
            catch (Exception ex)
            {
                TryCleanStaging(stagingFolder);
                return PluginZipExtractionResult.Fail(PluginInstallCodes.Io, $"The archive couldn't be extracted ({ex.GetType().Name}).");
            }
        }

        private sealed record PlannedEntry(ZipArchiveEntry Entry, string[] Segments, bool IsDirectory);

        private sealed record ExtractionPlan(IReadOnlyList<PlannedEntry> Entries, string? RootPrefix, int FileCount, long TotalBytes);

        private ExtractionPlan? Plan(ZipArchive archive, out PluginZipExtractionResult? failure)
        {
            failure = null;
            var entries = archive.Entries;
            if (entries.Count > _limits.MaxEntries)
            {
                failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipEntryCount, $"The archive has more than {_limits.MaxEntries:N0} entries.");
                return null;
            }

            var planned = new List<PlannedEntry>(entries.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            var files = 0;

            foreach (var entry in entries)
            {
                var name = entry.FullName;
                if (!PluginPathSafety.TryValidateRelativeName(name, _limits.MaxNameLength, _limits.MaxDepth, out var segments, out var isDirectory, out var reason))
                {
                    failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipEntryName, $"The archive contains an unsafe entry name ({reason}).");
                    return null;
                }

                var mode = (entry.ExternalAttributes >> 16) & FileTypeMask;
                if (mode == SymlinkMode)
                {
                    failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipSymlink, "The archive contains a symbolic link, which isn't allowed.");
                    return null;
                }

                if (entry.IsEncrypted)
                {
                    failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipEncrypted, "Password-protected archives aren't supported.");
                    return null;
                }

                // macOS Finder metadata is ignored (not part of the plugin).
                if (string.Equals(segments[0], "__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;

                var key = string.Join("/", segments);
                if (!seen.Add(key))
                {
                    // A folder listed explicitly and implied by a file is not a duplicate; two equal names are.
                    if (!isDirectory || planned.Any(p => !p.IsDirectory && string.Equals(string.Join("/", p.Segments), key, StringComparison.OrdinalIgnoreCase)))
                    {
                        failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipDuplicate, "The archive contains two entries with the same name (names are compared ignoring case).");
                        return null;
                    }
                }

                if (!isDirectory)
                {
                    var length = entry.Length;
                    var compressed = entry.CompressedLength;
                    if (length < 0 || length > _limits.MaxEntryBytes)
                    {
                        failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipBomb, $"A file in the archive is larger than {FormatMb(_limits.MaxEntryBytes)}.");
                        return null;
                    }
                    if (length > _limits.RatioCheckThresholdBytes && (compressed <= 0 || (double)length / compressed > _limits.MaxCompressionRatio))
                    {
                        failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipBomb, "A file in the archive is compressed suspiciously well (possible zip bomb).");
                        return null;
                    }
                    total += length;
                    if (total > _limits.MaxTotalBytes)
                    {
                        failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipBomb, $"The archive expands to more than {FormatMb(_limits.MaxTotalBytes)}.");
                        return null;
                    }
                    files++;
                }
                else if (entry.Length != 0)
                {
                    failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipInvalid, "A folder entry in the archive has content.");
                    return null;
                }

                planned.Add(new PlannedEntry(entry, segments, isDirectory));
            }

            // A file whose path runs through another file ("a" file and "a/b") is ambiguous.
            var fileKeys = new HashSet<string>(planned.Where(p => !p.IsDirectory).Select(p => string.Join("/", p.Segments)), StringComparer.OrdinalIgnoreCase);
            foreach (var p in planned)
            {
                for (var i = 1; i < p.Segments.Length; i++)
                {
                    if (fileKeys.Contains(string.Join("/", p.Segments.Take(i))))
                    {
                        failure = PluginZipExtractionResult.Fail(PluginInstallCodes.ZipDuplicate, "The archive uses a file name as a folder name.");
                        return null;
                    }
                }
            }

            var rootPrefix = DetectRoot(planned);
            if (rootPrefix == null)
            {
                failure = PluginZipExtractionResult.Fail(PluginInstallCodes.NoManifest,
                    "The archive doesn't contain plugin.json at its root or inside a single top-level folder.");
                return null;
            }

            return new ExtractionPlan(planned, rootPrefix.Length == 0 ? null : rootPrefix, files, total);
        }

        /// <summary>"" when plugin.json is at the root; the single top-level folder name when it holds plugin.json; null otherwise.</summary>
        private static string? DetectRoot(IReadOnlyList<PlannedEntry> planned)
        {
            if (planned.Any(p => !p.IsDirectory && p.Segments.Length == 1 && string.Equals(p.Segments[0], ManifestFileName, StringComparison.Ordinal)))
            {
                return string.Empty;
            }

            var topLevel = planned.Select(p => p.Segments[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (topLevel.Count != 1) return null;
            var top = topLevel[0];
            // The single top-level name must be a folder (no file entry named like it).
            if (planned.Any(p => !p.IsDirectory && p.Segments.Length == 1)) return null;
            var hasManifest = planned.Any(p => !p.IsDirectory && p.Segments.Length == 2 && string.Equals(p.Segments[1], ManifestFileName, StringComparison.Ordinal));
            return hasManifest ? top : null;
        }

        private PluginZipExtractionResult Write(ExtractionPlan plan, string stagingFolder, CancellationToken cancellationToken)
        {
            var staging = Path.GetFullPath(stagingFolder);
            Directory.CreateDirectory(staging);
            if (Directory.EnumerateFileSystemEntries(staging).Any())
            {
                return PluginZipExtractionResult.Fail(PluginInstallCodes.Io, "The staging folder isn't empty.");
            }

            long written = 0;
            var buffer = new byte[81920];
            try
            {
                foreach (var item in plan.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var segments = item.Segments;
                    if (plan.RootPrefix != null)
                    {
                        segments = segments.Skip(1).ToArray();
                        if (segments.Length == 0) continue; // the root folder entry itself
                    }

                    var target = PluginPathSafety.ResolveInside(staging, segments);
                    if (target == null)
                    {
                        TryCleanStaging(staging);
                        return PluginZipExtractionResult.Fail(PluginInstallCodes.ZipEntryName, "The archive contains an entry that points outside the plugin folder.");
                    }

                    if (item.IsDirectory)
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }

                    var parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                    var declared = item.Entry.Length;
                    using (var input = item.Entry.Open())
                    using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        long copied = 0;
                        while (true)
                        {
                            var read = input.Read(buffer, 0, buffer.Length);
                            if (read <= 0) break;
                            copied += read;
                            written += read;
                            if (copied > declared || written > _limits.MaxTotalBytes)
                            {
                                output.Dispose();
                                TryCleanStaging(staging);
                                return PluginZipExtractionResult.Fail(PluginInstallCodes.ZipBomb, "A file in the archive is larger than its header says (corrupt or malicious archive).");
                            }
                            output.Write(buffer, 0, read);
                        }
                    }
                }
            }
            catch
            {
                TryCleanStaging(staging);
                throw;
            }

            return new PluginZipExtractionResult(true, staging, plan.RootPrefix, plan.FileCount, written, Array.Empty<PluginInstallIssue>());
        }

        /// <summary>Deletes everything inside the staging folder (the folder itself stays). Never throws.</summary>
        private static void TryCleanStaging(string stagingFolder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(stagingFolder) || !Directory.Exists(stagingFolder)) return;
                foreach (var dir in Directory.EnumerateDirectories(stagingFolder)) Directory.Delete(dir, recursive: true);
                foreach (var file in Directory.EnumerateFiles(stagingFolder)) File.Delete(file);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin staging cleanup failed ({ex.GetType().Name}).");
            }
        }

        private static string FormatMb(long bytes) =>
            bytes >= 1024 * 1024 ? $"{bytes / (1024 * 1024):N0} MB" : $"{bytes:N0} bytes";
    }
}
