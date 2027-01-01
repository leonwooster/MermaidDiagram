using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// File access needed by the sidecar services (launch-time entry checks and the mediated
    /// workspace file methods). <see cref="PhysicalSidecarFileSystem"/> is the real one; tests use
    /// an in-memory fake that accepts both root forms.
    /// </summary>
    public interface ISidecarFileSystem
    {
        bool FileExists(string path);
        bool DirectoryExists(string path);

        /// <summary>True when <paramref name="path"/> (file or folder) is a symlink, junction or other reparse point.</summary>
        bool IsReparsePoint(string path);

        long GetLength(string path);

        /// <summary>Reads at most <paramref name="maxBytes"/> + 1 bytes (so callers can detect "too large").</summary>
        byte[] ReadAllBytes(string path, long maxBytes);

        /// <summary>Writes atomically (temp file in the same folder + replace). Creates missing parent folders.</summary>
        void WriteAllBytesAtomic(string path, byte[] content);
    }

    /// <summary>Disk-backed <see cref="ISidecarFileSystem"/>.</summary>
    public sealed class PhysicalSidecarFileSystem : ISidecarFileSystem
    {
        public static PhysicalSidecarFileSystem Instance { get; } = new();

        public bool FileExists(string path) => File.Exists(path);

        public bool DirectoryExists(string path) => Directory.Exists(path);

        public bool IsReparsePoint(string path)
        {
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path)) return false;
                var info = new FileInfo(path);
                return (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget != null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Unknown → treat as unsafe
                return true;
            }
        }

        public long GetLength(string path) => new FileInfo(path).Length;

        public byte[] ReadAllBytes(string path, long maxBytes)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var limit = (int)System.Math.Min(int.MaxValue - 1, System.Math.Max(0, maxBytes) + 1);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while (buffer.Length < limit && (read = stream.Read(chunk, 0, (int)System.Math.Min(chunk.Length, limit - buffer.Length))) > 0)
            {
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }

        public void WriteAllBytesAtomic(string path, byte[] content)
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            var temp = path + ".mdd-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                File.WriteAllBytes(temp, content);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch (Exception)
                {
                    // Best effort cleanup
                }
            }
        }
    }

    /// <summary>
    /// Relative-path rules shared by sidecar entry resolution and the mediated workspace file methods
    /// (spec §3.2.2 / §3.7.2): <c>/</c> or <c>\</c> separators, no rooted / drive / UNC /
    /// <c>\\?\</c> forms, no <c>..</c> segments, no <c>:</c> (ADS), no control characters, no
    /// segment ending in a dot or space, no device-name segments (<c>con</c>, <c>nul.txt</c>, …);
    /// the result must resolve inside the root (platform comparison) and no segment from the root
    /// down may be a reparse point. Pure apart from the <see cref="ISidecarFileSystem"/> seam.
    /// </summary>
    public static class SidecarPathRules
    {
        public const int MaxRelativePathLength = 260;

        private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "con", "prn", "aux", "nul",
            "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
            "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"
        };

        /// <summary>Path comparison of the platform (OrdinalIgnoreCase on Windows, Ordinal elsewhere), as <see cref="CrossFileLinkResolverService"/>.</summary>
        public static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>
        /// Splits and validates a relative path. Returns the segments (no empty or <c>.</c>
        /// segments) or null with a user-facing <paramref name="error"/>.
        /// </summary>
        public static IReadOnlyList<string>? TrySplitRelative(string? relativePath, out string error, int maxLength = MaxRelativePathLength)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                error = "The path is empty.";
                return null;
            }
            if (relativePath.Length > maxLength)
            {
                error = $"The path is too long (max {maxLength} characters).";
                return null;
            }
            foreach (var ch in relativePath)
            {
                if (char.IsControl(ch))
                {
                    error = "The path can't contain control characters.";
                    return null;
                }
            }
            if (relativePath.Contains(':'))
            {
                error = "The path can't contain ':' (drive letters and alternate streams aren't allowed).";
                return null;
            }
            if (relativePath[0] is '/' or '\\')
            {
                error = "The path must be relative.";
                return null;
            }
            if (relativePath.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0)
            {
                error = "The path contains characters that aren't allowed in file names.";
                return null;
            }

            var segments = new List<string>();
            foreach (var raw in relativePath.Split('/', '\\'))
            {
                if (raw.Length == 0 || raw == ".") continue;
                if (raw == "..")
                {
                    error = "The path can't contain '..'.";
                    return null;
                }
                if (raw.EndsWith('.') || raw.EndsWith(' ') || raw.StartsWith(' '))
                {
                    error = "Path segments can't start with a space or end with a dot or space.";
                    return null;
                }
                var stem = raw.Split('.')[0];
                if (DeviceNames.Contains(stem))
                {
                    error = $"'{raw}' is a reserved device name.";
                    return null;
                }
                segments.Add(raw);
            }
            if (segments.Count == 0)
            {
                error = "The path is empty.";
                return null;
            }
            return segments;
        }

        /// <summary>
        /// True when <paramref name="root"/> is an acceptable absolute root: fully qualified, not a
        /// <c>\\?\</c> / <c>\\.\</c> device path.
        /// </summary>
        public static bool IsAcceptableRoot(string? root)
        {
            if (string.IsNullOrWhiteSpace(root)) return false;
            if (root.StartsWith(@"\\?\", StringComparison.Ordinal) || root.StartsWith(@"\\.\", StringComparison.Ordinal) ||
                root.StartsWith("//?/", StringComparison.Ordinal) || root.StartsWith("//./", StringComparison.Ordinal)) return false;
            foreach (var ch in root)
            {
                if (char.IsControl(ch)) return false;
            }
            try
            {
                return Path.IsPathFullyQualified(root);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Resolves <paramref name="relativePath"/> under <paramref name="root"/>: validation,
        /// <see cref="Path.GetFullPath(string)"/>, containment, reparse-point check on the root and on
        /// every segment that exists. <paramref name="displayPath"/> is the normalized relative path
        /// with <c>/</c> separators.
        /// </summary>
        public static bool TryResolveInside(string root, string? relativePath, ISidecarFileSystem files,
            out string fullPath, out string displayPath, out string error, int maxLength = MaxRelativePathLength)
        {
            fullPath = string.Empty;
            displayPath = string.Empty;
            if (!IsAcceptableRoot(root))
            {
                error = "The folder isn't a valid absolute path.";
                return false;
            }
            var segments = TrySplitRelative(relativePath, out error, maxLength);
            if (segments == null) return false;

            string rootFull;
            try
            {
                rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                fullPath = Path.GetFullPath(Path.Combine(rootFull, Path.Combine(segments.ToArray())));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                error = "The path isn't valid.";
                fullPath = string.Empty;
                return false;
            }

            if (!CrossFileLinkResolverService.IsInsideRoot(fullPath, rootFull, PathComparison) ||
                string.Equals(Path.TrimEndingDirectorySeparator(fullPath), rootFull, PathComparison))
            {
                error = "The path must stay inside its folder.";
                fullPath = string.Empty;
                return false;
            }

            if (files.IsReparsePoint(rootFull))
            {
                error = "The folder is a link (symlink or junction), which isn't allowed.";
                fullPath = string.Empty;
                return false;
            }
            var current = rootFull;
            foreach (var segment in segments)
            {
                current = Path.Combine(current, segment);
                if ((files.FileExists(current) || files.DirectoryExists(current)) && files.IsReparsePoint(current))
                {
                    error = "The path goes through a link (symlink or junction), which isn't allowed.";
                    fullPath = string.Empty;
                    return false;
                }
            }

            displayPath = string.Join("/", segments);
            error = string.Empty;
            return true;
        }
    }

    /// <summary>
    /// Everything needed to start one sidecar (spec §3.7.1), built and validated by
    /// <see cref="TryCreate"/> (pure): absolute entry path inside the plugin folder, the plugin
    /// folder as working directory, the manifest arguments verbatim and a scrubbed environment.
    /// <see cref="SidecarProcessHost.CreateStartInfo"/> turns it into a <c>ProcessStartInfo</c>.
    /// </summary>
    public sealed record SidecarLaunchSpec(
        string PluginId,
        string PluginName,
        string FileName,
        string WorkingDirectory,
        IReadOnlyList<string> Arguments,
        IReadOnlyDictionary<string, string> Environment,
        string PluginDataFolder,
        string TempFolder,
        int RequestTimeoutMs,
        IReadOnlyList<string> SecretNames)
    {
        public const int MaxArguments = 16;
        public const int MaxArgumentLength = 256;
        public const int MaxEntryLength = 200;
        public const int DefaultRequestTimeoutMs = 15_000;
        public const int MinRequestTimeoutMs = 1_000;
        public const int MaxRequestTimeoutMs = 120_000;
        public const int ProtocolVersion = 1;

        /// <summary>Host variables copied into the sidecar environment (when set); everything else is dropped.</summary>
        public static IReadOnlyList<string> PassThroughVariables { get; } = new[]
        {
            "SystemRoot", "windir", "SystemDrive", "PATHEXT", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE"
        };

        private static readonly Regex Placeholder = new(@"\{[^{}]*\}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        /// <summary>
        /// Validates the descriptor and builds the launch spec. Requirements: a valid sidecar
        /// manifest, state Enabled or Faulted, an acceptable plugin folder that isn't a link, an
        /// entry that resolves inside it (no link on the way), exists, and ends in <c>.exe</c> when
        /// <paramref name="requireExeExtension"/> (default: on Windows), valid literal arguments and
        /// a data root. Never throws.
        /// </summary>
        public static bool TryCreate(
            PluginDescriptor? descriptor,
            string? pluginDataRoot,
            string? appVersion,
            ISidecarFileSystem? files,
            out SidecarLaunchSpec? spec,
            out string error,
            Func<string, string?>? getEnvironmentVariable = null,
            bool? requireExeExtension = null,
            bool? isWindows = null)
        {
            spec = null;
            files ??= PhysicalSidecarFileSystem.Instance;
            try
            {
                var manifest = descriptor?.Manifest;
                if (descriptor == null || manifest == null)
                {
                    error = "The plugin has no valid manifest.";
                    return false;
                }
                if (manifest.Tier != PluginTier.Sidecar)
                {
                    error = "Only sidecar plugins can be started as a process.";
                    return false;
                }
                if (!descriptor.IsValid)
                {
                    error = "The plugin has validation errors.";
                    return false;
                }
                if (descriptor.State is not (PluginState.Enabled or PluginState.Faulted))
                {
                    error = descriptor.State == PluginState.BlockedByStorePolicy
                        ? SidecarHostFactory.StoreEditionMessage
                        : "The plugin isn't enabled.";
                    return false;
                }
                if (!SidecarPathRules.IsAcceptableRoot(descriptor.FolderPath))
                {
                    error = "The plugin folder isn't a valid absolute path.";
                    return false;
                }
                if (!SidecarPathRules.IsAcceptableRoot(pluginDataRoot))
                {
                    error = "The plugin data folder isn't a valid absolute path.";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(manifest.Entry) || manifest.Entry.Length > MaxEntryLength)
                {
                    error = "'entry' must be a path inside the plugin folder.";
                    return false;
                }
                if (!SidecarPathRules.TryResolveInside(descriptor.FolderPath, manifest.Entry, files, out var entryPath, out _, out var pathError, MaxEntryLength))
                {
                    error = "'entry' must be a path inside the plugin folder. " + pathError;
                    return false;
                }
                if (!files.FileExists(entryPath))
                {
                    error = $"'{manifest.Entry}' doesn't exist.";
                    return false;
                }
                if ((requireExeExtension ?? OperatingSystem.IsWindows()) &&
                    !entryPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    error = "Sidecar plugins need a .exe entry.";
                    return false;
                }

                var sidecar = manifest.Sidecar;
                var arguments = sidecar?.Args ?? Array.Empty<string>();
                var argumentError = ValidateArguments(arguments);
                if (argumentError != null)
                {
                    error = argumentError;
                    return false;
                }
                if (sidecar != null && sidecar.ProtocolVersion != ProtocolVersion)
                {
                    error = "This plugin uses an unsupported sidecar protocol version.";
                    return false;
                }

                var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(descriptor.FolderPath));
                var dataFolder = Path.Combine(Path.GetFullPath(pluginDataRoot!), manifest.Id);
                var tempFolder = Path.Combine(dataFolder, "temp");
                var timeout = NormalizeTimeout(sidecar?.RequestTimeoutMs ?? 0);
                var environment = BuildEnvironment(manifest.Id, dataFolder, tempFolder, appVersion,
                    getEnvironmentVariable ?? System.Environment.GetEnvironmentVariable, isWindows ?? OperatingSystem.IsWindows());

                spec = new SidecarLaunchSpec(
                    manifest.Id,
                    manifest.Name,
                    entryPath,
                    folder,
                    arguments.ToArray(),
                    environment,
                    dataFolder,
                    tempFolder,
                    timeout,
                    (sidecar?.Secrets ?? Array.Empty<PluginSecretSpec>()).Select(s => s.Name).ToArray());
                error = string.Empty;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
            {
                spec = null;
                error = "The plugin's launch settings aren't valid.";
                return false;
            }
        }

        /// <summary>
        /// Literal-argument rules (T9): ≤ 16 arguments, each ≤ 256 characters, no NUL/CR/LF and no
        /// <c>{…}</c> placeholders (nothing is ever substituted). Null when valid.
        /// </summary>
        public static string? ValidateArguments(IReadOnlyList<string>? arguments)
        {
            if (arguments == null) return null;
            if (arguments.Count > MaxArguments) return $"A sidecar can have at most {MaxArguments} arguments.";
            foreach (var argument in arguments)
            {
                if (argument == null) return "Sidecar arguments can't be null.";
                if (argument.Length > MaxArgumentLength) return $"Sidecar arguments can be at most {MaxArgumentLength} characters.";
                if (argument.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0 || Placeholder.IsMatch(argument))
                    return "Sidecar arguments can't contain line breaks or placeholders.";
            }
            return null;
        }

        /// <summary>Clamps a manifest timeout into 1,000–120,000 ms; 0 or negative → 15,000.</summary>
        public static int NormalizeTimeout(int requestTimeoutMs)
        {
            if (requestTimeoutMs <= 0) return DefaultRequestTimeoutMs;
            return System.Math.Clamp(requestTimeoutMs, MinRequestTimeoutMs, MaxRequestTimeoutMs);
        }

        /// <summary>
        /// The scrubbed environment (T11): only <see cref="PassThroughVariables"/> from the host,
        /// <c>TEMP</c>/<c>TMP</c> = the plugin temp folder, a minimal <c>PATH</c>
        /// (<c>%SystemRoot%\System32;%SystemRoot%</c> on Windows), and <c>MDD_PLUGIN_ID</c>,
        /// <c>MDD_PLUGIN_DATA</c>, <c>MDD_PROTOCOL</c>, <c>MDD_APP_VERSION</c>. <c>USERPROFILE</c>,
        /// <c>APPDATA</c>, <c>LOCALAPPDATA</c>, tokens and everything else are absent.
        /// </summary>
        public static IReadOnlyDictionary<string, string> BuildEnvironment(
            string pluginId, string pluginDataFolder, string tempFolder, string? appVersion,
            Func<string, string?> getEnvironmentVariable, bool isWindows)
        {
            var comparer = isWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var environment = new SortedDictionary<string, string>(comparer);
            foreach (var name in PassThroughVariables)
            {
                var value = getEnvironmentVariable(name);
                if (!string.IsNullOrEmpty(value) && !ContainsControl(value)) environment[name] = value;
            }
            environment["TEMP"] = tempFolder;
            environment["TMP"] = tempFolder;
            if (isWindows)
            {
                var systemRoot = environment.TryGetValue("SystemRoot", out var root) ? root : @"C:\Windows";
                environment["PATH"] = systemRoot.TrimEnd('\\') + @"\System32;" + systemRoot.TrimEnd('\\');
            }
            else
            {
                environment["PATH"] = "/usr/local/bin:/usr/bin:/bin";
            }
            environment["MDD_PLUGIN_ID"] = pluginId;
            environment["MDD_PLUGIN_DATA"] = pluginDataFolder;
            environment["MDD_PROTOCOL"] = ProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
            environment["MDD_APP_VERSION"] = string.IsNullOrWhiteSpace(appVersion) ? "0.0.0" : appVersion.Trim();
            return environment;
        }

        private static bool ContainsControl(string value)
        {
            foreach (var ch in value)
            {
                if (ch is '\0' or '\r' or '\n') return true;
            }
            return false;
        }
    }
}
