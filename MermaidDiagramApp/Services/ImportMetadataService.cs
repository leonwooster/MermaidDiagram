using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Reads and writes the <c>%% mermaid-import:</c> line 2 of generated diagrams (v2.0 P2, spec §4.5):
/// <code>%% mermaid-import: v=1 source="src/Shop" kind=folder mode=ClassDiagram depth=6 maxNodes=150 maxFiles=2000 maxFileBytes=524288 gitignore=true external=false inputs=3f9a1c0d7e2b4a11</code>
/// Pure and deterministic (no timestamps); drift-safe because <see cref="PrDiagramDiffService.CanonicalizeForDrift"/>
/// drops every <c>%%</c> line. UNC (<c>\\server</c>) and URL sources are refused.
/// </summary>
public static class ImportMetadataService
{
    public const string Prefix = "%% mermaid-import:";
    public const int CurrentVersion = 1;
    public const int InputsHashLength = 16;

    /// <summary>Leading lines of a block that are searched for the metadata line.</summary>
    public const int MaxLeadingLines = 20;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly Regex MetadataLine = new(@"^\s*%%\s*mermaid-import\s*:(?<body>.*)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex Pair = new(@"\G\s*(?<key>[A-Za-z][A-Za-z0-9_-]*)\s*=\s*(?:""(?<q>[^""]*)""|(?<v>[^\s""]+))",
        RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex UrlScheme = new("^[A-Za-z][A-Za-z0-9+.-]+:", RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex HashPattern = new("^[0-9a-f]{16}$", RegexOptions.CultureInvariant, RegexTimeout);

    // ------------------------------------------------------------------ format

    /// <summary>The metadata line (no trailing newline). Sources use '/' separators; <c>"</c> is removed.</summary>
    public static string Format(ImportMetadata meta)
    {
        if (meta == null) throw new ArgumentNullException(nameof(meta));
        var source = NormalizeSource(meta.Source);
        var builder = new StringBuilder(Prefix.Length + 200);
        builder.Append(Prefix);
        builder.Append(" v=").Append(Int(System.Math.Max(1, meta.Version)));
        builder.Append(" source=\"").Append(source).Append('"');
        builder.Append(" kind=").Append(meta.Kind == ImportSourceKind.File ? "file" : "folder");
        builder.Append(" mode=").Append(Enum.IsDefined(meta.Mode) ? meta.Mode.ToString() : nameof(CodebaseDiagramMode.Auto));
        builder.Append(" depth=").Append(Int(meta.MaxDepth));
        builder.Append(" maxNodes=").Append(Int(meta.MaxNodes));
        builder.Append(" maxFiles=").Append(Int(meta.MaxFiles));
        builder.Append(" maxFileBytes=").Append(meta.MaxFileBytes.ToString(CultureInfo.InvariantCulture));
        builder.Append(" gitignore=").Append(meta.RespectGitIgnore ? "true" : "false");
        builder.Append(" external=").Append(meta.IncludeExternal ? "true" : "false");
        var hash = (meta.InputsHash ?? string.Empty).Trim().ToLowerInvariant();
        builder.Append(" inputs=").Append(hash.Length == 0 ? "0000000000000000" : hash);
        return builder.ToString();
    }

    /// <summary>Metadata for the options a generation ran with (<paramref name="resolvedMode"/> replaces Auto).</summary>
    public static ImportMetadata FromOptions(CodebaseGenerationOptions options, CodebaseDiagramMode resolvedMode, string inputsHash)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        var isFile = !string.IsNullOrWhiteSpace(options.SourceFile);
        var source = isFile ? options.SourceFile!.Trim() : (options.RootPath ?? string.Empty).Trim();
        return new ImportMetadata(CurrentVersion, source, isFile ? ImportSourceKind.File : ImportSourceKind.Folder, resolvedMode,
            options.MaxDepth, options.MaxNodes, options.MaxFiles, options.MaxFileBytes, options.RespectGitIgnore,
            options.IncludeExternalDependencies, inputsHash ?? string.Empty);
    }

    // ------------------------------------------------------------------ parse

    /// <summary>
    /// Finds and parses the metadata line among the leading <c>%%</c>/blank lines of
    /// <paramref name="blockText"/> (a diagram body, or a single metadata line).
    /// </summary>
    public static bool TryParse(string blockText, out ImportMetadata meta, out string? error) =>
        TryParse(blockText, out meta, out error, out _);

    /// <summary>As <see cref="TryParse(string, out ImportMetadata, out string?)"/>; unknown keys are reported in <paramref name="warnings"/>.</summary>
    public static bool TryParse(string blockText, out ImportMetadata meta, out string? error, out IReadOnlyList<string> warnings)
    {
        meta = null!;
        error = null;
        var warningList = new List<string>();
        warnings = warningList;

        if (!TryFindMetadataLine(blockText, out _, out var body))
        {
            error = "No mermaid-import metadata line was found.";
            return false;
        }

        return TryParseBody(body, warningList, out meta, out error);
    }

    /// <summary>0-based index (within <paramref name="blockText"/>'s lines) of the metadata line; false when there is none.</summary>
    public static bool TryFindMetadataLine(string? blockText, out int lineIndex, out string body)
    {
        lineIndex = -1;
        body = string.Empty;
        if (string.IsNullOrEmpty(blockText)) return false;
        var lines = MarkdownFenceScanner.SplitLines(blockText);
        for (var i = 0; i < lines.Length && i < MaxLeadingLines; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0) continue;
            if (!trimmed.StartsWith("%%", StringComparison.Ordinal)) return false;
            Match match;
            try { match = MetadataLine.Match(lines[i]); }
            catch (RegexMatchTimeoutException) { continue; }
            if (!match.Success) continue;
            lineIndex = i;
            body = match.Groups["body"].Value;
            return true;
        }

        return false;
    }

