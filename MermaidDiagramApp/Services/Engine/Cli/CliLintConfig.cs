using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>The <c>.mermaidlint.json</c> that applies to a file (or the recommended defaults).</summary>
    /// <param name="Path">Config file, null for defaults.</param>
    /// <param name="RootFolder">Folder globs and relative lint paths are measured from.</param>
    public sealed record CliResolvedConfig(string? Path, string RootFolder, LintEffectiveConfig Config, IReadOnlyList<LintConfigDiagnostic> Diagnostics)
    {
        public bool HasErrors => Diagnostics.Any(d => d.Severity == LintSeverity.Error);
    }

    /// <summary>
    /// Config lookup for the CLI (spec §4.5): <c>--config</c> wins; otherwise from the file's folder upward to the
    /// first <c>.mermaidlint.json</c>, stopping at the scanned workspace folder, a git root (a folder with <c>.git</c>)
    /// or the file-system root. Results are cached per config file.
    /// </summary>
    public sealed class CliLintConfigResolver
    {
        public const string ConfigFileName = ".mermaidlint.json";
        public const long MaxConfigBytes = 256 * 1024;

        private readonly ICliFileSystem _fs;
        private readonly string? _explicitPath;
        private readonly string _cwd;
        private readonly Dictionary<string, CliResolvedConfig> _cache = new(StringComparer.Ordinal);

        public CliLintConfigResolver(ICliFileSystem fs, string? explicitPath, string cwd)
        {
            _fs = fs;
            _cwd = cwd;
            _explicitPath = string.IsNullOrWhiteSpace(explicitPath) ? null : Path.GetFullPath(Path.Combine(cwd, explicitPath));
            if (_explicitPath != null && !_fs.FileExists(_explicitPath)) throw new CliUsageException($"Config not found: {explicitPath}");
        }

        /// <summary>The recommended preset (no config file).</summary>
        public static LintEffectiveConfig Default() => LintEffectiveConfig.Default;

        public static string? FindConfigFile(ICliFileSystem fs, string startFolder, string? stopAt)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var folder = Path.GetFullPath(startFolder);
            var stop = stopAt == null ? null : Path.GetFullPath(stopAt).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            for (var depth = 0; depth < 256 && !string.IsNullOrEmpty(folder); depth++)
            {
                var candidate = Path.Combine(folder, ConfigFileName);
                if (fs.FileExists(candidate)) return candidate;
                if (stop != null && string.Equals(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), stop, comparison)) return null;
                var git = Path.Combine(folder, ".git");
                if (fs.DirectoryExists(git) || fs.FileExists(git)) return null;
                folder = Path.GetDirectoryName(folder) ?? string.Empty;
            }

            return null;
        }

        /// <summary>Config for a file found under <paramref name="scanRoot"/> (null for a file argument).</summary>
        public CliResolvedConfig For(string fileFullPath, string? scanRoot)
        {
            var path = _explicitPath ?? FindConfigFile(_fs, Path.GetDirectoryName(fileFullPath) ?? _cwd, scanRoot);
            var fallbackRoot = scanRoot ?? _cwd;
            var key = path ?? "\u0000defaults|" + fallbackRoot;
            if (_cache.TryGetValue(key, out var cached)) return cached;

            CliResolvedConfig resolved;
            if (path == null)
            {
                resolved = new CliResolvedConfig(null, fallbackRoot, Default(), Array.Empty<LintConfigDiagnostic>());
            }
            else
            {
                var text = _fs.ReadAllText(path, MaxConfigBytes);
                if (text == null)
                {
                    resolved = new CliResolvedConfig(path, Path.GetDirectoryName(path)!, Default(), new[]
                    {
                        new LintConfigDiagnostic("CFG002", LintSeverity.Error, "The config file can't be read or is larger than 256 KB.", "", 1, 1, path)
                    });
                }
                else
                {
                    var load = LintConfigLoader.Load(text, path);
                    resolved = new CliResolvedConfig(path, Path.GetDirectoryName(path)!, load.Config, load.Diagnostics);
                }
            }

            _cache[key] = resolved;
            return resolved;
        }

        /// <summary>Every config loaded so far.</summary>
        public IReadOnlyList<CliResolvedConfig> Loaded => _cache.Values.ToList();

        /// <summary>'/'-path of <paramref name="fullPath"/> relative to the config root (for ignore globs and fingerprints).</summary>
        public static string RelativeTo(CliResolvedConfig config, string fullPath) => CliFileSystem.ToDisplayPath(fullPath, config.RootFolder);

        /// <summary>Config diagnostics as findings.</summary>
        public static IEnumerable<CliFinding> ToFindings(CliResolvedConfig config, Func<string, string> display) =>
            config.Diagnostics.Select(d => new CliFinding(d.Code, CliRules.NameOf(d.Code), d.Severity == LintSeverity.Off ? LintSeverity.Info : d.Severity,
                string.IsNullOrEmpty(d.JsonPointer) ? d.Message : d.Message + " (" + d.JsonPointer + ")",
                display(d.Path ?? config.Path ?? string.Empty), System.Math.Max(1, d.Line), System.Math.Max(1, d.Column), null, Array.Empty<string>(),
                CliRules.Fingerprint(d.Code, config.Path ?? string.Empty, d.JsonPointer, d.Message)));
    }
}
