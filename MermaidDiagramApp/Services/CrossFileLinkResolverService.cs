using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Decides what a link in a workspace document (Markdown <c>[x](target)</c>, Mermaid
/// <c>click X "target"</c>, a preview click) points at: a Markdown/Mermaid file inside the
/// workspace (with an optional <c>#heading</c>, <c>#diagram-N</c> or <c>#L42</c> anchor), an
/// external http(s) URL, an anchor in the current file, or something broken or blocked. Never
/// throws, never touches the network and never launches local files. File-system access goes
/// through injectable delegates so the rules are testable on any OS.
/// </summary>
public sealed class CrossFileLinkResolverService
{
    /// <summary>Longer targets are rejected as invalid.</summary>
    public const int MaxTargetLength = 2048;

    /// <summary>Reason text for links outside the opened folder (prefix of the full message).</summary>
    public const string OutsideWorkspacePrefix = "Outside the workspace: ";

    public const string NetworkPathMessage = "Network paths are blocked";
    public const string AbsolutePathMessage = "Absolute paths are blocked";
    public const string UnsupportedFileTypeMessage = "Only Markdown and Mermaid files open from links";
    public const string RootRelativeNeedsWorkspaceMessage = "Open the folder to follow root-relative links";
    public const string SaveFirstMessage = "Save the file first to follow relative links";
    public const string InvalidLinkMessage = "Invalid link";
    public const string CredentialsMessage = "Links with credentials are blocked";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex SchemePattern = new(@"^(?<scheme>[a-z][a-z0-9+.\-]*):", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex DiagramFragment = new(@"^diagram-(?<n>\d{1,9})$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);
    private static readonly Regex LineFragment = new(@"^L(?<n>\d{1,9})$", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly char[] InvalidPathCharacters = { '\0', '<', '>', '|', '"', '?', '*', ':' };

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string?> _resolveLinkTarget;
    private readonly StringComparison _pathComparison;

    /// <param name="fileExists">Null uses <see cref="File.Exists"/>.</param>
    /// <param name="resolveLinkTarget">
    /// Path → final target when the path is a symlink / junction, else null. Null uses
    /// <see cref="FileSystemInfo.ResolveLinkTarget(bool)"/>. Called for the target and each folder between it and the root.
    /// </param>
    /// <param name="pathComparison">Null: OrdinalIgnoreCase on Windows, Ordinal elsewhere.</param>
    public CrossFileLinkResolverService(Func<string, bool>? fileExists = null, Func<string, string?>? resolveLinkTarget = null,
                                        StringComparison? pathComparison = null)
    {
        _fileExists = fileExists ?? SafeFileExists;
        _resolveLinkTarget = resolveLinkTarget ?? DefaultResolveLinkTarget;
        _pathComparison = pathComparison ?? (OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>The comparison used for containment checks.</summary>
    public StringComparison PathComparison => _pathComparison;

    /// <summary>
    /// Resolves <paramref name="rawTarget"/> as written in (or clicked from) <paramref name="activeFilePath"/>.
    /// Relative paths are contained in <paramref name="workspaceRoot"/> (or the active file's folder
    /// when no folder is open). See spec §3.2.4 for the rule order.
    /// </summary>
    public CrossFileLinkResolution Resolve(string? rawTarget, string? activeFilePath, string? workspaceRoot)
    {
        try
        {
            return ResolveCore(rawTarget, activeFilePath, string.IsNullOrWhiteSpace(workspaceRoot) ? null : workspaceRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException
                                       or UnauthorizedAccessException or System.Security.SecurityException or RegexMatchTimeoutException
                                       or UriFormatException)
        {
            return Broken(BrokenLinkReason.InvalidPath, InvalidLinkMessage);
        }
    }

    private CrossFileLinkResolution ResolveCore(string? rawTarget, string? activeFilePath, string? workspaceRoot)
    {
        // 1. Null, blank or too long
        if (string.IsNullOrWhiteSpace(rawTarget) || rawTarget.Length > MaxTargetLength)
        {
            return Broken(BrokenLinkReason.InvalidPath, InvalidLinkMessage);
        }

        // 2. Trim, strip <…>, HTML-decode, compact for the scheme check
        var target = rawTarget.Trim();
        if (target.Length >= 2 && target[0] == '<' && target[^1] == '>') target = target.Substring(1, target.Length - 2).Trim();
        var decoded = MermaidSourceEditService.DecodeLinkEntities(target).Trim();
        var compactRaw = MermaidSourceEditService.CompactForSchemeCheck(target);
        var compact = MermaidSourceEditService.CompactForSchemeCheck(decoded);
        if (compact.Length == 0) return Broken(BrokenLinkReason.InvalidPath, InvalidLinkMessage);

        // 3. Protocol-relative / UNC / leading backslash
        if (IsNetworkLike(compact) || IsNetworkLike(compactRaw))
        {
            return Blocked(BrokenLinkReason.OutsideWorkspace, NetworkPathMessage);
        }

        // 4. Schemes (a single letter is a drive, handled by 5)
        foreach (var candidate in new[] { compact, compactRaw })
        {
            var scheme = SchemePattern.Match(candidate);
            if (!scheme.Success || scheme.Groups["scheme"].Value.Length == 1) continue;

            var name = scheme.Groups["scheme"].Value;
            if (name is "http" or "https" && ReferenceEquals(candidate, compact))
            {
                if (Uri.TryCreate(decoded, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                    && !string.IsNullOrEmpty(uri.Host))
                {
                    if (!string.IsNullOrEmpty(uri.UserInfo)) return Blocked(BrokenLinkReason.BlockedScheme, CredentialsMessage);
                    return new CrossFileLinkResolution(CrossFileLinkKind.ExternalUrl, null, null, null) { ExternalUrl = uri.AbsoluteUri };
                }
                return Blocked(BrokenLinkReason.BlockedScheme, InvalidLinkMessage);
            }
            if (name is "http" or "https") continue; // raw form; the decoded form decides
            return Blocked(BrokenLinkReason.BlockedScheme, $"{name}: links are blocked");
        }

        // 5. Drive-rooted
        if (compact.Length >= 2 && char.IsAsciiLetter(compact[0]) && compact[1] == ':')
        {
            return Blocked(BrokenLinkReason.OutsideWorkspace, AbsolutePathMessage);
        }

        // 6. Fragment, percent-decoding, invalid characters
        var hash = decoded.IndexOf('#');
        var pathPart = hash >= 0 ? decoded.Substring(0, hash) : decoded;
        var fragment = hash >= 0 ? decoded.Substring(hash + 1) : null;
        pathPart = Uri.UnescapeDataString(pathPart).Trim();
        if (pathPart.IndexOfAny(InvalidPathCharacters) >= 0 || pathPart.Any(char.IsControl))
        {
            return Broken(BrokenLinkReason.InvalidPath, InvalidLinkMessage);
        }
        if (IsNetworkLike(pathPart.Replace('\\', '/')) || (pathPart.Length > 0 && pathPart[0] == '\\'))
        {
            return Blocked(BrokenLinkReason.OutsideWorkspace, NetworkPathMessage);
        }

        // 7. Anchor only
        if (pathPart.Length == 0)
        {
            if (fragment == null) return Broken(BrokenLinkReason.InvalidPath, InvalidLinkMessage);
            var relative = activeFilePath != null && workspaceRoot != null ? SafeRelative(workspaceRoot, activeFilePath) : null;
            return ApplyFragment(new CrossFileLinkResolution(CrossFileLinkKind.AnchorOnly, activeFilePath, relative, null), fragment);
        }

        // 8. Base folder and containment
        var normalizedPath = pathPart.Replace('\\', '/');
        var rootRelative = normalizedPath.StartsWith("/", StringComparison.Ordinal);
        string baseFolder;
        if (rootRelative)
        {
            if (workspaceRoot == null) return Broken(BrokenLinkReason.InvalidPath, RootRelativeNeedsWorkspaceMessage);
            baseFolder = workspaceRoot;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(activeFilePath)) return Broken(BrokenLinkReason.InvalidPath, SaveFirstMessage);
            baseFolder = Path.GetDirectoryName(Path.GetFullPath(activeFilePath)) ?? string.Empty;
        }

        var containmentRoot = workspaceRoot ?? (string.IsNullOrWhiteSpace(activeFilePath) ? null : Path.GetDirectoryName(Path.GetFullPath(activeFilePath)));
        if (string.IsNullOrEmpty(baseFolder) || string.IsNullOrEmpty(containmentRoot))
        {
            return Broken(BrokenLinkReason.InvalidPath, SaveFirstMessage);
        }

        var relativeToBase = normalizedPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(baseFolder, relativeToBase));
        if (!IsInsideRoot(full, containmentRoot, _pathComparison))
        {
            return Blocked(BrokenLinkReason.OutsideWorkspace, OutsideWorkspacePrefix + Shorten(pathPart));
        }

        // 9. Symlink / junction escape (the target and every folder between it and the root)
        if (EscapesThroughLink(full, containmentRoot))
        {
            return Blocked(BrokenLinkReason.OutsideWorkspace, OutsideWorkspacePrefix + Shorten(pathPart));
        }

        // 10. File type
        if (!WorkspaceIndexService.IsSupportedFile(full))
        {
            return Blocked(BrokenLinkReason.UnsupportedFileType, UnsupportedFileTypeMessage);
        }

        // 11. Existence
        if (!_fileExists(full))
        {
            return Broken(BrokenLinkReason.FileNotFound, "Not found: " + Shorten(pathPart)) with { FullPath = full };
        }

        // 12. Local file with its fragment
        var local = new CrossFileLinkResolution(CrossFileLinkKind.LocalFile, full, SafeRelative(containmentRoot, full), null);
        return fragment == null ? local : ApplyFragment(local, fragment);
    }

    /// <summary>
    /// The 1-based line an anchor points at in <paramref name="targetText"/>: the diagram's fence
    /// line (Markdown) or header line (<c>.mmd</c>), the <c>#L</c> line when it exists, or the
    /// matching heading (github-slugger slugs). Null when the anchor doesn't match or there is none.
    /// </summary>
    public static int? ResolveAnchorLine(string? targetText, bool isMarkdown, CrossFileLinkResolution resolution)
    {
        if (resolution == null) return null;
        try
        {
            if (resolution.DiagramIndex is int index)
            {
                var blocks = MermaidElementLocator.EnumerateBlocks(targetText, isMarkdown);
                if (index < 0 || index >= blocks.Count) return null;
                var block = blocks[index];
                if (isMarkdown) return block.FenceLine;
                return block.HeaderLine > 0 ? block.HeaderLine : block.ContentStartLine;
            }

            if (resolution.Line is int line)
            {
                var count = MarkdownFenceScanner.SplitLines(targetText).Length;
                return line >= 1 && line <= count ? line : null;
            }

            if (!string.IsNullOrEmpty(resolution.Anchor))
            {
                if (!isMarkdown) return null;
                var anchor = resolution.Anchor;
                var slugged = MarkdownOutlineParser.CreateSlug(anchor);
                foreach (var heading in MarkdownOutlineParser.Parse(targetText))
                {
                    if (string.Equals(heading.Slug, anchor, StringComparison.Ordinal)
                        || string.Equals(heading.Slug, slugged, StringComparison.Ordinal))
                    {
                        return heading.LineNumber;
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
        return null;
    }

    /// <summary>
    /// True when <paramref name="fullPath"/> is <paramref name="rootPath"/> or below it. Both are
    /// normalized with <see cref="Path.GetFullPath(string)"/>; the root gets a trailing separator so
    /// <c>/ws-evil</c> is not inside <c>/ws</c>. False for unusable paths.
    /// </summary>
    public static bool IsInsideRoot(string fullPath, string rootPath, StringComparison comparison)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(rootPath)) return false;
        try
        {
            var full = Path.GetFullPath(fullPath);
            var root = Path.GetFullPath(rootPath);
            var trimmedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmedRoot.Length == 0) return true; // filesystem root ("/") contains everything
            if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), trimmedRoot, comparison)) return true;
            return full.StartsWith(trimmedRoot + Path.DirectorySeparatorChar, comparison)
                || full.StartsWith(trimmedRoot + Path.AltDirectorySeparatorChar, comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private bool EscapesThroughLink(string full, string root)
    {
        var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var current = full;
        var guard = 0;
        while (!string.IsNullOrEmpty(current) && guard++ < 256)
        {
            var trimmed = current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(trimmed, normalizedRoot, _pathComparison) || trimmed.Length <= normalizedRoot.Length) break;

            string? linkTarget;
            try
            {
                linkTarget = _resolveLinkTarget(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                linkTarget = null;
            }
            if (!string.IsNullOrEmpty(linkTarget) && !IsInsideRoot(linkTarget, root, _pathComparison)) return true;

            current = Path.GetDirectoryName(trimmed) ?? string.Empty;
        }
        return false;
    }

    private static CrossFileLinkResolution ApplyFragment(CrossFileLinkResolution resolution, string fragment)
    {
        if (fragment.Length == 0) return resolution;

        var diagram = DiagramFragment.Match(fragment);
        if (diagram.Success && int.TryParse(diagram.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1)
        {
            return resolution with { DiagramIndex = n - 1 };
        }

        var line = LineFragment.Match(fragment);
        if (line.Success && int.TryParse(line.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var lineNumber) && lineNumber >= 1)
        {
            return resolution with { Line = lineNumber };
        }

        string anchor;
        try
        {
            anchor = Uri.UnescapeDataString(fragment);
        }
        catch (UriFormatException)
        {
            anchor = fragment;
        }
        anchor = anchor.Trim().ToLowerInvariant();
        return anchor.Length == 0 ? resolution : resolution with { Anchor = anchor };
    }

    private static bool IsNetworkLike(string value) =>
        value.StartsWith("//", StringComparison.Ordinal)
        || value.StartsWith("\\", StringComparison.Ordinal)
        || value.StartsWith("/\\", StringComparison.Ordinal);

    private static string? SafeRelative(string root, string full)
    {
        try
        {
            return WorkspaceIndexService.GetRelativePath(Path.GetFullPath(root), full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string Shorten(string value) => value.Length <= 200 ? value : value.Substring(0, 200) + "…";

    private static CrossFileLinkResolution Broken(BrokenLinkReason reason, string message) =>
        new(CrossFileLinkKind.Broken, null, null, message) { BrokenReason = reason };

    private static CrossFileLinkResolution Blocked(BrokenLinkReason reason, string message) =>
        new(CrossFileLinkKind.Blocked, null, null, message) { BrokenReason = reason };

    private static bool SafeFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static string? DefaultResolveLinkTarget(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (!info.Exists || info.LinkTarget == null) return null;
            return info.ResolveLinkTarget(true)?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
