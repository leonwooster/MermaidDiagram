using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// File access behind <see cref="LocalIconPackLoaderService"/> (tests use an in-memory fake).
    /// Paths are full paths; implementations may throw I/O exceptions (the loader turns them into warnings).
    /// </summary>
    public interface IIconPackFileSource
    {
        /// <summary>True when <paramref name="path"/> is an existing folder.</summary>
        bool DirectoryExists(string path);

        /// <summary>Full paths of the files under <paramref name="root"/>, at most <paramref name="maxDepth"/> sub-folder levels deep.</summary>
        IEnumerable<string> EnumerateFiles(string root, int maxDepth);

        /// <summary>The file length in bytes; -1 when unknown.</summary>
        long GetLength(string path);

        /// <summary>The file bytes; null when the file is larger than <paramref name="maxBytes"/>.</summary>
        byte[]? ReadAllBytes(string path, long maxBytes);

        /// <summary>The final target of a symlink / junction (file or folder), or null when <paramref name="path"/> is not a link.</summary>
        string? ResolveLinkTarget(string path);
    }

    /// <summary>
    /// Loads a local folder as an icon pack (spec §3.3.4): <c>*.svg</c> icons, <c>*.mmd</c> macros and an
    /// optional root <c>pack.json</c> manifest. Folder and size limits, containment (every file and
    /// symlink target stays inside the folder) and <see cref="SvgSanitizer"/> (Icon profile) on every
    /// SVG. Never throws: problems become warnings, or <see cref="IconPackLoadResult.Error"/>.
    /// </summary>
    public sealed class LocalIconPackLoaderService
    {
        public const int MaxDepth = 3;
        public const int MaxIcons = 500;
        public const int MaxMacros = 100;
        public const long MaxSvgBytes = 256 * 1024;
        public const long MaxMacroBytes = 64 * 1024;
        public const long MaxManifestBytes = 256 * 1024;
        public const long MaxTotalBytes = 16L * 1024 * 1024;

        /// <summary>Files listed before the walk gives up (very large folders).</summary>
        public const int MaxEnumeratedFiles = 20000;

        public const string ManifestFileName = "pack.json";
        public const string OutsideFolderMessage = "points outside the pack folder";

        private static readonly Regex NamePattern = new(@"^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly string[] SkippedFolders = { ".git", "node_modules", "bin", "obj" };

        /// <summary>Longest slug used in a pack id (<c>local-</c> + slug + room for a <c>-NN</c> suffix ≤ 32 chars).</summary>
        private const int MaxPackSlugLength = 22;

        private readonly IIconPackFileSource _files;
        private readonly StringComparison _pathComparison;

        /// <param name="fileSource">Null uses <see cref="PhysicalIconPackFileSource"/>.</param>
        /// <param name="pathComparison">Null: OrdinalIgnoreCase on Windows, Ordinal elsewhere.</param>
        public LocalIconPackLoaderService(IIconPackFileSource? fileSource = null, StringComparison? pathComparison = null)
        {
            _files = fileSource ?? new PhysicalIconPackFileSource();
            _pathComparison = pathComparison ?? (OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        /// <summary>True for folder names the walk never enters: <c>.git</c>, <c>node_modules</c>, <c>bin</c>, <c>obj</c> and hidden (<c>.</c>) folders.</summary>
        public static bool IsSkippedFolderName(string? name) =>
            !string.IsNullOrEmpty(name) && (name.StartsWith('.') || SkippedFolders.Contains(name, StringComparer.OrdinalIgnoreCase));

        /// <summary>
        /// Lower-case, runs of other characters → <c>-</c>, trimmed, at most 64 characters; null when
        /// nothing usable is left.
        /// </summary>
        public static string? Slugify(string? text, int maxLength = 64)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var sb = new StringBuilder();
            foreach (var c in text.Trim().ToLowerInvariant())
            {
                if (c is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(c);
                else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            }
            var slug = sb.ToString().Trim('-');
            if (slug.Length > maxLength) slug = slug.Substring(0, maxLength).TrimEnd('-');
            return slug.Length > 0 && NamePattern.IsMatch(slug) ? slug : null;
        }

        /// <summary>Loads <paramref name="folder"/> as a pack.</summary>
        public IconPackLoadResult LoadFolder(string? folder)
        {
            var warnings = new List<IconPackWarning>();
            try
            {
                return LoadCore(folder, warnings);
            }
            catch (Exception ex)
            {
                return Failure(warnings, "The folder could not be loaded: " + ex.Message);
            }
        }

        private static IconPackLoadResult Failure(List<IconPackWarning> warnings, string error) =>
            new(false, null, warnings.AsReadOnly(), error);

        private sealed class LoadState
        {
            public long TotalRead { get; set; }
            public bool TotalExceeded { get; set; }
        }

        private IconPackLoadResult LoadCore(string? folder, List<IconPackWarning> warnings)
        {
            if (string.IsNullOrWhiteSpace(folder)) return Failure(warnings, "Choose a folder.");

            string root;
            try
            {
                root = Path.GetFullPath(folder.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return Failure(warnings, "The folder path is not valid.");
            }
            root = TrimTrailingSeparators(root);

            if (IsTooBroad(root)) return Failure(warnings, "This folder is too broad for an icon pack. Choose a folder that holds only icons.");

            bool exists;
            try
            {
                exists = _files.DirectoryExists(root);
            }
            catch (Exception ex) when (IsIoException(ex))
            {
                exists = false;
            }
            if (!exists) return Failure(warnings, "The folder was not found.");

            // The folder itself may not be a link to somewhere else.
            var rootTarget = SafeResolve(root);
            if (rootTarget != null && !CrossFileLinkResolverService.IsInsideRoot(rootTarget, root, _pathComparison))
            {
                return Failure(warnings, "The folder is a link to another location. Choose the target folder instead.");
            }

            var state = new LoadState();
            var files = ListFiles(root, warnings);

            var folderName = Path.GetFileName(root);
            string? manifestId = null;
            string? manifestName = null;
            JsonElement? manifestIcons = null;
            JsonElement? manifestMacros = null;
            JsonDocument? manifest = null;
            try
            {
                if (files.TryGetValue(ManifestFileName, out var manifestPath))
                {
                    manifest = ReadManifest(manifestPath, warnings, state);
                    if (manifest != null)
                    {
                        var rootElement = manifest.RootElement;
                        if (GetInt(rootElement, "schema") is int schema && schema > 1)
                        {
                            warnings.Add(new IconPackWarning(ManifestFileName, $"schema {schema} is newer than this app; reading the fields it knows"));
                        }
                        manifestId = GetString(rootElement, "id");
                        manifestName = GetString(rootElement, "name");
                        if (rootElement.TryGetProperty("icons", out var iconArray) && iconArray.ValueKind == JsonValueKind.Array) manifestIcons = iconArray;
                        if (rootElement.TryGetProperty("macros", out var macroArray) && macroArray.ValueKind == JsonValueKind.Array) manifestMacros = macroArray;
                    }
                }

                var slug = Slugify(manifestId, MaxPackSlugLength) ?? Slugify(folderName, MaxPackSlugLength) ?? "pack";
                var packId = IconPackCatalogService.LocalPackPrefix + slug;
                var displayName = Truncate(FirstNonEmpty(manifestName, folderName, slug)!, 80);

                var icons = manifestIcons.HasValue
                    ? LoadManifestIcons(root, files, manifestIcons.Value, packId, warnings, state)
                    : LoadDiscoveredIcons(root, files, packId, warnings, state);
                var macrosList = manifestMacros.HasValue
                    ? LoadManifestMacros(root, files, manifestMacros.Value, packId, warnings, state)
                    : LoadDiscoveredMacros(root, files, packId, warnings, state);

                if (icons.Count == 0 && macrosList.Count == 0)
                {
                    return Failure(warnings, "No SVG icons or .mmd macros were found in this folder.");
                }

                var pack = new IconPack(packId, displayName, IconPackKind.LocalFolder, icons.AsReadOnly(), macrosList.AsReadOnly(), root);
                return new IconPackLoadResult(true, pack, warnings.AsReadOnly(), null);
            }
            finally
            {
                manifest?.Dispose();
            }
        }

        #region Folder walk

        /// <summary>Relative path (with <c>/</c>) → full path of every candidate file, ordinal order.</summary>
        private SortedDictionary<string, string> ListFiles(string root, List<IconPackWarning> warnings)
        {
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var rootForms = new[] { root, TrimTrailingSeparators(SafeFullPath(root) ?? root) };
            var seen = 0;
            try
            {
                foreach (var raw in _files.EnumerateFiles(root, MaxDepth))
                {
                    if (++seen > MaxEnumeratedFiles)
                    {
                        warnings.Add(new IconPackWarning(string.Empty, $"more than {MaxEnumeratedFiles} files; the rest were not scanned"));
                        break;
                    }
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var full = SafeFullPath(raw);
                    if (full == null) continue;

                    var relative = RelativePath(rootForms, full);
                    if (relative == null)
                    {
                        warnings.Add(new IconPackWarning(Path.GetFileName(full), "skipped: " + OutsideFolderMessage));
                        continue;
                    }

                    var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (segments.Length == 0) continue;
                    if (segments.Length - 1 > MaxDepth) continue;
                    if (segments.Take(segments.Length - 1).Any(IsSkippedFolderName)) continue;
                    if (segments[^1].StartsWith('.')) continue;

                    var extension = Path.GetExtension(segments[^1]);
                    var isManifest = segments.Length == 1 && string.Equals(segments[0], ManifestFileName, StringComparison.OrdinalIgnoreCase);
                    if (!isManifest && !extension.Equals(".svg", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".mmd", StringComparison.OrdinalIgnoreCase)) continue;

                    if (!IsContained(root, full, relative, warnings)) continue;
                    result[isManifest ? ManifestFileName : relative] = full;
                }
            }
            catch (Exception ex) when (IsIoException(ex))
            {
                warnings.Add(new IconPackWarning(string.Empty, "some files could not be listed: " + ex.Message));
            }
            return result;
        }

        /// <summary>
        /// The file and every folder between it and the root must be inside the root, also after
        /// resolving symlinks / junctions (<see cref="CrossFileLinkResolverService.IsInsideRoot"/>).
        /// </summary>
        private bool IsContained(string root, string full, string relative, List<IconPackWarning> warnings)
        {
            if (!CrossFileLinkResolverService.IsInsideRoot(full, root, _pathComparison))
            {
                warnings.Add(new IconPackWarning(relative, "skipped: " + OutsideFolderMessage));
                return false;
            }

            var current = full;
            var guard = 0;
            while (guard++ < 64)
            {
                if (string.Equals(TrimTrailingSeparators(current), root, _pathComparison)) break;
                string? target;
                try
                {
                    target = _files.ResolveLinkTarget(current);
                }
                catch (Exception ex) when (IsIoException(ex))
                {
                    warnings.Add(new IconPackWarning(relative, "skipped: the link could not be resolved"));
                    return false;
                }
                if (target != null)
                {
                    var resolved = SafeFullPath(Path.IsPathRooted(target) ? target : Path.Combine(Path.GetDirectoryName(current) ?? root, target));
                    if (resolved == null || !CrossFileLinkResolverService.IsInsideRoot(resolved, root, _pathComparison))
                    {
                        warnings.Add(new IconPackWarning(relative, "skipped: " + OutsideFolderMessage));
                        return false;
                    }
                }
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || parent.Length >= current.Length) break;
                current = parent;
            }
            return true;
        }

        private string? RelativePath(string[] rootForms, string full)
        {
            foreach (var root in rootForms)
            {
                if (!CrossFileLinkResolverService.IsInsideRoot(full, root, _pathComparison)) continue;
                var relative = full.Length > root.Length ? full.Substring(root.Length) : string.Empty;
                return relative.Replace('\\', '/').Trim('/');
            }
            return null;
        }

        private static bool IsTooBroad(string root)
        {
            try
            {
                var pathRoot = Path.GetPathRoot(root);
                if (!string.IsNullOrEmpty(pathRoot) && string.Equals(TrimTrailingSeparators(pathRoot), root, StringComparison.OrdinalIgnoreCase)) return true;
                if (root.Length == 0) return true;
                var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(profile) && string.Equals(TrimTrailingSeparators(Path.GetFullPath(profile)), root,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return true;
            }
            return false;
        }

        #endregion

        #region Manifest

        private JsonDocument? ReadManifest(string path, List<IconPackWarning> warnings, LoadState state)
        {
            var bytes = ReadLimited(path, ManifestFileName, MaxManifestBytes, warnings, state);
            if (bytes == null) return null;
            try
            {
                return JsonDocument.Parse(bytes, new JsonDocumentOptions
                {
                    MaxDepth = 16,
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
            }
            catch (JsonException)
            {
                warnings.Add(new IconPackWarning(ManifestFileName, "not valid JSON; icons and macros were discovered from the files instead"));
                return null;
            }
        }

        /// <summary>Resolves a manifest <c>file</c> value (relative, <c>/</c> or <c>\</c>) to a listed, contained file.</summary>
        private string? ResolveManifestFile(string root, SortedDictionary<string, string> files, string? file, string context, List<IconPackWarning> warnings)
        {
            if (string.IsNullOrWhiteSpace(file))
            {
                warnings.Add(new IconPackWarning(ManifestFileName, $"{context}: missing \"file\""));
                return null;
            }
            var normalized = file.Trim().Replace('\\', '/');
            if (normalized.StartsWith('/') || normalized.Contains(':') || normalized.Split('/').Any(s => s == ".."))
            {
                warnings.Add(new IconPackWarning(Truncate(file, 80), $"skipped: {OutsideFolderMessage}"));
                return null;
            }
            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(s => s != ".").ToArray();
            if (segments.Length == 0) return null;
            var full = SafeFullPath(Path.Combine(new[] { root }.Concat(segments).ToArray()));
            if (full == null || !CrossFileLinkResolverService.IsInsideRoot(full, root, _pathComparison))
            {
                warnings.Add(new IconPackWarning(Truncate(file, 80), $"skipped: {OutsideFolderMessage}"));
                return null;
            }
            var relative = string.Join("/", segments);
            var match = files.Keys.FirstOrDefault(k => string.Equals(k, relative, _pathComparison));
            if (match == null)
            {
                warnings.Add(new IconPackWarning(Truncate(relative, 80), "listed in pack.json but not found (or in a skipped folder)"));
                return null;
            }
            return match;
        }

        private List<IconDefinition> LoadManifestIcons(string root, SortedDictionary<string, string> files, JsonElement array, string packId,
            List<IconPackWarning> warnings, LoadState state)
        {
            var icons = new List<IconDefinition>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in array.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (icons.Count >= MaxIcons)
                {
                    warnings.Add(new IconPackWarning(ManifestFileName, $"more than {MaxIcons} icons; the rest were skipped"));
                    break;
                }
                if (state.TotalExceeded) break;
                var relative = ResolveManifestFile(root, files, GetString(entry, "file"), "icon", warnings);
                if (relative == null) continue;
                var stem = Path.GetFileNameWithoutExtension(relative);
                var name = Unique(Slugify(GetString(entry, "name")) ?? Slugify(stem) ?? "icon", names);
                var title = Truncate(FirstNonEmpty(GetString(entry, "title"), stem, name)!, 100);
                var keywords = GetStringArray(entry, "keywords").Select(k => Truncate(k.Trim().ToLowerInvariant(), 40)).Where(k => k.Length > 0).Distinct().Take(16).ToList();
                var category = Enum.TryParse<IconCategory>(GetString(entry, "category"), true, out var c) && Enum.IsDefined(c) ? c : IconCategory.Generic;
                var fallback = GetString(entry, "architecture")?.Trim().ToLowerInvariant();
                if (fallback == null || !BuiltInIconPacks.ArchitectureFallbacks.Contains(fallback)) fallback = "server";

                var icon = LoadIcon(files[relative], relative, packId, name, title, keywords, category, fallback, warnings, state);
                if (icon != null) icons.Add(icon);
                else names.Remove(name);
            }
            return icons;
        }

        private List<IconMacro> LoadManifestMacros(string root, SortedDictionary<string, string> files, JsonElement array, string packId,
            List<IconPackWarning> warnings, LoadState state)
        {
            var macros = new List<IconMacro>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in array.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (macros.Count >= MaxMacros)
                {
                    warnings.Add(new IconPackWarning(ManifestFileName, $"more than {MaxMacros} macros; the rest were skipped"));
                    break;
                }
                if (state.TotalExceeded) break;
                var relative = ResolveManifestFile(root, files, GetString(entry, "file"), "macro", warnings);
                if (relative == null) continue;
                var stem = Path.GetFileNameWithoutExtension(relative);
                var name = Unique(Slugify(GetString(entry, "name")) ?? Slugify(stem) ?? "macro", names);
                var title = Truncate(FirstNonEmpty(GetString(entry, "title"), stem, name)!, 100);
                var description = Truncate(GetString(entry, "description") ?? string.Empty, 300);
                var macro = LoadMacro(files[relative], relative, packId, name, title, description, GetString(entry, "kind"),
                    GetStringArray(entry, "placeholders"), warnings, state);
                if (macro != null) macros.Add(macro);
                else names.Remove(name);
            }
            return macros;
        }

        #endregion

        #region Discovery

        private List<IconDefinition> LoadDiscoveredIcons(string root, SortedDictionary<string, string> files, string packId,
            List<IconPackWarning> warnings, LoadState state)
        {
            var icons = new List<IconDefinition>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in files.Where(f => f.Key.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)))
            {
                if (icons.Count >= MaxIcons)
                {
                    warnings.Add(new IconPackWarning(string.Empty, $"more than {MaxIcons} SVG files; the rest were skipped"));
                    break;
                }
                if (state.TotalExceeded) break;
                var stem = Path.GetFileNameWithoutExtension(pair.Key);
                var name = Unique(Slugify(stem) ?? "icon", names);
                var icon = LoadIcon(pair.Value, pair.Key, packId, name, Truncate(stem, 100), Array.Empty<string>(), IconCategory.Generic, "server", warnings, state);
                if (icon != null) icons.Add(icon);
                else names.Remove(name);
            }
            return icons;
        }

        private List<IconMacro> LoadDiscoveredMacros(string root, SortedDictionary<string, string> files, string packId,
            List<IconPackWarning> warnings, LoadState state)
        {
            var macros = new List<IconMacro>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in files.Where(f => f.Key.EndsWith(".mmd", StringComparison.OrdinalIgnoreCase)))
            {
                if (macros.Count >= MaxMacros)
                {
                    warnings.Add(new IconPackWarning(string.Empty, $"more than {MaxMacros} .mmd files; the rest were skipped"));
                    break;
                }
                if (state.TotalExceeded) break;
                var stem = Path.GetFileNameWithoutExtension(pair.Key);
                var name = Unique(Slugify(stem) ?? "macro", names);
                var macro = LoadMacro(pair.Value, pair.Key, packId, name, Truncate(stem, 100), string.Empty, null, Array.Empty<string>(), warnings, state);
                if (macro != null) macros.Add(macro);
                else names.Remove(name);
            }
            return macros;
        }

        #endregion

        #region Files

        private IconDefinition? LoadIcon(string fullPath, string relative, string packId, string name, string title,
            IReadOnlyList<string> keywords, IconCategory category, string fallback, List<IconPackWarning> warnings, LoadState state)
        {
            var bytes = ReadLimited(fullPath, relative, MaxSvgBytes, warnings, state);
            if (bytes == null) return null;

            var text = DecodeUtf8(bytes);
            var result = SvgSanitizer.Sanitize(text, SvgSanitizeProfile.Icon);
            if (!result.Success || result.Svg == null)
            {
                warnings.Add(new IconPackWarning(relative, "skipped: " + (result.Error ?? "not a usable SVG")));
                return null;
            }
            if (!SvgSanitizer.TrySplitIcon(result.Svg, out var viewBox, out var body) || body.Trim().Length == 0)
            {
                warnings.Add(new IconPackWarning(relative, "skipped: the SVG has no drawable content"));
                return null;
            }
            if (result.Removed.Count > 0)
            {
                var removed = string.Join(", ", result.Removed.Take(5)) + (result.Removed.Count > 5 ? $" (+{result.Removed.Count - 5} more)" : string.Empty);
                warnings.Add(new IconPackWarning(relative, "cleaned: removed " + removed));
            }
            return new IconDefinition(packId, name, title, keywords, category, viewBox ?? BuiltInIconPacks.ViewBox, body, fallback);
        }

        private IconMacro? LoadMacro(string fullPath, string relative, string packId, string name, string title, string description,
            string? kind, IReadOnlyList<string> declaredPlaceholders, List<IconPackWarning> warnings, LoadState state)
        {
            var bytes = ReadLimited(fullPath, relative, MaxMacroBytes, warnings, state);
            if (bytes == null) return null;
            var template = DecodeUtf8(bytes).Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n', ' ', '\t');
            if (template.Length == 0)
            {
                warnings.Add(new IconPackWarning(relative, "skipped: the file is empty"));
                return null;
            }
            var blocks = MermaidElementLocator.EnumerateBlocks(template, isMarkdown: false);
            if (blocks.Count == 0 || blocks[0].HeaderLine <= 0 || blocks[0].Type == "diagram")
            {
                warnings.Add(new IconPackWarning(relative, "skipped: no Mermaid diagram header"));
                return null;
            }
            var detected = blocks[0].Type;
            var diagramKind = string.IsNullOrWhiteSpace(kind) ? detected : kind.Trim().ToLowerInvariant();
            if (!string.Equals(diagramKind, detected, StringComparison.Ordinal))
            {
                warnings.Add(new IconPackWarning(relative, $"kind \"{Truncate(diagramKind, 30)}\" doesn't match the diagram ({detected}); using {detected}"));
                diagramKind = detected;
            }

            var placeholders = new List<string>();
            foreach (var p in declaredPlaceholders.Concat(IconPackCatalogService.FindPlaceholders(template)))
            {
                if (Regex.IsMatch(p, @"^[A-Za-z][A-Za-z0-9_-]{0,31}$") && !placeholders.Contains(p, StringComparer.Ordinal)) placeholders.Add(p);
            }
            return new IconMacro(packId, name, title, description, diagramKind, template, placeholders.AsReadOnly());
        }

        /// <summary>Reads a file within the per-file and total limits; null (with a warning) otherwise.</summary>
        private byte[]? ReadLimited(string fullPath, string relative, long maxBytes, List<IconPackWarning> warnings, LoadState state)
        {
            if (state.TotalExceeded) return null;
            try
            {
                var length = _files.GetLength(fullPath);
                if (length > maxBytes)
                {
                    warnings.Add(new IconPackWarning(relative, $"larger than {maxBytes / 1024} KB, skipped"));
                    return null;
                }
                if (state.TotalRead + System.Math.Max(0, length) > MaxTotalBytes)
                {
                    state.TotalExceeded = true;
                    warnings.Add(new IconPackWarning(string.Empty, $"more than {MaxTotalBytes / (1024 * 1024)} MB in total; the rest were skipped"));
                    return null;
                }
                var bytes = _files.ReadAllBytes(fullPath, maxBytes);
                if (bytes == null || bytes.Length > maxBytes)
                {
                    warnings.Add(new IconPackWarning(relative, $"larger than {maxBytes / 1024} KB, skipped"));
                    return null;
                }
                state.TotalRead += bytes.Length;
                if (state.TotalRead > MaxTotalBytes)
                {
                    state.TotalExceeded = true;
                    warnings.Add(new IconPackWarning(string.Empty, $"more than {MaxTotalBytes / (1024 * 1024)} MB in total; the rest were skipped"));
                    return null;
                }
                return bytes;
            }
            catch (Exception ex) when (IsIoException(ex))
            {
                warnings.Add(new IconPackWarning(relative, "skipped: could not be read (" + ex.GetType().Name + ")"));
                return null;
            }
        }

        private static string DecodeUtf8(byte[] bytes)
        {
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            return new UTF8Encoding(false, false).GetString(bytes, offset, bytes.Length - offset);
        }

        #endregion

        #region Helpers

        private string? SafeResolve(string path)
        {
            try
            {
                return _files.ResolveLinkTarget(path);
            }
            catch (Exception ex) when (IsIoException(ex))
            {
                return null;
            }
        }

        private static string? SafeFullPath(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return null;
            }
        }

        private static string TrimTrailingSeparators(string path)
        {
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length == 0 ? path : trimmed;
        }

        private static bool IsIoException(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException;

        private static string Unique(string name, HashSet<string> taken)
        {
            if (taken.Add(name)) return name;
            for (var n = 2; ; n++)
            {
                var suffix = "-" + n;
                var stem = name.Length + suffix.Length > 64 ? name.Substring(0, 64 - suffix.Length).TrimEnd('-') : name;
                if (taken.Add(stem + suffix)) return stem + suffix;
            }
        }

        private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

        private static string Truncate(string value, int max) => value.Length <= max ? value : value.Substring(0, max);

        private static string? GetString(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static int? GetInt(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n)
                ? n
                : null;

        private static IReadOnlyList<string> GetStringArray(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<string>();
            }
            return value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString() ?? string.Empty)
                .Where(v => v.Length > 0).Take(64).ToList();
        }

        #endregion
    }

    /// <summary>
    /// The real file system for <see cref="LocalIconPackLoaderService"/>. Walks with an explicit stack,
    /// prunes skipped folders before enumerating them and never follows folder links (a linked
    /// file is listed; the loader checks where it points). Unreadable folders are skipped.
    /// </summary>
    public sealed class PhysicalIconPackFileSource : IIconPackFileSource
    {
        public bool DirectoryExists(string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

        public IEnumerable<string> EnumerateFiles(string root, int maxDepth)
        {
            var stack = new Stack<(string Path, int Depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0)
            {
                var (directory, depth) = stack.Pop();
                List<FileSystemInfo> children;
                try
                {
                    children = new DirectoryInfo(directory).EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.Ordinal).ToList();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    System.Diagnostics.Debug.WriteLine($"Skipping unreadable folder '{directory}': {ex.Message}");
                    continue;
                }

                var subdirectories = new List<string>();
                foreach (var child in children)
                {
                    var isDirectory = (child.Attributes & FileAttributes.Directory) != 0;
                    if (isDirectory)
                    {
                        if ((child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (depth < maxDepth && !LocalIconPackLoaderService.IsSkippedFolderName(child.Name)) subdirectories.Add(child.FullName);
                        continue;
                    }
                    yield return child.FullName;
                }
                for (var i = subdirectories.Count - 1; i >= 0; i--) stack.Push((subdirectories[i], depth + 1));
            }
        }

        public long GetLength(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists ? info.Length : -1;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                return -1;
            }
        }

        public byte[]? ReadAllBytes(string path, long maxBytes)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > maxBytes) return null;
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }

        public string? ResolveLinkTarget(string path)
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (info.LinkTarget == null) return null;
            return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.LinkTarget;
        }
    }
}
