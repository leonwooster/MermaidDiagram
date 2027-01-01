using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Sub-diagram drill-down (v1.8 Feature 1): finds node → child diagram links in a document
/// (<c>click</c> lines, <c>%% @link</c> comments and the front matter <c>subdiagrams:</c> map),
/// resolves them through <see cref="CrossFileLinkResolverService"/> (same containment and scheme
/// rules as every other workspace link), derives diagram titles and plans "Create &amp; Link
/// Sub-Diagram" (the child file content plus one undoable parent edit). Pure except for the
/// resolver's <c>fileExists</c> seam and the injectable <c>readText</c> used for the "does this
/// Markdown file contain a diagram" check. Never throws on user input.
/// </summary>
public sealed class SubDiagramNavigationService
{
    /// <summary>Sub-diagrams nest up to this many levels (root included).</summary>
    public const int MaxDepth = 12;

    /// <summary>Back / forward history entries kept per tab.</summary>
    public const int MaxHistory = 50;

    /// <summary>Links kept per diagram block; later ones are ignored.</summary>
    public const int MaxLinksPerDiagram = 500;

    /// <summary>Titles (from links, front matter, file names) are cut to this many characters.</summary>
    public const int MaxTitleLength = 120;

    /// <summary>Node ids longer than this are not link sources.</summary>
    public const int MaxNodeIdLength = 200;

    /// <summary>Markdown files larger than this are not read for the "has a diagram" check.</summary>
    public const int MaxReadBytes = 2 * 1024 * 1024;

    /// <summary>Longest child file name (extension included).</summary>
    public const int MaxFileNameLength = 100;

    /// <summary>Longest slug produced by <see cref="Slugify"/>.</summary>
    public const int MaxSlugLength = 60;

    /// <summary>Collision suffixes go from <c>-2</c> up to this value.</summary>
    public const int MaxCollisionSuffix = 99;

