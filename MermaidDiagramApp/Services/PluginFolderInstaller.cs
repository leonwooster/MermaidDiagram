using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace MermaidDiagramApp.Services
{
    /// <summary>Caps for a folder install (spec §8.2: 200 MB, 5,000 files, depth 16).</summary>
    public sealed record PluginFolderLimits(long MaxTotalBytes = 200L * 1024 * 1024, int MaxFiles = 5000, int MaxDepth = 16)
    {
        public static PluginFolderLimits Default { get; } = new();
    }

    /// <summary>Outcome of <see cref="PluginFolderInstaller.Copy"/>. Warnings (skipped items) are in <see cref="Issues"/> too.</summary>
    public sealed record PluginFolderCopyResult(
        bool Success, string? PluginRoot, int FileCount, long TotalBytes, IReadOnlyList<string> Skipped, IReadOnlyList<PluginInstallIssue> Issues)
    {
        public PluginInstallIssue? FirstError => Issues.FirstOrDefault(i => !i.IsWarning);

        internal static PluginFolderCopyResult Fail(string code, string message) =>
            new(false, null, 0, 0, Array.Empty<string>(), new[] { new PluginInstallIssue(code, message) });
    }

    /// <summary>
    /// Copies a plugin folder the user picked into the staging folder (spec §4.3 step 3, T3). Copies, never moves
    /// or links; never follows symlinks/junctions (reparse points are skipped with a warning, and a reparse-point
    /// source is refused); skips <c>.git</c>, <c>node_modules</c> (warning), dot-named and hidden/system items;
    /// enforces the size/count/depth caps before writing anything; refuses a source inside (or containing) the
    /// plugins folder or the bundled plugins folder. Relative paths are validated with the same rules as zip
    /// entries. On failure the staging folder is emptied. Never throws.
    /// </summary>
    public sealed class PluginFolderInstaller
    {
        private readonly PluginFolderLimits _limits;

        public PluginFolderInstaller(PluginFolderLimits? limits = null)
        {
            _limits = limits ?? PluginFolderLimits.Default;
        }

        public PluginFolderLimits Limits => _limits;

        /// <param name="sourceFolder">The folder the user picked (must contain plugin.json at its root).</param>
        /// <param name="stagingFolder">Empty (or missing) staging folder.</param>
        /// <param name="pluginsFolder">User plugins folder (the source must not be inside it, nor contain it).</param>
        /// <param name="bundledPluginsFolder">Bundled plugins folder (same rule); may be null.</param>
        public PluginFolderCopyResult Copy(string sourceFolder, string stagingFolder, string? pluginsFolder, string? bundledPluginsFolder,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sourceFolder) || string.IsNullOrWhiteSpace(stagingFolder))
                {
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.FolderInvalid, "No folder was chosen.");
                }
                if (PluginPathSafety.IsDeviceOrUncPath(sourceFolder))
                {
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.FolderInvalid, "Plugins can't be installed from network or device paths. Copy the folder to this PC first.");
                }

                var source = PluginPathSafety.TrimSeparators(Path.GetFullPath(sourceFolder));
                var sourceInfo = new DirectoryInfo(source);
                if (!sourceInfo.Exists)
                {
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.FolderInvalid, "The folder doesn't exist.");
                }
                if (PluginPathSafety.IsReparsePoint(sourceInfo))
                {
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.FolderInvalid, "The folder is a link (symlink or junction). Pick the real folder.");
                }

                foreach (var guarded in new[] { pluginsFolder, bundledPluginsFolder })
                {
                    if (string.IsNullOrWhiteSpace(guarded)) continue;
                    if (PluginPathSafety.IsSameOrInside(guarded, source))
                    {
                        return PluginFolderCopyResult.Fail(PluginInstallCodes.FolderInvalid, "This folder is already inside the app's plugin folders.");
                    }
                    if (PluginPathSafety.IsStrictlyInside(source, guarded))
                    {
                        return PluginFolderCopyResult.Fail(PluginInstallCodes.FolderInvalid, "This folder contains the app's plugin folders. Pick the plugin's own folder.");
                    }
                }

                var staging = Path.GetFullPath(stagingFolder);
                if (PluginPathSafety.IsSameOrInside(source, staging))
                {
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.FolderInvalid, "This folder contains the staging folder.");
                }

                var manifest = new FileInfo(Path.Combine(source, PluginZipInstaller.ManifestFileName));
                if (!manifest.Exists || PluginPathSafety.IsReparsePoint(manifest))
                {
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.NoManifest, "The folder doesn't contain plugin.json.");
                }

                // Pass 1: collect and check caps (nothing written yet).
                var files = new List<(string Source, string[] Segments, long Length)>();
                var directories = new List<string[]>();
                var skipped = new List<string>();
                var issues = new List<PluginInstallIssue>();
                long total = 0;
                var error = Collect(sourceInfo, Array.Empty<string>(), files, directories, skipped, issues, ref total, cancellationToken);
                if (error != null) return PluginFolderCopyResult.Fail(error.Code, error.Message);

                // Pass 2: copy.
                Directory.CreateDirectory(staging);
                if (Directory.EnumerateFileSystemEntries(staging).Any())
                {
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.Io, "The staging folder isn't empty.");
                }

                try
                {
                    foreach (var dir in directories)
                    {
                        var target = PluginPathSafety.ResolveInside(staging, dir);
                        if (target == null) throw new IOException("path escape");
                        Directory.CreateDirectory(target);
                    }

                    long copiedTotal = 0;
                    foreach (var file in files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var target = PluginPathSafety.ResolveInside(staging, file.Segments);
                        if (target == null) throw new IOException("path escape");
                        var parent = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        copiedTotal += CopyCapped(file.Source, target, _limits.MaxTotalBytes - copiedTotal);
                    }

                    return new PluginFolderCopyResult(true, staging, files.Count, copiedTotal, skipped, issues);
                }
                catch (OperationCanceledException)
                {
                    Clean(staging);
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.Cancelled, "The install was cancelled.");
                }
                catch (CapExceededException)
                {
                    Clean(staging);
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.TooLarge, $"The plugin folder is larger than {_limits.MaxTotalBytes / (1024 * 1024):N0} MB.");
                }
                catch (Exception ex)
                {
                    Clean(staging);
                    return PluginFolderCopyResult.Fail(PluginInstallCodes.Io, $"The plugin files couldn't be copied ({ex.GetType().Name}).");
                }
            }
            catch (OperationCanceledException)
            {
                return PluginFolderCopyResult.Fail(PluginInstallCodes.Cancelled, "The install was cancelled.");
            }
            catch (Exception ex)
            {
                return PluginFolderCopyResult.Fail(PluginInstallCodes.Io, $"The folder couldn't be read ({ex.GetType().Name}).");
            }
        }

        private PluginInstallIssue? Collect(DirectoryInfo directory, string[] prefix,
            List<(string Source, string[] Segments, long Length)> files, List<string[]> directories,
            List<string> skipped, List<PluginInstallIssue> issues, ref long total, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var children = directory.EnumerateFileSystemInfos()
                .OrderBy(i => i.Name, StringComparer.Ordinal)
                .ToList();

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var child in children)
            {
                var relative = prefix.Length == 0 ? child.Name : string.Join("/", prefix) + "/" + child.Name;

                if (PluginPathSafety.IsReparsePoint(child))
                {
                    Skip(relative, "is a link (symlink or junction) and was skipped", skipped, issues);
                    continue;
                }

                var isDirectory = child is DirectoryInfo;
                if (isDirectory && string.Equals(child.Name, "node_modules", StringComparison.OrdinalIgnoreCase))
                {
                    Skip(relative, "was skipped (node_modules isn't copied; bundle your plugin into its entry file)", skipped, issues);
                    continue;
                }
                if (child.Name.StartsWith(".", StringComparison.Ordinal))
                {
                    // .git, .vscode, .DS_Store …: silently skipped (hidden by convention).
                    skipped.Add(relative);
                    continue;
                }
                if ((child.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                {
                    skipped.Add(relative);
                    continue;
                }

                var segments = prefix.Append(child.Name).ToArray();
                if (segments.Length > _limits.MaxDepth)
                {
                    return new PluginInstallIssue(PluginInstallCodes.TooLarge, $"The plugin folder is nested more than {_limits.MaxDepth} levels deep.");
                }
                if (!PluginPathSafety.TryValidateRelativeName(relative, 260, _limits.MaxDepth, out _, out _, out var reason))
                {
                    return new PluginInstallIssue(PluginInstallCodes.FolderInvalid, $"The plugin folder contains an unsupported name ({reason}).");
                }
                if (!seen.Add(child.Name))
                {
                    return new PluginInstallIssue(PluginInstallCodes.FolderInvalid, "The plugin folder contains two names that differ only in case.");
                }

                if (isDirectory)
                {
                    directories.Add(segments);
                    var error = Collect((DirectoryInfo)child, segments, files, directories, skipped, issues, ref total, cancellationToken);
                    if (error != null) return error;
                }
                else
                {
                    var length = ((FileInfo)child).Length;
                    total += length;
                    if (files.Count + 1 > _limits.MaxFiles)
                    {
                        return new PluginInstallIssue(PluginInstallCodes.TooLarge, $"The plugin folder has more than {_limits.MaxFiles:N0} files.");
                    }
                    if (total > _limits.MaxTotalBytes)
                    {
                        return new PluginInstallIssue(PluginInstallCodes.TooLarge, $"The plugin folder is larger than {_limits.MaxTotalBytes / (1024 * 1024):N0} MB.");
                    }
                    files.Add((child.FullName, segments, length));
                }
            }
            return null;
        }

        private static void Skip(string relative, string what, List<string> skipped, List<PluginInstallIssue> issues)
        {
            skipped.Add(relative);
            issues.Add(new PluginInstallIssue(PluginInstallCodes.SkippedWarning, $"'{relative}' {what}.", IsWarning: true));
        }

        /// <summary>Copies at most <paramref name="budget"/> bytes (a file that grew since it was measured aborts the install).</summary>
        private static long CopyCapped(string source, string target, long budget)
        {
            var buffer = new byte[81920];
            long copied = 0;
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            while (true)
            {
                var read = input.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                copied += read;
                if (copied > budget) throw new CapExceededException();
                output.Write(buffer, 0, read);
            }
            return copied;
        }

        private static void Clean(string staging)
        {
            try
            {
                if (!Directory.Exists(staging)) return;
                foreach (var dir in Directory.EnumerateDirectories(staging)) Directory.Delete(dir, recursive: true);
                foreach (var file in Directory.EnumerateFiles(staging)) File.Delete(file);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Plugin staging cleanup failed ({ex.GetType().Name}).");
            }
        }

        private sealed class CapExceededException : Exception
        {
        }
    }
}
