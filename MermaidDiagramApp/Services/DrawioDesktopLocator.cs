using System;
using System.Collections.Generic;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>Where draw.io Desktop was found (<see cref="IsUserOverride"/> when it came from the <c>Drawio.DesktopPath</c> setting).</summary>
    internal sealed record DrawioDesktopLocation(string ExecutablePath, bool IsUserOverride);

    /// <summary>
    /// Finds draw.io Desktop (spec §5.8, T20). Pure: the environment and the file-existence check are
    /// seams. Candidates, in order: a valid user override (setting <c>Drawio.DesktopPath</c>: absolute,
    /// local, no <c>..</c>, ends with <c>draw.io.exe</c>, exists), then
    /// <c>%LOCALAPPDATA%\Programs\draw.io\draw.io.exe</c> (per-user installer),
    /// <c>%ProgramFiles%\draw.io\draw.io.exe</c> and <c>%ProgramFiles(x86)%\draw.io\draw.io.exe</c>.
    /// Only these fixed locations are ever returned, so the launcher can't be pointed at another program.
    /// </summary>
    internal static class DrawioDesktopLocator
    {
        public const string ExecutableName = "draw.io.exe";

        public const string SettingKey = "Drawio.DesktopPath";

        private static readonly (string Variable, string[] Parts)[] Installs =
        {
            ("LOCALAPPDATA", new[] { "Programs", "draw.io", ExecutableName }),
            ("ProgramFiles", new[] { "draw.io", ExecutableName }),
            ("ProgramFiles(x86)", new[] { "draw.io", ExecutableName })
        };

        /// <summary>The fixed install candidates for the given environment, in search order (unset variables are skipped).</summary>
        public static IReadOnlyList<string> GetInstallCandidates(Func<string, string?> getEnvironmentVariable)
        {
            if (getEnvironmentVariable == null) throw new ArgumentNullException(nameof(getEnvironmentVariable));
            var result = new List<string>();
            foreach (var (variable, parts) in Installs)
            {
                string? root;
                try { root = getEnvironmentVariable(variable); }
                catch (Exception) { root = null; }
                if (string.IsNullOrWhiteSpace(root) || !IsSafeAbsolutePath(root.Trim())) continue;
                var path = Join(root.Trim(), parts);
                if (!result.Contains(path, StringComparer.OrdinalIgnoreCase)) result.Add(path);
            }
            return result;
        }

        /// <summary>
        /// The first existing candidate (user override first), or null. Exceptions from the probe
        /// count as "does not exist".
        /// </summary>
        public static DrawioDesktopLocation? Locate(Func<string, string?> getEnvironmentVariable, Func<string, bool> fileExists, string? userOverride = null)
        {
            if (getEnvironmentVariable == null) throw new ArgumentNullException(nameof(getEnvironmentVariable));
            if (fileExists == null) throw new ArgumentNullException(nameof(fileExists));

            if (IsValidOverride(userOverride, fileExists)) return new DrawioDesktopLocation(userOverride!.Trim(), true);

            foreach (var candidate in GetInstallCandidates(getEnvironmentVariable))
            {
                if (SafeExists(fileExists, candidate)) return new DrawioDesktopLocation(candidate, false);
            }
            return null;
        }

        /// <summary>Null when <paramref name="path"/> is an acceptable override shape; otherwise a user-facing reason (existence is not checked).</summary>
        public static string? ValidateOverride(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "Enter the full path of draw.io.exe.";
            var value = path.Trim();
            if (value.Length > 1024) return "The path is too long.";
            foreach (var c in value)
            {
                if (char.IsControl(c) || c == '"' || c == '<' || c == '>' || c == '|' || c == '*' || c == '?') return "The path contains characters that aren't allowed.";
            }
            if (!IsSafeAbsolutePath(value)) return "Use a full local path (for example C:\\Program Files\\draw.io\\draw.io.exe).";
            if (!FileName(value).Equals(ExecutableName, StringComparison.OrdinalIgnoreCase)) return "The path must end with draw.io.exe.";
            return null;
        }

        /// <summary>True when <paramref name="path"/> passes <see cref="ValidateOverride"/> and exists.</summary>
        public static bool IsValidOverride(string? path, Func<string, bool> fileExists)
        {
            if (fileExists == null) throw new ArgumentNullException(nameof(fileExists));
            return ValidateOverride(path) == null && SafeExists(fileExists, path!.Trim());
        }

        /// <summary>
        /// Absolute and local: <c>X:\…</c> / <c>X:/…</c> or a <c>/</c>-rooted path; never UNC,
        /// <c>\\?\</c>/<c>\\.\</c> device paths, drive-relative <c>C:foo</c>, ADS colons or <c>..</c> segments.
        /// </summary>
        internal static bool IsSafeAbsolutePath(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            if (value.StartsWith(@"\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal)) return false;
            if (value.StartsWith(@"\", StringComparison.Ordinal)) return false;

            var isDrive = value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/');
            var isUnixRoot = value[0] == '/';
            if (!isDrive && !isUnixRoot) return false;
            if (value.IndexOf(':', isDrive ? 2 : 0) >= 0) return false;

            foreach (var segment in value.Split('\\', '/'))
            {
                if (segment == "..") return false;
            }
            return true;
        }

        private static string FileName(string path)
        {
            var cut = System.Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            return cut < 0 ? path : path.Substring(cut + 1);
        }

        /// <summary>Joins with the root's own separator style (a Windows root keeps <c>\</c> on every OS).</summary>
        private static string Join(string root, string[] parts)
        {
            var separator = root.Contains('\\') || (root.Length >= 2 && root[1] == ':') ? '\\' : '/';
            var trimmed = root.TrimEnd('\\', '/');
            return trimmed + separator + string.Join(separator, parts);
        }

        private static bool SafeExists(Func<string, bool> fileExists, string path)
        {
            try { return fileExists(path); }
            catch (Exception) { return false; }
        }
    }
}