    private static bool TryParseBody(string body, List<string> warnings, out ImportMetadata meta, out string? error)
    {
        meta = null!;
        error = null;
        var defaults = new CodebaseGenerationOptions("x");
        int? version = null;
        string? source = null;
        var kind = ImportSourceKind.Folder;
        CodebaseDiagramMode? mode = null;
        var depth = defaults.MaxDepth;
        var maxNodes = defaults.MaxNodes;
        var maxFiles = defaults.MaxFiles;
        var maxFileBytes = defaults.MaxFileBytes;
        var gitignore = defaults.RespectGitIgnore;
        var external = defaults.IncludeExternalDependencies;
        var inputs = string.Empty;

        var text = body.Trim();
        var position = 0;
        while (position < text.Length)
        {
            Match pair;
            try { pair = Pair.Match(text, position); }
            catch (RegexMatchTimeoutException)
            {
                error = "The mermaid-import line took too long to read.";
                return false;
            }

            if (!pair.Success)
            {
                error = $"Can't read the mermaid-import line near '{Truncate(text.Substring(position).Trim())}'. Use key=value pairs.";
                return false;
            }

            position = pair.Index + pair.Length;
            var key = pair.Groups["key"].Value;
            var value = pair.Groups["q"].Success ? pair.Groups["q"].Value : pair.Groups["v"].Value;
            switch (key.ToLowerInvariant())
            {
                case "v":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) || v < 1)
                    {
                        error = "mermaid-import v must be a positive number.";
                        return false;
                    }
                    version = v;
                    break;
                case "source":
                    source = value.Trim();
                    break;
                case "kind":
                    if (value.Equals("folder", StringComparison.OrdinalIgnoreCase)) kind = ImportSourceKind.Folder;
                    else if (value.Equals("file", StringComparison.OrdinalIgnoreCase)) kind = ImportSourceKind.File;
                    else { error = "mermaid-import kind must be folder or file."; return false; }
                    break;
                case "mode":
                    if (!TryParseMode(value, out var parsedMode))
                    {
                        error = $"Unknown mermaid-import mode '{Truncate(value)}'.";
                        return false;
                    }
                    mode = parsedMode;
                    break;
                case "depth":
                case "maxdepth":
                    if (!TryParseInt(value, out depth)) { error = "mermaid-import depth must be a positive number."; return false; }
                    break;
                case "maxnodes":
                    if (!TryParseInt(value, out maxNodes)) { error = "mermaid-import maxNodes must be a positive number."; return false; }
                    break;
                case "maxfiles":
                    if (!TryParseInt(value, out maxFiles)) { error = "mermaid-import maxFiles must be a positive number."; return false; }
                    break;
                case "maxfilebytes":
                    if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out maxFileBytes) || maxFileBytes <= 0)
                    {
                        error = "mermaid-import maxFileBytes must be a positive number.";
                        return false;
                    }
                    break;
                case "gitignore":
                    if (!TryParseBool(value, out gitignore)) { error = "mermaid-import gitignore must be true or false."; return false; }
                    break;
                case "external":
                    if (!TryParseBool(value, out external)) { error = "mermaid-import external must be true or false."; return false; }
                    break;
                case "inputs":
                    var hash = value.Trim().ToLowerInvariant();
                    if (!IsHash(hash)) warnings.Add("mermaid-import inputs is not a 16-digit hex hash; the diagram will always look stale.");
                    inputs = hash;
                    break;
                default:
                    warnings.Add($"Unknown mermaid-import key '{Truncate(key)}' ignored.");
                    break;
            }
        }

        if (version == null)
        {
            error = "mermaid-import needs v=1.";
            return false;
        }

        if (version > CurrentVersion)
        {
            error = $"This diagram was imported by a newer version (mermaid-import v={version.Value.ToString(CultureInfo.InvariantCulture)}).";
            return false;
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            error = "mermaid-import needs source=\"<folder or file>\".";
            return false;
        }

        if (!IsAllowedSource(source, out var sourceError))
        {
            error = sourceError;
            return false;
        }

        if (mode == null)
        {
            error = "mermaid-import needs mode=<mode>.";
            return false;
        }

        // Clamp through the options record so metadata can never ask for a runaway scan.
        var clamped = new CodebaseGenerationOptions("x") { MaxDepth = depth, MaxNodes = maxNodes, MaxFiles = maxFiles, MaxFileBytes = maxFileBytes };
        meta = new ImportMetadata(version.Value, source, kind, mode.Value, clamped.MaxDepth, clamped.MaxNodes, clamped.MaxFiles, clamped.MaxFileBytes,
            gitignore, external, inputs);
        return true;
    }

    /// <summary>Enum names (<c>ClassDiagram</c>, any case) or the CLI names (<c>class</c>, <c>projects</c>, …).</summary>
    internal static bool TryParseMode(string? value, out CodebaseDiagramMode mode)
    {
        mode = CodebaseDiagramMode.Auto;
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0 || char.IsDigit(trimmed[0]) || trimmed[0] == '-') return false;
        if (Enum.TryParse(trimmed, ignoreCase: true, out mode) && Enum.IsDefined(mode)) return true;
        return CliPrDiffOptionsParser.TryParseGeneratorMode(trimmed, out mode);
    }

    /// <summary>False for UNC (<c>\\server\share</c>, <c>//server/share</c>), device paths and URLs (<c>scheme://</c>, <c>file:</c>).</summary>
    public static bool IsAllowedSource(string? source, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(source) || source.IndexOf('\0') >= 0 || source.Any(char.IsControl))
        {
            error = "The mermaid-import source is empty or invalid.";
            return false;
        }

        var s = source.Trim();
        if (s.StartsWith(@"\\", StringComparison.Ordinal) || s.StartsWith("//", StringComparison.Ordinal)
            || s.StartsWith(@"\/", StringComparison.Ordinal) || s.StartsWith(@"/\", StringComparison.Ordinal))
        {
            error = "Network (UNC) sources are not allowed in mermaid-import metadata.";
            return false;
        }

        bool looksLikeUrl;
        try { looksLikeUrl = s.Contains("://", StringComparison.Ordinal) || UrlScheme.IsMatch(s); }
        catch (RegexMatchTimeoutException) { looksLikeUrl = true; }
        if (looksLikeUrl)
        {
            error = "URL sources are not allowed in mermaid-import metadata.";
            return false;
        }

        return true;
    }

    // ------------------------------------------------------------------ resolve

    /// <summary>
    /// Generation options for <paramref name="meta"/>: a relative source is resolved against
    /// <paramref name="documentFolder"/> (required then); a file source sets
    /// <see cref="CodebaseGenerationOptions.SourceFile"/> with its folder as the root.
    /// <see cref="CodebaseGenerationOptions.EmbedImportMetadata"/> is true. Does not touch the disk.
    /// </summary>
    public static CodebaseGenerationOptions ToOptions(ImportMetadata meta, string documentFolder)
    {
        if (meta == null) throw new ArgumentNullException(nameof(meta));
        var full = ResolveSourcePath(meta.Source, documentFolder);
        var isFile = meta.Kind == ImportSourceKind.File;
        var root = isFile ? (Path.GetDirectoryName(full) ?? string.Empty) : full;
        return new CodebaseGenerationOptions(root)
        {
            Mode = meta.Mode,
            SourceFile = isFile ? full : null,
            MaxDepth = meta.MaxDepth,
            MaxNodes = meta.MaxNodes,
            MaxFiles = meta.MaxFiles,
            MaxFileBytes = meta.MaxFileBytes,
            RespectGitIgnore = meta.RespectGitIgnore,
            IncludeExternalDependencies = meta.IncludeExternal,
            EmbedImportMetadata = true
        };
    }

    /// <summary>
    /// <see cref="ToOptions"/> plus validation: UNC/URL refused, a relative source needs a saved
    /// document, and the folder/file must exist (injectable checks for tests). Never throws.
    /// </summary>
    public static bool TryResolve(ImportMetadata meta, string? documentFolder, out CodebaseGenerationOptions options, out string? error,
                                  Func<string, bool>? directoryExists = null, Func<string, bool>? fileExists = null)
    {
        options = null!;
        error = null;
        if (meta == null)
        {
            error = "No import metadata.";
            return false;
        }

        if (!IsAllowedSource(meta.Source, out error)) return false;
        var native = meta.Source.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (!Path.IsPathRooted(native) && string.IsNullOrWhiteSpace(documentFolder))
        {
            error = "Save the document first: the import source is relative to the document's folder.";
            return false;
        }

        try
        {
            options = ToOptions(meta, documentFolder ?? string.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            error = "The import source is not a valid path.";
            return false;
        }

        var exists = meta.Kind == ImportSourceKind.File
            ? (fileExists ?? File.Exists)(options.SourceFile!)
            : (directoryExists ?? Directory.Exists)(options.RootPath);
        if (!exists)
        {
            error = meta.Kind == ImportSourceKind.File
                ? $"The imported file no longer exists: {NormalizeSource(meta.Source)}"
                : $"The imported folder no longer exists: {NormalizeSource(meta.Source)}";
            return false;
        }

        return true;
    }

    /// <summary>Absolute path of <paramref name="source"/> (relative ones against <paramref name="documentFolder"/>).</summary>
    public static string ResolveSourcePath(string source, string? documentFolder)
    {
        var native = (source ?? string.Empty).Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var combined = Path.IsPathRooted(native) || string.IsNullOrWhiteSpace(documentFolder) ? native : Path.Combine(documentFolder, native);
        var full = Path.GetFullPath(combined.Length == 0 ? "." : combined);
        var trimmed = Path.TrimEndingDirectorySeparator(full);
        return trimmed.Length == 0 ? full : trimmed;
    }

    // ------------------------------------------------------------------ relativize

    /// <summary>
    /// <paramref name="meta"/> with its source made relative to <paramref name="documentFolder"/>
    /// ('/' separators, <c>.</c> for the folder itself). Unchanged when the source is already
    /// relative, the folder is blank, or no relative path exists (another drive).
    /// </summary>
    public static ImportMetadata Relativize(ImportMetadata meta, string documentFolder)
    {
        if (meta == null) throw new ArgumentNullException(nameof(meta));
        var relative = RelativizeSource(meta.Source, documentFolder);
        return relative == null ? meta : meta with { Source = relative };
    }

    /// <summary>
    /// Rewrites every metadata line of <paramref name="documentText"/> whose source is absolute to a
    /// source relative to <paramref name="documentFolder"/> (called on first save). Other lines and
    /// line endings are untouched; returns the input instance when nothing changes.
    /// </summary>
    public static string RelativizeText(string documentText, string documentFolder)
    {
        if (string.IsNullOrEmpty(documentText) || string.IsNullOrWhiteSpace(documentFolder)) return documentText;
        if (documentText.IndexOf("mermaid-import", StringComparison.OrdinalIgnoreCase) < 0) return documentText;

        var builder = new StringBuilder(documentText.Length + 16);
        var changed = false;
        var start = 0;
        while (start <= documentText.Length)
        {
            var end = documentText.IndexOf('\n', start);
            var lineEnd = end < 0 ? documentText.Length : end;
            var contentEnd = lineEnd > start && documentText[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            var line = documentText.Substring(start, contentEnd - start);
            var replaced = line;
            Match match;
            try { match = MetadataLine.Match(line); }
            catch (RegexMatchTimeoutException) { match = Match.Empty; }
            if (match.Success && TryParseBody(match.Groups["body"].Value, new List<string>(), out var meta, out _))
            {
                var relative = Relativize(meta, documentFolder);
                if (!ReferenceEquals(relative, meta))
                {
                    var indent = line.Substring(0, line.Length - line.TrimStart().Length);
                    replaced = indent + Format(relative);
                    changed = true;
                }
            }

            builder.Append(replaced).Append(documentText, contentEnd, lineEnd - contentEnd);
            if (end < 0) break;
            builder.Append('\n');
            start = end + 1;
        }

        return changed ? builder.ToString() : documentText;
    }

    private static string? RelativizeSource(string source, string? documentFolder)
    {
        if (string.IsNullOrWhiteSpace(documentFolder) || !IsAllowedSource(source, out _)) return null;
        var native = source.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (!Path.IsPathRooted(native)) return null;
        try
        {
            var full = Path.GetFullPath(native);
            var folder = Path.GetFullPath(documentFolder);
            var relative = Path.GetRelativePath(folder, full);
            if (Path.IsPathRooted(relative)) return null; // different drive
            relative = relative.Replace('\\', '/');
            return relative.Length == 0 ? "." : relative;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ inputs hash

    /// <summary>Lower-case hex SHA-256 of the UTF-8 bytes of <paramref name="content"/>.</summary>
    public static string Sha256Hex(string? content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content ?? string.Empty))).ToLowerInvariant();

    /// <summary>
    /// First 16 hex characters of SHA-256 over <c>relPath\0contentHash\n</c> for every input, sorted
    /// ordinally by path ('\' normalised to '/'; duplicate paths keep the first). A null content
    /// hash counts as the empty string (folder-architecture diagrams only depend on file names).
    /// </summary>
    public static string ComputeInputsHash(IEnumerable<(string RelativePath, string? ContentSha256)> inputs)
    {
        var builder = new StringBuilder();
        foreach (var (path, hash) in (inputs ?? Array.Empty<(string, string?)>())
                     .Where(i => i.RelativePath != null)
                     .Select(i => (Path: i.RelativePath.Replace('\\', '/'), Hash: i.ContentSha256 ?? string.Empty))
                     .GroupBy(i => i.Path, StringComparer.Ordinal).Select(g => g.First())
                     .OrderBy(i => i.Path, StringComparer.Ordinal))
        {
            builder.Append(path).Append('\0').Append(hash).Append('\n');
        }

        return Sha256Hex(builder.ToString()).Substring(0, InputsHashLength);
    }

    /// <summary>True for exactly 16 lower-case hex digits.</summary>
    public static bool IsHash(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        try { return HashPattern.IsMatch(value); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    // ------------------------------------------------------------------ helpers

    private static string NormalizeSource(string? source) =>
        (source ?? string.Empty).Trim().Replace('\\', '/').Replace("\"", string.Empty, StringComparison.Ordinal)
            .Replace('\r', ' ').Replace('\n', ' ');

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool TryParseInt(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

    private static bool TryParseBool(string text, out bool value)
    {
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase)) { value = true; return true; }
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase)) { value = false; return true; }
        value = false;
        return false;
    }

    private static string Truncate(string text) => text.Length <= 40 ? text : text.Substring(0, 40) + "…";
}