    public const string SaveFirstError = "Save the file first";
    public const string UnsupportedDiagramError = "Sub-diagram links work on flowchart and class diagram nodes";
    public const string UntitledDiagram = "Untitled diagram";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex ClickQuoted = new(
        @"^\s*click\s+(?<id>[^\s""]+)\s+(?<href>href\s+)?""(?<url>[^""]*)""(?:\s+""(?<tip>[^""]*)"")?(?:\s+_(?:self|blank|parent|top))?\s*(?:%%.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex ClickUnquotedHref = new(
        @"^\s*click\s+(?<id>[^\s""]+)\s+href\s+(?<url>[^\s""]+)(?:\s+""(?<tip>[^""]*)"")?(?:\s+_(?:self|blank|parent|top))?\s*(?:%%.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex LinkComment = new(
        @"^\s*%%\s*@link\s+(?<id>\S+)\s*->\s*(?<t>""[^""]+""|\S+)(?:\s+""(?<title>[^""]*)"")?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex ParentComment = new(
        @"^\s*%%\s*@parent\s+(?<t>""[^""]+""|\S+)(?:\s+""(?<title>[^""]*)"")?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex YamlKey = new(
        @"^(?<ind>[ ]*)(?<key>""[^""]+""|'[^']+'|[^\s:#""'][^:#]*?)\s*:(?:\s+(?<rest>.*?))?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex CommentTitle = new(@"^\s*%%\s*title\s*:\s*(?<text>.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex TitleStatement = new(@"^title(?:[ \t]*:[ \t]*|[ \t]+)(?<text>.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex HeaderInlineTitle = new(@"^\S+[ \t]+title[ \t]+(?<text>.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex SchemePrefix = new(@"^[a-zA-Z][a-zA-Z0-9+.\-]*:", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly string[] DiagramExtensions = { ".mmd", ".mermaid", ".md", ".markdown" };
    private static readonly string[] MermaidExtensions = { ".mmd", ".mermaid" };
    private static readonly string[] MarkdownExtensions = { ".md", ".markdown" };
    private static readonly char[] InvalidFileNameChars = { '/', '\\', ':', '*', '?', '"', '<', '>', '|' };
    private static readonly char[] InvalidFolderChars = { ':', '*', '?', '"', '<', '>', '|' };

    private static readonly HashSet<string> ReservedNames = new(
        new[] { "CON", "PRN", "AUX", "NUL" }
            .Concat(Enumerable.Range(1, 9).Select(i => "COM" + i.ToString(CultureInfo.InvariantCulture)))
            .Concat(Enumerable.Range(1, 9).Select(i => "LPT" + i.ToString(CultureInfo.InvariantCulture))),
        StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false
    };

    private readonly CrossFileLinkResolverService _resolver;
    private readonly Func<string, string?> _readText;

    /// <summary>Uses <paramref name="resolver"/> for every link and reads Markdown files from disk (≤ 2 MB).</summary>
    public SubDiagramNavigationService(CrossFileLinkResolverService resolver)
        : this(resolver, null)
    {
    }

    /// <param name="resolver">Link resolver (its <c>fileExists</c> seam decides what exists).</param>
    /// <param name="readText">
    /// Full path → file text, or null when unreadable. Used only to check whether a linked Markdown file
    /// (without a <c>#diagram-N</c> fragment) contains a Mermaid fence. Null reads from disk, skipping files over 2 MB.
    /// </param>
    public SubDiagramNavigationService(CrossFileLinkResolverService resolver, Func<string, string?>? readText)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _readText = readText ?? SafeReadText;
    }

    /// <summary>The resolver's path comparison (OrdinalIgnoreCase on Windows, Ordinal elsewhere by default).</summary>
    public StringComparison PathComparison => _resolver.PathComparison;

    #region Parsing

    /// <summary>
    /// Every sub-diagram link of every diagram block. Per block the first link per node id wins in
    /// this precedence: <c>click</c> lines, then <c>%% @link</c> comments, then the front matter
    /// <c>subdiagrams:</c> map. Only targets ending in <c>.mmd</c>, <c>.mermaid</c>, <c>.md</c> or
    /// <c>.markdown</c> (before <c>#</c>) without a scheme are kept; ids must exist in the diagram.
    /// Sorted by diagram, then line; at most <see cref="MaxLinksPerDiagram"/> per diagram.
    /// </summary>
    public IReadOnlyList<SubDiagramLink> ParseLinks(string? text, bool isMarkdown)
    {
        var result = new List<SubDiagramLink>();
        if (string.IsNullOrEmpty(text)) return result;
        try
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            if (blocks.Count == 0) return result;
            IReadOnlyList<DiagramElement>? elements = null;

            foreach (var block in blocks)
            {
                HashSet<string> ids;
                if (block.Type == "flowchart")
                {
                    ids = FlowchartIds(lines, block);
                }
                else
                {
                    elements ??= MermaidElementLocator.EnumerateElements(text, isMarkdown);
                    ids = new HashSet<string>(elements.Where(e => e.DiagramIndex == block.Index).Select(e => e.Id), StringComparer.Ordinal);
                }
                if (ids.Count == 0) continue;
                result.AddRange(ParseBlock(lines, block, ids));
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Pathological input: whatever was found so far
        }
        return result;
    }

    private static IEnumerable<SubDiagramLink> ParseBlock(string[] lines, DiagramBlock block, HashSet<string> ids)
    {
        var (frontStart, frontEnd) = FindFrontMatter(lines, block);
        var clicks = new List<SubDiagramLink>();
        var comments = new List<SubDiagramLink>();
        var last = System.Math.Min(block.ContentEndLine, lines.Length);

        for (var lineNumber = block.ContentStartLine; lineNumber <= last; lineNumber++)
        {
            if (frontStart > 0 && lineNumber >= frontStart && lineNumber <= frontEnd) continue;
            var line = lines[lineNumber - 1];
            if (line.Length > CrossFileLinkResolverService.MaxTargetLength + 1024) continue;

            var link = LinkComment.Match(line);
            if (link.Success)
            {
                comments.Add(new SubDiagramLink(block.Index, link.Groups["id"].Value, Unquote(link.Groups["t"].Value),
                    CleanTitle(link.Groups["title"].Success ? link.Groups["title"].Value : null, stripOpen: false),
                    SubDiagramLinkSource.LinkComment, lineNumber));
                continue;
            }

            if (block.HeaderLine > 0 && lineNumber <= block.HeaderLine) continue;
            var click = ClickQuoted.Match(line);
            var hasHref = click.Success && click.Groups["href"].Success;
            if (!click.Success)
            {
                click = ClickUnquotedHref.Match(line);
                hasHref = click.Success;
            }
            if (!click.Success) continue;

            clicks.Add(new SubDiagramLink(block.Index, click.Groups["id"].Value, click.Groups["url"].Value.Trim(),
                CleanTitle(click.Groups["tip"].Success ? click.Groups["tip"].Value : null, stripOpen: true),
                hasHref ? SubDiagramLinkSource.ClickHrefDirective : SubDiagramLinkSource.ClickDirective, lineNumber));
        }

        var front = frontStart > 0 ? ParseFrontMatterMap(lines, block.Index, frontStart, frontEnd) : new List<SubDiagramLink>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<SubDiagramLink>();
        foreach (var candidate in clicks.Concat(comments).Concat(front))
        {
            if (candidate.NodeId.Length == 0 || candidate.NodeId.Length > MaxNodeIdLength) continue;
            if (!ids.Contains(candidate.NodeId)) continue;
            if (!IsDiagramLinkTarget(candidate.Target)) continue;
            if (!seen.Add(candidate.NodeId)) continue;
            kept.Add(candidate);
        }
        return kept.OrderBy(l => l.Line).Take(MaxLinksPerDiagram);
    }

    /// <summary>Node and subgraph ids of a flowchart block (not the ids merely named by <c>click</c>/<c>style</c> lines).</summary>
    private static HashSet<string> FlowchartIds(string[] lines, DiagramBlock block)
    {
        var model = FlowchartStatementParser.Parse(lines, block);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (model == null) return ids;
        foreach (var id in model.NodeIds) ids.Add(id);
        foreach (var id in model.SubgraphIds) ids.Add(id);
        foreach (var id in model.Declarations.Keys) ids.Add(id);
        return ids;
    }

    /// <summary>
    /// True when <paramref name="target"/> looks like a sub-diagram: no scheme, and the path part
    /// (before <c>#</c> / <c>?</c>) ends in a diagram extension (case-insensitive).
    /// </summary>
    public static bool IsDiagramLinkTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        var value = target.Trim();
        if (value.Length > CrossFileLinkResolverService.MaxTargetLength) return false;
        var scheme = SchemePrefix.Match(value);
        if (scheme.Success && scheme.Length > 2) return false; // "x:" (drive) is left for the resolver to block
        var cut = value.IndexOfAny(new[] { '#', '?' });
        var path = (cut >= 0 ? value.Substring(0, cut) : value).TrimEnd();
        return DiagramExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>1-based [start, end] of the block's leading <c>---</c> front matter (the delimiter lines); (0, 0) when there is none.</summary>
    private static (int Start, int End) FindFrontMatter(string[] lines, DiagramBlock block)
    {
        var last = System.Math.Min(block.ContentEndLine, lines.Length);
        var i = block.ContentStartLine;
        while (i <= last && string.IsNullOrWhiteSpace(lines[i - 1])) i++;
        if (i > last || lines[i - 1].Trim() != "---") return (0, 0);
        for (var close = i + 1; close <= last; close++)
        {
            if (lines[close - 1].Trim() == "---") return (i, close);
        }
        return (0, 0);
    }

    /// <summary>
    /// The <c>subdiagrams:</c> map of a front matter block, in its three YAML forms:
    /// <c>Id: path</c>, <c>Id: { path: x, title: y }</c> and a nested <c>Id:</c> map with <c>path</c> / <c>title</c>.
    /// </summary>
    private static List<SubDiagramLink> ParseFrontMatterMap(string[] lines, int diagramIndex, int start, int end)
    {
        var result = new List<SubDiagramLink>();
        var mapIndent = -1;
        var entryIndent = -1;
        string? nestedId = null;
        var nestedLine = 0;
        string? nestedPath = null;
        string? nestedTitle = null;

        void FlushNested()
        {
            if (nestedId != null && !string.IsNullOrWhiteSpace(nestedPath))
            {
                result.Add(new SubDiagramLink(diagramIndex, nestedId, nestedPath.Trim(), CleanTitle(nestedTitle, stripOpen: false),
                    SubDiagramLinkSource.FrontMatter, nestedLine));
            }
            nestedId = null;
            nestedPath = null;
            nestedTitle = null;
        }

        for (var lineNumber = start + 1; lineNumber < end; lineNumber++)
        {
            var raw = lines[lineNumber - 1].Replace("\t", "    ", StringComparison.Ordinal);
            if (raw.Trim().Length == 0 || raw.TrimStart().StartsWith('#')) continue;
            var match = YamlKey.Match(raw);
            var indent = raw.Length - raw.TrimStart(' ').Length;

            if (mapIndent < 0)
            {
                if (match.Success && Unquote(match.Groups["key"].Value) == "subdiagrams"
                    && (!match.Groups["rest"].Success || StripYamlComment(match.Groups["rest"].Value).Length == 0))
                {
                    mapIndent = match.Groups["ind"].Length;
                }
                continue;
            }

            if (indent <= mapIndent)
            {
                // Left the map; a later "subdiagrams:" key would be a duplicate and is ignored
                FlushNested();
                break;
            }
            if (!match.Success) continue;

            var key = Unquote(match.Groups["key"].Value);
            var rest = match.Groups["rest"].Success ? StripYamlComment(match.Groups["rest"].Value) : string.Empty;
            if (entryIndent < 0) entryIndent = indent;

            if (indent == entryIndent)
            {
                FlushNested();
                if (rest.Length == 0)
                {
                    nestedId = key;
                    nestedLine = lineNumber;
                }
                else if (rest.StartsWith('{'))
                {
                    var (path, title) = ParseFlowMap(rest);
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        result.Add(new SubDiagramLink(diagramIndex, key, path.Trim(), CleanTitle(title, stripOpen: false),
                            SubDiagramLinkSource.FrontMatter, lineNumber));
                    }
                }
                else
                {
                    result.Add(new SubDiagramLink(diagramIndex, key, Unquote(rest), null, SubDiagramLinkSource.FrontMatter, lineNumber));
                }
            }
            else if (indent > entryIndent && nestedId != null)
            {
                if (key == "path") nestedPath = Unquote(rest);
                else if (key == "title") nestedTitle = Unquote(rest);
            }
        }
        FlushNested();
        return result;
    }

    /// <summary><c>{ path: x, title: "y, z" }</c> → (x, "y, z"); commas inside quotes are kept.</summary>
    private static (string? Path, string? Title) ParseFlowMap(string value)
    {
        var inner = value.Trim();
        if (!inner.StartsWith('{') || !inner.EndsWith('}')) return (null, null);
        inner = inner.Substring(1, inner.Length - 2);

        var parts = new List<string>();
        var current = new StringBuilder();
        char quote = '\0';
        var escaped = false;
        foreach (var c in inner)
        {
            if (quote != '\0')
            {
                if (escaped) escaped = false;
                else if (c == '\\' && quote == '"') escaped = true;
                else if (c == quote) quote = '\0';
                current.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                current.Append(c);
            }
            else if (c == ',')
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        parts.Add(current.ToString());

        string? path = null;
        string? title = null;
        foreach (var part in parts)
        {
            var colon = part.IndexOf(':');
            if (colon <= 0) continue;
            var key = Unquote(part.Substring(0, colon));
            var val = Unquote(part.Substring(colon + 1));
            if (key == "path") path = val;
            else if (key == "title") title = val;
        }
        return (path, title);
    }

    /// <summary>
    /// The <c>%% @parent target "Title"</c> pointer written into child templates (used by "Up" when a
    /// child was opened outside a trail). Returned as a link (empty <see cref="SubDiagramLink.NodeId"/>,
    /// <see cref="SubDiagramLinkSource.LinkComment"/>) so it resolves like any link via <see cref="Resolve"/>.
    /// For Markdown only lines inside Mermaid fences count. Null when there is none or the target isn't a diagram.
    /// </summary>
    public static SubDiagramLink? ParseParentPointer(string? text, bool isMarkdown = false)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            var lines = MarkdownFenceScanner.SplitLines(text);
            foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown))
            {
                var last = System.Math.Min(block.ContentEndLine, lines.Length);
                for (var lineNumber = block.ContentStartLine; lineNumber <= last; lineNumber++)
                {
                    var match = ParentComment.Match(lines[lineNumber - 1]);
                    if (!match.Success) continue;
                    var target = Unquote(match.Groups["t"].Value);
                    if (!IsDiagramLinkTarget(target)) continue;
                    return new SubDiagramLink(block.Index, string.Empty, target,
                        CleanTitle(match.Groups["title"].Success ? match.Groups["title"].Value : null, stripOpen: false),
                        SubDiagramLinkSource.LinkComment, lineNumber);
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
        return null;
    }

    #endregion

    #region Resolving

    /// <summary>
    /// Resolves <paramref name="link"/> from <paramref name="activeFilePath"/>: a local Mermaid file →
    /// <see cref="SubDiagramLinkState.Ok"/> (diagram index from <c>#diagram-N</c>, else 0); a local
    /// Markdown file → Ok with the fragment's index, or index 0 when it contains a Mermaid fence, else
    /// <see cref="SubDiagramLinkState.NotADiagram"/>; missing → Broken; outside the workspace, network,
    /// absolute, schemes and unsaved files → Blocked with the resolver's reason.
    /// </summary>
    public SubDiagramResolution Resolve(SubDiagramLink link, string? activeFilePath, string? workspaceRoot)
    {
        if (link == null || string.IsNullOrWhiteSpace(link.Target))
        {
            return new SubDiagramResolution(SubDiagramLinkState.Broken, null, null, null, CrossFileLinkResolverService.InvalidLinkMessage);
        }

        var resolution = _resolver.Resolve(link.Target, activeFilePath, workspaceRoot);
        switch (resolution.Kind)
        {
            case CrossFileLinkKind.LocalFile when resolution.FullPath != null:
                if (HasExtension(resolution.FullPath, MermaidExtensions))
                {
                    return Ok(resolution, resolution.DiagramIndex ?? 0);
                }
                if (HasExtension(resolution.FullPath, MarkdownExtensions))
                {
                    if (resolution.DiagramIndex is int index) return Ok(resolution, index);
                    return MarkdownHasDiagram(resolution.FullPath, _readText)
                        ? Ok(resolution, 0)
                        : new SubDiagramResolution(SubDiagramLinkState.NotADiagram, resolution.FullPath, resolution.RelativePath, null,
                            "No Mermaid diagram in " + Path.GetFileName(resolution.FullPath));
                }
                return new SubDiagramResolution(SubDiagramLinkState.NotADiagram, resolution.FullPath, resolution.RelativePath, null,
                    CrossFileLinkResolverService.UnsupportedFileTypeMessage);

            case CrossFileLinkKind.Broken:
                if (string.Equals(resolution.Reason, CrossFileLinkResolverService.SaveFirstMessage, StringComparison.Ordinal))
                {
                    return new SubDiagramResolution(SubDiagramLinkState.Blocked, null, null, null, CrossFileLinkResolverService.SaveFirstMessage);
                }
                return new SubDiagramResolution(SubDiagramLinkState.Broken, resolution.FullPath, resolution.RelativePath, null,
                    resolution.Reason ?? CrossFileLinkResolverService.InvalidLinkMessage);

            case CrossFileLinkKind.ExternalUrl:
                return new SubDiagramResolution(SubDiagramLinkState.Blocked, null, null, null, "Web links are not sub-diagrams");

            case CrossFileLinkKind.Blocked:
                return new SubDiagramResolution(SubDiagramLinkState.Blocked, null, null, null,
                    resolution.Reason ?? CrossFileLinkResolverService.InvalidLinkMessage);

            default:
                return new SubDiagramResolution(SubDiagramLinkState.NotADiagram, null, null, null, "Not a sub-diagram link");
        }
    }

    /// <summary>
    /// True when a resolver result is a drillable diagram file: a local <c>.mmd</c> / <c>.mermaid</c>
    /// file, or a Markdown file with a <c>#diagram-N</c> fragment. (A Markdown file without a fragment
    /// needs its text: use the <paramref name="readText"/> overload or <see cref="Resolve"/>.)
    /// </summary>
    public static bool IsDiagramTarget(CrossFileLinkResolution? resolution) => IsDiagramTarget(resolution, null);

    /// <summary>
    /// As <see cref="IsDiagramTarget(CrossFileLinkResolution?)"/>; when <paramref name="readText"/> is
    /// given, a Markdown file without a fragment counts when it contains a Mermaid fence (text capped at 2 MB).
    /// </summary>
    public static bool IsDiagramTarget(CrossFileLinkResolution? resolution, Func<string, string?>? readText)
    {
        if (resolution == null || resolution.Kind != CrossFileLinkKind.LocalFile || string.IsNullOrEmpty(resolution.FullPath)) return false;
        if (HasExtension(resolution.FullPath, MermaidExtensions)) return true;
        if (!HasExtension(resolution.FullPath, MarkdownExtensions)) return false;
        if (resolution.DiagramIndex.HasValue) return true;
        return readText != null && MarkdownHasDiagram(resolution.FullPath, readText);
    }

    private static SubDiagramResolution Ok(CrossFileLinkResolution resolution, int diagramIndex) =>
        new(SubDiagramLinkState.Ok, resolution.FullPath, resolution.RelativePath, System.Math.Max(0, diagramIndex), null);

    private static bool HasExtension(string path, string[] extensions)
    {
        var extension = Path.GetExtension(path);
        return extensions.Any(e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase));
    }

    private static bool MarkdownHasDiagram(string fullPath, Func<string, string?> readText)
    {
        string? text;
        try
        {
            text = readText(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                       or System.Security.SecurityException)
        {
            return false;
        }
        if (string.IsNullOrEmpty(text)) return false;
        if (text.Length > MaxReadBytes) text = text.Substring(0, MaxReadBytes);
        try
        {
            return MermaidElementLocator.EnumerateBlocks(text, isMarkdown: true).Count > 0;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static string? SafeReadText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxReadBytes) return null;
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                       or System.Security.SecurityException)
        {
            return null;
        }
    }

    #endregion

    #region Drill map and titles

    private sealed record DrillMapItem(
        [property: JsonPropertyName("d")] int D,
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("reason")] string? Reason);

    /// <summary>
    /// The page's drill map: <c>[{"d":0,"id":"Pay","title":"Payments Service","state":"ok","reason":null}, …]</c>
    /// (compact JSON; state is <c>ok</c>, <c>broken</c>, <c>blocked</c> or <c>notADiagram</c>). Titles fall
    /// back to the node label, then the id. No paths: the page never sees link targets. <c>[]</c> on failure.
    /// </summary>
    public string BuildDrillMapJson(string? text, bool isMarkdown, string? activeFilePath, string? workspaceRoot)
    {
        var items = new List<DrillMapItem>();
        try
        {
            var links = ParseLinks(text, isMarkdown);
            if (links.Count > 0)
            {
                var labels = new Dictionary<(int, string), string>();
                foreach (var element in MermaidElementLocator.EnumerateElements(text, isMarkdown))
                {
                    labels.TryAdd((element.DiagramIndex, element.Id), element.Label);
                }

                var cache = new Dictionary<string, SubDiagramResolution>(StringComparer.Ordinal);
                foreach (var link in links)
                {
                    if (!cache.TryGetValue(link.Target, out var resolution))
                    {
                        resolution = Resolve(link, activeFilePath, workspaceRoot);
                        cache[link.Target] = resolution;
                    }
                    var title = link.Title;
                    if (string.IsNullOrWhiteSpace(title) && labels.TryGetValue((link.DiagramIndex, link.NodeId), out var label)) title = CleanTitle(label, stripOpen: false);
                    if (string.IsNullOrWhiteSpace(title)) title = link.NodeId;
                    items.Add(new DrillMapItem(link.DiagramIndex, link.NodeId, title!, StateName(resolution.State), resolution.Reason));
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Keep what was built
        }
        return JsonSerializer.Serialize(items, JsonOptions);
    }

    /// <summary>The JSON name of a link state (<c>ok</c>, <c>broken</c>, <c>blocked</c>, <c>notADiagram</c>).</summary>
    public static string StateName(SubDiagramLinkState state) => state switch
    {
        SubDiagramLinkState.Ok => "ok",
        SubDiagramLinkState.Broken => "broken",
        SubDiagramLinkState.Blocked => "blocked",
        _ => "notADiagram"
    };

    /// <summary>
    /// Display title of diagram <paramref name="diagramIndex"/>: front matter <c>title:</c> → a
    /// <c>%% title:</c> comment → a Mermaid <c>title</c> statement (<c>accTitle</c> excluded) → the file
    /// name without extension → "Untitled diagram". Trimmed, single line, at most <see cref="MaxTitleLength"/>.
    /// </summary>
    public string DeriveTitle(string? text, bool isMarkdown, int diagramIndex, string? filePath)
    {
        try
        {
            var found = FindTitle(text, isMarkdown, diagramIndex);
            if (!string.IsNullOrWhiteSpace(found)) return found;
        }
        catch (RegexMatchTimeoutException)
        {
            // Fall back to the file name
        }

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            try
            {
                var name = CleanTitle(Path.GetFileNameWithoutExtension(filePath.Replace('\\', '/').Split('/').Last()), stripOpen: false);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch (ArgumentException)
            {
                // Unusable path
            }
        }
        return UntitledDiagram;
    }

    private static string? FindTitle(string? text, bool isMarkdown, int diagramIndex)
    {
        if (string.IsNullOrEmpty(text) || diagramIndex < 0) return null;
        var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
        if (diagramIndex >= blocks.Count) return null;
        var block = blocks[diagramIndex];
        var lines = MarkdownFenceScanner.SplitLines(text);
        var last = System.Math.Min(block.ContentEndLine, lines.Length);

        // 1. Front matter title:
        var (frontStart, frontEnd) = FindFrontMatter(lines, block);
        if (frontStart > 0)
        {
            for (var i = frontStart + 1; i < frontEnd; i++)
            {
                var raw = lines[i - 1];
                if (raw.Length > 0 && char.IsWhiteSpace(raw[0])) continue; // nested keys (config.title etc.)
                var match = YamlKey.Match(raw);
                if (match.Success && Unquote(match.Groups["key"].Value) == "title" && match.Groups["rest"].Success)
                {
                    var value = CleanTitle(Unquote(StripYamlComment(match.Groups["rest"].Value)), stripOpen: false);
                    if (!string.IsNullOrEmpty(value)) return value;
                }
            }
        }

        // 2. %% title: comment
        for (var i = block.ContentStartLine; i <= last; i++)
        {
            if (frontStart > 0 && i >= frontStart && i <= frontEnd) continue;
            var match = CommentTitle.Match(lines[i - 1]);
            if (!match.Success) continue;
            var value = CleanTitle(Unquote(match.Groups["text"].Value), stripOpen: false);
            if (!string.IsNullOrEmpty(value)) return value;
        }

        // 3. Mermaid title statement: "pie title Pets" on the header, or a "title …" line after it
        if (block.HeaderLine > 0 && block.HeaderLine <= lines.Length)
        {
            var inline = HeaderInlineTitle.Match(lines[block.HeaderLine - 1].Trim());
            if (inline.Success)
            {
                var value = CleanTitle(Unquote(inline.Groups["text"].Value), stripOpen: false);
                if (!string.IsNullOrEmpty(value)) return value;
            }
            for (var i = block.HeaderLine + 1; i <= last; i++)
            {
                var match = TitleStatement.Match(lines[i - 1].Trim());
                if (!match.Success) continue;
                var value = CleanTitle(Unquote(match.Groups["text"].Value), stripOpen: false);
                if (!string.IsNullOrEmpty(value)) return value;
            }
        }
        return null;
    }

    /// <summary>Single line, trimmed, <c>#quot;</c> decoded, optional leading "Open " removed, cut to <see cref="MaxTitleLength"/>; null when empty.</summary>
    internal static string? CleanTitle(string? value, bool stripOpen)
    {
        if (value == null) return null;
        var builder = new StringBuilder(value.Length);
        foreach (var c in value.Replace("#quot;", "\"", StringComparison.Ordinal))
        {
            builder.Append(char.IsControl(c) ? ' ' : c);
        }
        var text = Regex.Replace(builder.ToString(), @"\s{2,}", " ", RegexOptions.None, RegexTimeout).Trim();
        if (stripOpen && text.StartsWith("Open ", StringComparison.OrdinalIgnoreCase)) text = text.Substring(5).TrimStart();
        if (text.Length > MaxTitleLength) text = text.Substring(0, MaxTitleLength).TrimEnd();
        return text.Length == 0 ? null : text;
    }

    private static string Unquote(string value)
    {
        var text = value.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            return text.Substring(1, text.Length - 2).Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
        }
        if (text.Length >= 2 && text[0] == '\'' && text[^1] == '\'')
        {
            return text.Substring(1, text.Length - 2).Replace("''", "'", StringComparison.Ordinal);
        }
        return text;
    }

    /// <summary>Removes a trailing YAML <c> # comment</c> outside quotes.</summary>
    private static string StripYamlComment(string value)
    {
        char quote = '\0';
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (quote != '\0')
            {
                if (c == '\\' && quote == '"') i++; // escaped character inside "…"
                else if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'' && (i == 0 || char.IsWhiteSpace(value[i - 1]) || value[i - 1] is '{' or ',' or ':')) quote = c;
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(value[i - 1]))) return value.Substring(0, i).Trim();
        }
        return value.Trim();
    }

    #endregion

    #region Create & Link

    /// <summary>
    /// File-name slug: lower-case ASCII letters and digits (diacritics removed), every run of other
    /// characters becomes <c>-</c>, no leading/trailing <c>-</c>, at most <see cref="MaxSlugLength"/>; empty → <c>diagram</c>.
    /// </summary>
    public static string Slugify(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "diagram";
        var decomposed = title.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var pendingDash = false;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsAsciiLetterOrDigit(c))
            {
                if (pendingDash && builder.Length > 0) builder.Append('-');
                pendingDash = false;
                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                pendingDash = true;
            }
        }
        var slug = builder.ToString();
        if (slug.Length > MaxSlugLength) slug = slug.Substring(0, MaxSlugLength).TrimEnd('-');
        return slug.Length == 0 ? "diagram" : slug;
    }

    /// <summary>
    /// Null when <paramref name="name"/> can be a child file name, otherwise the inline error. Rejects
    /// empty names, <c>/ \ : * ? " &lt; &gt; |</c>, control characters, leading/trailing spaces or dots,
    /// Windows reserved names (<c>CON</c>, <c>PRN</c>, <c>AUX</c>, <c>NUL</c>, <c>COM1–9</c>, <c>LPT1–9</c>,
    /// with any extension), names over <see cref="MaxFileNameLength"/> characters and extensions other than
    /// <c>.mmd</c> / <c>.mermaid</c>. A name without extension is valid (it gets <c>.mmd</c>, see <see cref="NormalizeChildFileName"/>).
    /// </summary>
    public static string? ValidateChildFileName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Trim().Length == 0) return "Enter a file name";
        if (name.IndexOfAny(InvalidFileNameChars) >= 0) return "File names can't contain / \\ : * ? \" < > |";
        if (name.Any(char.IsControl)) return "File names can't contain control characters";
        if (char.IsWhiteSpace(name[0]) || char.IsWhiteSpace(name[^1])) return "File names can't start or end with a space";
        if (name[0] == '.' || name[^1] == '.') return "File names can't start or end with a dot";

        var normalized = NormalizeChildFileName(name);
        var extension = Path.GetExtension(normalized);
        if (!MermaidExtensions.Any(e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase)))
        {
            return "Use a .mmd or .mermaid file name";
        }

        var stem = name.Split('.')[0].TrimEnd();
        if (ReservedNames.Contains(stem)) return $"\"{stem}\" is a reserved name on Windows";
        if (normalized.Length > MaxFileNameLength) return $"File names can have at most {MaxFileNameLength} characters";
        return null;
    }

    /// <summary>Trims <paramref name="name"/> and appends <c>.mmd</c> when it has no extension.</summary>
    public static string NormalizeChildFileName(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return Path.HasExtension(trimmed) ? trimmed : trimmed + ".mmd";
    }

    /// <summary>
    /// The Mermaid href from <paramref name="parentFilePath"/>'s folder to <paramref name="childFullPath"/>:
    /// <see cref="Path.GetRelativePath(string, string)"/> with every <c>\</c> → <c>/</c>, <c>%</c>, spaces and
    /// <c>#</c> percent-encoded; never starts with <c>/</c>.
    /// </summary>
    public static string ToRelativeHref(string parentFilePath, string childFullPath)
    {
        if (string.IsNullOrWhiteSpace(parentFilePath)) throw new ArgumentException("A parent path is required", nameof(parentFilePath));
        if (string.IsNullOrWhiteSpace(childFullPath)) throw new ArgumentException("A child path is required", nameof(childFullPath));

        var parentFolder = Path.GetDirectoryName(Path.GetFullPath(parentFilePath)) ?? Path.GetFullPath(parentFilePath);
        var relative = Path.GetRelativePath(parentFolder, Path.GetFullPath(childFullPath));
        var href = relative.Replace('\\', '/')
            .Replace("%", "%25", StringComparison.Ordinal)
            .Replace(" ", "%20", StringComparison.Ordinal)
            .Replace("#", "%23", StringComparison.Ordinal);
        return href.TrimStart('/');
    }

    /// <summary>
    /// Plans "Create &amp; Link Sub-Diagram" without touching the disk: validates the request (saved
    /// parent, existing flowchart/class block and node, valid file name), picks the child folder
    /// (<see cref="SubDiagramFolderMode"/>; custom folders are relative to the parent's folder, or to the
    /// workspace root with a leading <c>/</c>, and must stay inside the workspace root, or the parent's
    /// folder when no folder is open or the parent is outside it), avoids collisions with
    /// <c>-2</c> … <c>-99</c> suffixes (<paramref name="fileExists"/> gets full paths), builds the starter
    /// template and the single parent <see cref="SourceEdit"/> (<c>click Id href "…" "Open Title"</c>).
    /// </summary>
    public SubDiagramCreationPlan PlanCreateAndLink(SubDiagramCreateRequest request, Func<string, bool> fileExists)
    {
        if (request == null) return Fail("Nothing to create");
        if (fileExists == null) throw new ArgumentNullException(nameof(fileExists));

        try
        {
            return PlanCore(request, fileExists);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException
                                       or UnauthorizedAccessException or System.Security.SecurityException or RegexMatchTimeoutException)
        {
            return Fail("The sub-diagram can't be created here: " + ex.Message);
        }
    }

    private SubDiagramCreationPlan PlanCore(SubDiagramCreateRequest request, Func<string, bool> fileExists)
    {
        if (string.IsNullOrWhiteSpace(request.ParentFilePath)) return Fail(SaveFirstError);

        var text = request.ParentText ?? string.Empty;
        var blocks = MermaidElementLocator.EnumerateBlocks(text, request.IsMarkdown);
        if (request.DiagramIndex < 0 || request.DiagramIndex >= blocks.Count) return Fail("The diagram no longer exists. Click the node again.");
        var block = blocks[request.DiagramIndex];
        if (!MermaidSourceEditService.SupportsLinks(block.Type)) return Fail(UnsupportedDiagramError);

        var nodeId = request.NodeId?.Trim() ?? string.Empty;
        if (nodeId.Length == 0 || nodeId.Length > MaxNodeIdLength || !NodeExists(text, request.IsMarkdown, block, nodeId))
        {
            return Fail($"Node \"{Shorten(nodeId)}\" isn't in this diagram");
        }

        var title = CleanTitle(request.Title, stripOpen: false) ?? nodeId;
        if (title.Length > MaxTitleLength) title = title.Substring(0, MaxTitleLength);

        string fileName;
        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            fileName = Slugify(title) + ".mmd";
        }
        else
        {
            var nameError = ValidateChildFileName(request.FileName);
            if (nameError != null) return Fail(nameError);
            fileName = NormalizeChildFileName(request.FileName);
        }

        // Folder and containment
        var comparison = _resolver.PathComparison;
        var parentFull = Path.GetFullPath(request.ParentFilePath);
        var parentDir = Path.GetDirectoryName(parentFull);
        if (string.IsNullOrEmpty(parentDir)) return Fail(SaveFirstError);

        string? workspaceRoot = string.IsNullOrWhiteSpace(request.WorkspaceRoot) ? null : Path.GetFullPath(request.WorkspaceRoot);
        if (workspaceRoot != null && !CrossFileLinkResolverService.IsInsideRoot(parentFull, workspaceRoot, comparison)) workspaceRoot = null;
        var containmentRoot = workspaceRoot ?? parentDir;

        string folder;
        switch (request.FolderMode)
        {
            case SubDiagramFolderMode.SameFolder:
                folder = parentDir;
                break;
            case SubDiagramFolderMode.ParentStemSubfolder:
                var stem = Path.GetFileNameWithoutExtension(parentFull);
                folder = string.IsNullOrWhiteSpace(stem) ? parentDir : Path.Combine(parentDir, stem);
                break;
            case SubDiagramFolderMode.Custom:
                var custom = ResolveCustomFolder(request.CustomFolder, parentDir, workspaceRoot, out var folderError);
                if (custom == null) return Fail(folderError ?? "Invalid folder");
                folder = custom;
                break;
            default:
                return Fail("Choose a folder");
        }

        folder = Path.GetFullPath(folder);
        if (!CrossFileLinkResolverService.IsInsideRoot(folder, containmentRoot, comparison))
        {
            return Fail(workspaceRoot != null ? "The folder must be inside the workspace" : "The folder must be inside the parent file's folder");
        }

        // Collision suffixes
        var baseStem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        string? childFull = null;
        for (var n = 1; n <= MaxCollisionSuffix; n++)
        {
            var candidateName = n == 1 ? fileName : baseStem + "-" + n.ToString(CultureInfo.InvariantCulture) + extension;
            if (candidateName.Length > MaxFileNameLength) break;
            var candidate = Path.GetFullPath(Path.Combine(folder, candidateName));
            if (string.Equals(candidate, parentFull, comparison) || SafeExists(fileExists, candidate)) continue;
            childFull = candidate;
            break;
        }
        if (childFull == null) return Fail($"\"{fileName}\" and its numbered variants already exist. Choose another name.");

        // Parent edit
        var href = ToRelativeHref(parentFull, childFull);
        var replaces = HasClickLine(text, block, nodeId);
        if (!MermaidSourceEditService.TrySetClickLink(text, block, nodeId, href, "Open " + title, out var edit, out var editError) || edit == null)
        {
            return Fail(editError ?? "The link can't be added");
        }
        var clickLine = edit.NewLines
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith("click " + nodeId + " ", StringComparison.Ordinal));

        var parentHref = ToRelativeHref(childFull, parentFull);
        var content = SubDiagramTemplates.Build(request.Template, title, parentHref, CleanTitle(request.ParentTitle, stripOpen: false));

        return new SubDiagramCreationPlan(true, null, childFull, href, content, edit, replaces, clickLine);
    }

    private static string? ResolveCustomFolder(string? customFolder, string parentDir, string? workspaceRoot, out string? error)
    {
        error = null;
        var value = (customFolder ?? string.Empty).Trim();
        if (value.Length == 0) return parentDir;
        if (value.IndexOfAny(InvalidFolderChars) >= 0 || value.Any(char.IsControl))
        {
            error = "Folder names can't contain : * ? \" < > |";
            return null;
        }
        var normalized = value.Replace('\\', '/');
        if (normalized.StartsWith("//", StringComparison.Ordinal))
        {
            error = CrossFileLinkResolverService.NetworkPathMessage;
            return null;
        }

        string baseFolder;
        if (normalized.StartsWith('/'))
        {
            if (workspaceRoot == null)
            {
                error = CrossFileLinkResolverService.RootRelativeNeedsWorkspaceMessage;
                return null;
            }
            baseFolder = workspaceRoot;
        }
        else
        {
            baseFolder = parentDir;
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (segment is "." or "..") continue;
            if (segment.Trim().Length == 0 || char.IsWhiteSpace(segment[0]) || char.IsWhiteSpace(segment[^1]) || segment[^1] == '.')
            {
                error = "Folder names can't start or end with a space or end with a dot";
                return null;
            }
            if (ReservedNames.Contains(segment.Split('.')[0].TrimEnd()))
            {
                error = $"\"{segment}\" is a reserved name on Windows";
                return null;
            }
        }
        return Path.GetFullPath(Path.Combine(new[] { baseFolder }.Concat(segments).ToArray()));
    }

    private static bool NodeExists(string text, bool isMarkdown, DiagramBlock block, string nodeId)
    {
        if (block.Type == "flowchart")
        {
            var model = FlowchartStatementParser.Parse(MarkdownFenceScanner.SplitLines(text), block);
            return model != null && model.IsNode(nodeId);
        }
        return MermaidElementLocator.EnumerateElements(text, isMarkdown)
            .Any(e => e.DiagramIndex == block.Index && string.Equals(e.Id, nodeId, StringComparison.Ordinal));
    }

    private static bool HasClickLine(string text, DiagramBlock block, string nodeId)
    {
        var pattern = new Regex(@"^\s*click\s+" + Regex.Escape(nodeId) + @"(?:\s|$)", RegexOptions.CultureInvariant, RegexTimeout);
        var lines = MarkdownFenceScanner.SplitLines(text);
        for (var line = block.ContentStartLine; line <= block.ContentEndLine && line <= lines.Length; line++)
        {
            if (pattern.IsMatch(lines[line - 1])) return true;
        }
        return false;
    }

    private static bool SafeExists(Func<string, bool> fileExists, string path)
    {
        try
        {
            return fileExists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true; // unknown: don't pick it
        }
    }

    private static string Shorten(string value) => value.Length <= 60 ? value : value.Substring(0, 60) + "…";

    private static SubDiagramCreationPlan Fail(string error) => new(false, error, null, null, null, null, false, null);

    #endregion
}
