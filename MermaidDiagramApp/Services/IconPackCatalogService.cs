using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The icon catalog (spec §3.3.4): the built-in packs plus loaded local folder packs, search,
    /// insert planning for the three insert modes, the shared <c>%% @icon Id pack:name</c> directive
    /// edit, macro expansion and the renderer's icon map. Readers see an immutable snapshot that is
    /// swapped atomically on every pack change, so it is safe to use from several threads.
    /// Never throws on user input.
    /// </summary>
    public sealed class IconPackCatalogService
    {
        /// <summary>The pack filter for every local folder pack.</summary>
        public const string CustomFilter = "custom";

        /// <summary>The pack filter for everything.</summary>
        public const string AllFilter = "all";

        /// <summary>Prefix of every local pack id.</summary>
        public const string LocalPackPrefix = "local-";

        /// <summary>Cap of <see cref="BuildIconMapJson"/> output (characters).</summary>
        public const int MaxIconMapChars = 512 * 1024;

        public const string UnknownIconMessage = "Pick an icon from the catalog";
        public const string NeedsFlowchartMessage = "Node with icon needs a flowchart (or put the cursor outside a diagram)";
        public const string NeedsArchitectureMessage = "Architecture service needs an architecture-beta diagram (or put the cursor outside a diagram)";
        public const string NeedsSelectedNodeMessage = "Select a node first";
        public const string IconTargetUnsupportedMessage = "Icons can be set on flowchart and architecture nodes";

        /// <summary><c>pack:name</c> (spec §3.2.5).</summary>
        public static readonly Regex IconIdPattern = new(@"^[a-z0-9][a-z0-9-]{0,31}:[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Local pack ids: <c>local-</c> + slug, at most 32 characters (the pack part of an icon id).</summary>
        private static readonly Regex LocalPackIdPattern = new(@"^local-[a-z0-9][a-z0-9-]{0,25}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary><c>%% @icon Id pack:name</c> (leading whitespace allowed).</summary>
        internal static readonly Regex IconDirectiveLine = new(@"^(?<indent>\s*)%%\s*@icon\s+(?<id>[^\s]+)\s+(?<icon>[^\s]+)\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex StyleFamilyLine = new(@"^\s*(classDef|class|style|linkStyle)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ArchitectureIdLine = new(@"^\s*(service|group|junction)\s+(?<id>[A-Za-z0-9_\-]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex Placeholder = new(@"\$\{(?<name>[A-Za-z][A-Za-z0-9_-]{0,31})\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ViewBoxPattern = new(@"^-?\d+(\.\d+)?( -?\d+(\.\d+)?){3}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex FlowchartDirection = new(@"^\s*(graph|flowchart|flowchart-elk)\s+(?<dir>TB|TD|BT|LR|RL)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private readonly object _gate = new();
        private readonly StringComparison _pathComparison;
        private volatile Snapshot _snapshot;

        /// <summary>Starts with the built-in packs only.</summary>
        /// <param name="pathComparison">Compares local pack source folders; null: OrdinalIgnoreCase on Windows, Ordinal elsewhere.</param>
        public IconPackCatalogService(StringComparison? pathComparison = null)
        {
            _pathComparison = pathComparison ?? (OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            _snapshot = new Snapshot(Array.Empty<IconPack>());
        }

        #region Snapshot

        private sealed class Snapshot
        {
            public Snapshot(IReadOnlyList<IconPack> localPacks)
            {
                LocalPacks = localPacks;
                var ordered = BuiltInIconPacks.Packs.Concat(localPacks
                    .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p.Id, StringComparer.Ordinal)).ToList();
                Packs = ordered.AsReadOnly();
                var icons = new Dictionary<string, IconDefinition>(StringComparer.Ordinal);
                foreach (var icon in ordered.SelectMany(p => p.Icons))
                {
                    icons.TryAdd(icon.Id, icon);
                }
                Icons = icons;
            }

            public IReadOnlyList<IconPack> LocalPacks { get; }
            public IReadOnlyList<IconPack> Packs { get; }
            public IReadOnlyDictionary<string, IconDefinition> Icons { get; }
        }

        /// <summary>Built-ins first (aws, gcp, azure, k8s, system), then local packs by name.</summary>
        public IReadOnlyList<IconPack> Packs => _snapshot.Packs;

        /// <summary>
        /// Adds a local folder pack or replaces the one loaded from the same folder (or with the same
        /// id). Another folder that produced the same id gets <c>-2</c>, <c>-3</c>, … appended (icon and
        /// macro pack ids follow). False for a pack that is not a valid local pack.
        /// </summary>
        public bool AddOrReplaceLocalPack(IconPack pack)
        {
            if (pack == null || pack.Kind != IconPackKind.LocalFolder || pack.Id == null || !LocalPackIdPattern.IsMatch(pack.Id)) return false;
            if (pack.Icons == null || pack.Macros == null) return false;

            lock (_gate)
            {
                var current = _snapshot.LocalPacks.ToList();
                var sameFolder = pack.SourceFolder == null
                    ? -1
                    : current.FindIndex(p => p.SourceFolder != null && LocalPackIdPattern.IsMatch(p.Id) && string.Equals(TrimSeparators(p.SourceFolder), TrimSeparators(pack.SourceFolder), _pathComparison));
                if (sameFolder >= 0)
                {
                    // A re-scan of the same folder keeps the id it had (so existing @icon directives keep working).
                    var previousId = current[sameFolder].Id;
                    current.RemoveAt(sameFolder);
                    var taken = current.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
                    var keepPrevious = !taken.Contains(previousId)
                        && (string.Equals(previousId, pack.Id, StringComparison.Ordinal) || previousId.StartsWith(pack.Id + "-", StringComparison.Ordinal));
                    current.Add(WithId(pack, keepPrevious ? previousId : UniqueId(pack.Id, taken)));
                }
                else
                {
                    var sameId = current.FindIndex(p => string.Equals(p.Id, pack.Id, StringComparison.Ordinal));
                    if (sameId >= 0 && (pack.SourceFolder == null || current[sameId].SourceFolder == null))
                    {
                        current[sameId] = pack;
                    }
                    else
                    {
                        var taken = current.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
                        current.Add(WithId(pack, UniqueId(pack.Id, taken)));
                    }
                }
                _snapshot = new Snapshot(current.AsReadOnly());
            }
            return true;
        }

        /// <summary>Removes a local pack by id; false when there is none (built-ins can't be removed).</summary>
        public bool RemoveLocalPack(string packId)
        {
            if (string.IsNullOrEmpty(packId)) return false;
            lock (_gate)
            {
                var current = _snapshot.LocalPacks.ToList();
                var removed = current.RemoveAll(p => string.Equals(p.Id, packId, StringComparison.Ordinal));
                if (removed == 0) return false;
                _snapshot = new Snapshot(current.AsReadOnly());
                return true;
            }
        }

        /// <summary>Hashed plugin pack ids: <c>plg-</c> + 8 lowercase hex (<see cref="PluginIdRules.IconPackId(string, string)"/>).</summary>
        private static readonly Regex HashedPluginPackIdPattern = new(@"^plg-[0-9a-f]{8}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// True for an id a plugin pack may use (v2.0 C1/C2): <c>plg-</c> + 8 lowercase hex, or a readable
        /// bundled id (<see cref="PluginIdRules.IsReadableIconPackId"/>). Never a built-in id or a <c>local-</c> id.
        /// </summary>
        public static bool IsPluginPackId(string? packId) =>
            packId != null && (HashedPluginPackIdPattern.IsMatch(packId) || PluginIdRules.IsReadableIconPackId(packId));

        /// <summary>
        /// A loaded pack re-tagged for a plugin (v2.0 C1): the id and display name change, and every icon and
        /// macro follows the new pack id. The loader's <c>local-</c> id is replaced by the plugin pack id.
        /// </summary>
        public static IconPack RetagPluginPack(IconPack pack, string packId, string displayName)
        {
            ArgumentNullException.ThrowIfNull(pack);
            return pack with
            {
                Id = packId,
                DisplayName = displayName,
                Icons = (pack.Icons ?? Array.Empty<IconDefinition>()).Select(i => i with { PackId = packId }).ToList().AsReadOnly(),
                Macros = (pack.Macros ?? Array.Empty<IconMacro>()).Select(m => m with { PackId = packId }).ToList().AsReadOnly()
            };
        }

        /// <summary>
        /// Adds a plugin icon pack, or replaces the plugin pack with the same id (v2.0 C1). Accepts only
        /// <see cref="IsPluginPackId"/> ids on a <see cref="IconPackKind.LocalFolder"/> pack (what the local pack
        /// loader produces); icon and macro pack ids are aligned with the pack id. False otherwise.
        /// <see cref="AddOrReplaceLocalPack"/> keeps accepting only <c>local-</c> ids.
        /// </summary>
        public bool AddOrReplacePluginPack(IconPack pack)
        {
            if (pack == null || pack.Kind != IconPackKind.LocalFolder || !IsPluginPackId(pack.Id)) return false;
            if (pack.Icons == null || pack.Macros == null) return false;
            var aligned = pack.Icons.All(i => string.Equals(i.PackId, pack.Id, StringComparison.Ordinal))
                && pack.Macros.All(m => string.Equals(m.PackId, pack.Id, StringComparison.Ordinal))
                ? pack
                : RetagPluginPack(pack, pack.Id, pack.DisplayName);

            lock (_gate)
            {
                var current = _snapshot.LocalPacks.ToList();
                var sameId = current.FindIndex(p => string.Equals(p.Id, pack.Id, StringComparison.Ordinal));
                if (sameId >= 0) current[sameId] = aligned;
                else current.Add(aligned);
                _snapshot = new Snapshot(current.AsReadOnly());
            }
            return true;
        }

        /// <summary>Removes a plugin pack by id; false for a non-plugin id or when there is none.</summary>
        public bool RemovePluginPack(string? packId) =>
            IsPluginPackId(packId) && RemoveLocalPack(packId!);

        private static string TrimSeparators(string path) => path.TrimEnd('/', '\\');

        private static string UniqueId(string baseId, ISet<string> taken)
        {
            if (!taken.Contains(baseId)) return baseId;
            for (var n = 2; ; n++)
            {
                var suffix = "-" + n.ToString(CultureInfo.InvariantCulture);
                var stem = baseId.Length + suffix.Length > 32 ? baseId.Substring(0, 32 - suffix.Length).TrimEnd('-') : baseId;
                var candidate = stem + suffix;
                if (!taken.Contains(candidate)) return candidate;
            }
        }

        private static IconPack WithId(IconPack pack, string id)
        {
            if (string.Equals(pack.Id, id, StringComparison.Ordinal)) return pack;
            return pack with
            {
                Id = id,
                Icons = pack.Icons.Select(i => i with { PackId = id }).ToList().AsReadOnly(),
                Macros = pack.Macros.Select(m => m with { PackId = id }).ToList().AsReadOnly()
            };
        }

        #endregion

        #region Search

        /// <summary>
        /// Icons matching <paramref name="query"/> (every whitespace-separated term must match the
        /// name, title, a keyword or the pack), ranked: exact name, name prefix, word prefix,
        /// substring; ties keep catalog order. <paramref name="packFilter"/>: null/<c>all</c>, a pack
        /// id, or <c>custom</c> (all local packs).
        /// </summary>
        public IReadOnlyList<IconDefinition> Search(string? query, string? packFilter, int max = 500)
        {
            if (max <= 0) return Array.Empty<IconDefinition>();
            var terms = Terms(query);
            var packs = FilterPacks(_snapshot.Packs, packFilter);
            var scored = new List<(int Score, int Order, IconDefinition Icon)>();
            var order = 0;
            foreach (var pack in packs)
            {
                foreach (var icon in pack.Icons)
                {
                    var score = Score(terms, icon.Name, new[] { icon.Title }.Concat(icon.Keywords).Append(pack.Id).Append(pack.DisplayName));
                    if (score >= 0) scored.Add((score, order, icon));
                    order++;
                }
            }
            return scored.OrderBy(s => s.Score).ThenBy(s => s.Order).Take(max).Select(s => s.Icon).ToList().AsReadOnly();
        }

        /// <summary>Macros matching <paramref name="query"/> (name, title, description, pack) with the same filter and ranking.</summary>
        public IReadOnlyList<IconMacro> SearchMacros(string? query, string? packFilter)
        {
            var terms = Terms(query);
            var scored = new List<(int Score, int Order, IconMacro Macro)>();
            var order = 0;
            foreach (var pack in FilterPacks(_snapshot.Packs, packFilter))
            {
                foreach (var macro in pack.Macros)
                {
                    var score = Score(terms, macro.Name, new[] { macro.Title, macro.Description, pack.Id, pack.DisplayName });
                    if (score >= 0) scored.Add((score, order, macro));
                    order++;
                }
            }
            return scored.OrderBy(s => s.Score).ThenBy(s => s.Order).Select(s => s.Macro).ToList().AsReadOnly();
        }

        /// <summary>The icon with the exact id <c>pack:name</c>; null when unknown.</summary>
        public IconDefinition? Find(string? iconId)
        {
            if (string.IsNullOrEmpty(iconId)) return null;
            return _snapshot.Icons.TryGetValue(iconId, out var icon) ? icon : null;
        }

        /// <summary>The macro with the exact id <c>pack:name</c>; null when unknown.</summary>
        public IconMacro? FindMacro(string? macroId)
        {
            if (string.IsNullOrEmpty(macroId)) return null;
            return _snapshot.Packs.SelectMany(p => p.Macros).FirstOrDefault(m => string.Equals(m.Id, macroId, StringComparison.Ordinal));
        }

        private static IEnumerable<IconPack> FilterPacks(IReadOnlyList<IconPack> packs, string? filter)
        {
            var f = filter?.Trim();
            if (string.IsNullOrEmpty(f) || f.Equals(AllFilter, StringComparison.OrdinalIgnoreCase)) return packs;
            if (f.Equals(CustomFilter, StringComparison.OrdinalIgnoreCase)) return packs.Where(p => p.Kind == IconPackKind.LocalFolder);
            return packs.Where(p => p.Id.Equals(f, StringComparison.OrdinalIgnoreCase));
        }

        private static string[] Terms(string? query) =>
            (query ?? string.Empty).ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Sum of per-term scores (0 exact name, 1 name prefix, 2 word prefix, 3 substring); -1 when a term doesn't match.</summary>
        private static int Score(string[] terms, string name, IEnumerable<string?> others)
        {
            if (terms.Length == 0) return 0;
            var lowerName = name.ToLowerInvariant();
            var fields = new List<string> { lowerName };
            fields.AddRange(others.Where(o => !string.IsNullOrEmpty(o)).Select(o => o!.ToLowerInvariant()));
            var total = 0;
            foreach (var term in terms)
            {
                int score;
                if (lowerName == term) score = 0;
                else if (lowerName.StartsWith(term, StringComparison.Ordinal)) score = 1;
                else if (fields.Any(f => Words(f).Any(w => w.StartsWith(term, StringComparison.Ordinal)))) score = 2;
                else if (fields.Any(f => f.Contains(term, StringComparison.Ordinal))) score = 3;
                else return -1;
                total += score;
            }
            return total;
        }

        private static IEnumerable<string> Words(string text) =>
            text.Split(new[] { ' ', '-', '_', '/', ',', '.', ':' }, StringSplitOptions.RemoveEmptyEntries);

        #endregion

        #region SVG

        /// <summary>
        /// A standalone SVG for a tile or export: <c>&lt;svg xmlns viewBox width height&gt;</c> + the
        /// (already sanitized) body. <paramref name="size"/> is clamped to 8–1024.
        /// </summary>
        public string BuildStandaloneSvg(IconDefinition icon, int size = 24)
        {
            if (icon == null) throw new ArgumentNullException(nameof(icon));
            var px = System.Math.Clamp(size, 8, 1024).ToString(CultureInfo.InvariantCulture);
            var viewBox = SafeViewBox(icon.ViewBox);
            return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{viewBox}\" width=\"{px}\" height=\"{px}\">{icon.SvgBody}</svg>";
        }

        private static string SafeViewBox(string? viewBox) =>
            viewBox != null && ViewBoxPattern.IsMatch(viewBox.Trim()) ? viewBox.Trim() : BuiltInIconPacks.ViewBox;

        #endregion

        #region Insert planning

        /// <summary>
        /// Plans an icon insert (spec §3.3.1): <see cref="IconInsertMode.NodeWithIcon"/> writes
        /// <c>id[Label]</c> + <c>%% @icon id pack:name</c> at the caret of a flowchart (a new fenced /
        /// new flowchart outside a diagram); <see cref="IconInsertMode.ArchitectureService"/> writes
        /// <c>service id(fallback)[Label]</c> + the directive in an <c>architecture-beta</c> diagram;
        /// <see cref="IconInsertMode.IconOnNode"/> sets the directive for <c>request.NodeId</c>.
        /// </summary>
        public MermaidInsertionPlan PlanInsert(IconInsertRequest request)
        {
            const InsertionMode failMode = InsertionMode.IntoExistingDiagram;
            try
            {
                if (request == null) return Fail(failMode, UnknownIconMessage);
                var icon = Find(request.IconId);
                if (icon == null) return Fail(failMode, UnknownIconMessage);

                return request.Mode switch
                {
                    IconInsertMode.NodeWithIcon => PlanNodeOrService(request, icon, architecture: false),
                    IconInsertMode.ArchitectureService => PlanNodeOrService(request, icon, architecture: true),
                    IconInsertMode.IconOnNode => PlanIconOnNode(request, icon),
                    _ => Fail(failMode, "Pick an insert mode")
                };
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException or FormatException)
            {
                return Fail(failMode, ex.Message);
            }
        }

        private MermaidInsertionPlan PlanNodeOrService(IconInsertRequest request, IconDefinition icon, bool architecture)
        {
            var text = request.DocumentText ?? string.Empty;
            var lines = MarkdownFenceScanner.SplitLines(text);
            var caret = System.Math.Clamp(request.CaretLine, 1, lines.Length);
            var block = BlockAtCaret(text, request.IsMarkdown, caret);

            var wantedType = architecture ? "architecture" : "flowchart";
            if (block != null && block.Type != wantedType)
            {
                return Fail(InsertionMode.IntoExistingDiagram, architecture ? NeedsArchitectureMessage : NeedsFlowchartMessage);
            }

            var existing = block == null ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : ExistingIds(lines, block);
            var idResult = ResolveNodeId(request.NodeId, icon, existing);
            if (idResult.Error != null) return Fail(InsertionMode.IntoExistingDiagram, idResult.Error);
            var id = idResult.Id!;

            var label = string.IsNullOrWhiteSpace(request.Label) ? icon.Title : request.Label!;
            var labelError = MermaidSourceEditService.ValidateLabel(label);
            if (labelError != null) return Fail(InsertionMode.IntoExistingDiagram, labelError);

            string nodeLine;
            if (architecture)
            {
                if (label.IndexOfAny(new[] { '[', ']', '(', ')', '"', '`' }) >= 0)
                {
                    return Fail(InsertionMode.IntoExistingDiagram, "Architecture labels can't contain brackets or quotes");
                }
                nodeLine = $"service {id}({icon.ArchitectureFallback})[{label.Trim()}]";
            }
            else
            {
                nodeLine = id + MermaidSourceEditService.EscapeLabel(label, "[", "]");
            }
            var directive = $"%% @icon {id} {icon.Id}";

            if (block != null)
            {
                return MermaidInsertionPlanner.PlanInsert(text, request.IsMarkdown, caret, request.CaretColumn,
                    nodeLine + "\n" + directive, isFullDiagram: false);
            }

            var header = architecture ? "architecture-beta" : "flowchart TD";
            var code = header + "\n    " + nodeLine + "\n    " + directive;
            if (!request.IsMarkdown && lines.Any(l => !string.IsNullOrWhiteSpace(l)))
            {
                // A .mmd whose only content has no diagram header.
                return Fail(InsertionMode.RawAtCursor, MermaidInsertionPlanner.MmdHasDiagramMessage);
            }
            return MermaidInsertionPlanner.PlanInsert(text, request.IsMarkdown, caret, request.CaretColumn, code, isFullDiagram: true);
        }

        private MermaidInsertionPlan PlanIconOnNode(IconInsertRequest request, IconDefinition icon)
        {
            if (string.IsNullOrWhiteSpace(request.NodeId)) return Fail(InsertionMode.IntoExistingDiagram, NeedsSelectedNodeMessage);
            var text = request.DocumentText ?? string.Empty;
            int diagramIndex;
            if (request.DiagramIndex is int index)
            {
                diagramIndex = index;
            }
            else
            {
                var lines = MarkdownFenceScanner.SplitLines(text);
                var block = BlockAtCaret(text, request.IsMarkdown, System.Math.Clamp(request.CaretLine, 1, lines.Length));
                if (block == null) return Fail(InsertionMode.IntoExistingDiagram, NeedsSelectedNodeMessage);
                diagramIndex = block.Index;
            }

            var result = SetNodeIcon(text, request.IsMarkdown, diagramIndex, request.NodeId!.Trim(), icon.Id);
            if (!result.Success) return Fail(InsertionMode.IntoExistingDiagram, result.ErrorMessage ?? MermaidCanvasEditService.StaleDiagramMessage);
            var edit = result.Edit;
            var caretAfter = edit == null ? result.ModifiedLine : edit.StartLine + System.Math.Max(0, edit.NewLines.Count - 1);
            return new MermaidInsertionPlan(true, InsertionMode.IntoExistingDiagram, edit, caretAfter, result.Summary, null);
        }

        /// <summary>The diagram holding the caret (Markdown: fence range; .mmd: the whole file when it has a header).</summary>
        private static DiagramBlock? BlockAtCaret(string text, bool isMarkdown, int caret)
        {
            var blocks = MermaidElementLocator.EnumerateBlocks(text, isMarkdown);
            var block = isMarkdown
                ? blocks.FirstOrDefault(b => caret >= b.FenceLine && caret <= (b.CloseFenceLine ?? b.ContentEndLine))
                : blocks.FirstOrDefault();
            return block == null || block.HeaderLine <= 0 ? null : block;
        }

        /// <summary>Node ids (flowchart: nodes and subgraphs; architecture: services, groups, junctions) of a block.</summary>
        private static HashSet<string> ExistingIds(string[] lines, DiagramBlock block)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (block.Type == "flowchart")
            {
                var model = FlowchartStatementParser.Parse(lines, block);
                if (model != null)
                {
                    foreach (var id in model.NodeIds) ids.Add(id);
                    foreach (var id in model.SubgraphIds) ids.Add(id);
                }
            }
            else
            {
                var last = System.Math.Min(block.ContentEndLine, lines.Length);
                for (var line = block.HeaderLine + 1; line <= last; line++)
                {
                    var match = ArchitectureIdLine.Match(lines[line - 1]);
                    if (match.Success) ids.Add(match.Groups["id"].Value);
                }
            }
            return ids;
        }

        private static (string? Id, string? Error) ResolveNodeId(string? requested, IconDefinition icon, HashSet<string> existing)
        {
            if (!string.IsNullOrWhiteSpace(requested))
            {
                var id = requested.Trim();
                var error = MermaidCanvasEditService.ValidateNodeId(id, existing);
                return error == null ? (id, null) : (null, error);
            }
            return (GenerateNodeId(icon.Name, existing), null);
        }

        /// <summary><c>lambda1</c>, <c>lambda2</c>, … from the icon name (<c>-</c> → <c>_</c>), unique in the block.</summary>
        internal static string GenerateNodeId(string iconName, IReadOnlySet<string> existing)
        {
            var sb = new StringBuilder();
            foreach (var c in iconName ?? string.Empty)
            {
                if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
                else if (c is '-' or '_' && sb.Length > 0 && sb[^1] != '_') sb.Append('_');
            }
            var stem = sb.ToString().Trim('_');
            if (stem.Length == 0) stem = "icon";
            if (char.IsDigit(stem[0])) stem = "n" + stem;
            if (stem.Length > 48) stem = stem.Substring(0, 48);
            for (var n = 1; ; n++)
            {
                var candidate = stem + n.ToString(CultureInfo.InvariantCulture);
                if (MermaidCanvasEditService.ValidateNodeId(candidate, existing) == null) return candidate;
            }
        }

        #endregion

        #region @icon directive

        /// <summary>
        /// Sets (or with a null <paramref name="iconId"/> removes) <c>%% @icon nodeId pack:name</c> in
        /// diagram <paramref name="diagramIndex"/>. An existing directive for the node is replaced in
        /// place (duplicates removed); a new one goes after the last
        /// <c>classDef|class|style|linkStyle</c> line, else after the last content line (never inside a
        /// subgraph; before the closing fence), indented like the line above. One undoable edit.
        /// </summary>
        public CanvasEditResult SetNodeIcon(string? text, bool isMarkdown, int diagramIndex, string nodeId, string? iconId)
        {
            var source = text ?? string.Empty;
            try
            {
                var lines = MarkdownFenceScanner.SplitLines(source);
                var blocks = MermaidElementLocator.EnumerateBlocks(source, isMarkdown);
                if (diagramIndex < 0 || diagramIndex >= blocks.Count) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                var block = blocks[diagramIndex];
                if (block.HeaderLine <= 0 || (block.Type != "flowchart" && block.Type != "architecture"))
                {
                    return CanvasEditResult.Fail(source, IconTargetUnsupportedMessage);
                }

                var id = nodeId?.Trim();
                if (string.IsNullOrEmpty(id) || id.Length > 200) return CanvasEditResult.Fail(source, NeedsSelectedNodeMessage);
                if (!ExistingIds(lines, block).Contains(id)) return CanvasEditResult.Fail(source, $"Node '{Truncate(id, 40)}' is not in this diagram");

                IconDefinition? icon = null;
                if (iconId != null)
                {
                    if (!IconIdPattern.IsMatch(iconId) || (icon = Find(iconId)) == null) return CanvasEditResult.Fail(source, UnknownIconMessage);
                }

                var last = System.Math.Min(block.ContentEndLine, lines.Length);
                var existing = new List<int>();
                for (var line = block.HeaderLine + 1; line <= last; line++)
                {
                    var match = IconDirectiveLine.Match(lines[line - 1]);
                    if (match.Success && string.Equals(match.Groups["id"].Value, id, StringComparison.Ordinal)) existing.Add(line);
                }

                if (icon == null)
                {
                    if (existing.Count == 0) return new CanvasEditResult(true, source, 0, "No icon to remove", null) { NodeId = id };
                    return SpanEdit(source, lines, existing, null, -1, $"Removed the icon from {id}", id);
                }

                if (existing.Count > 0)
                {
                    var first = existing[0];
                    var indent = IconDirectiveLine.Match(lines[first - 1]).Groups["indent"].Value;
                    var newLine = $"{indent}%% @icon {id} {icon.Id}";
                    return SpanEdit(source, lines, existing, newLine, first, $"Set the icon of {id} to {icon.Title}", id);
                }

                var anchor = FindDirectiveAnchor(lines, block);
                var anchorText = lines[anchor - 1];
                var lineIndent = anchor == block.HeaderLine
                    ? MermaidSourceEditService.BodyIndent(lines, block)
                    : MermaidSourceEditService.LeadingWhitespace(anchorText);
                var directive = $"{lineIndent}%% @icon {id} {icon.Id}";
                var edit = new SourceEdit(anchor, 1, new[] { anchorText, directive }, new[] { anchorText });
                if (!MermaidSourceEditService.TryApply(source, edit, out var updated)) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
                return new CanvasEditResult(true, updated, anchor + 1, $"Set the icon of {id} to {icon.Title}", null) { Edit = edit, NodeId = id };
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
            {
                return CanvasEditResult.Fail(source, ex.Message);
            }
        }

        /// <summary>Replaces line <paramref name="keepLine"/> with <paramref name="replacement"/> and deletes the other listed lines, as one edit.</summary>
        private static CanvasEditResult SpanEdit(string source, string[] lines, List<int> touched, string? replacement, int keepLine, string summary, string id)
        {
            var first = touched.Min();
            var lastLine = touched.Max();
            var oldLines = new List<string>();
            var newLines = new List<string>();
            for (var line = first; line <= lastLine; line++)
            {
                oldLines.Add(lines[line - 1]);
                if (line == keepLine && replacement != null) newLines.Add(replacement);
                else if (!touched.Contains(line)) newLines.Add(lines[line - 1]);
            }
            var edit = new SourceEdit(first, oldLines.Count, newLines, oldLines);
            if (!MermaidSourceEditService.TryApply(source, edit, out var updated)) return CanvasEditResult.Fail(source, MermaidCanvasEditService.StaleDiagramMessage);
            return new CanvasEditResult(true, updated, first, summary, null) { Edit = edit, NodeId = id };
        }

        /// <summary>
        /// §3.2.4 placement: the last style-family directive of the block, else its last non-blank
        /// line (the header when empty); moved to the closing <c>end</c> when it sits inside a subgraph.
        /// </summary>
        internal static int FindDirectiveAnchor(string[] lines, DiagramBlock block)
        {
            var last = System.Math.Min(block.ContentEndLine, lines.Length);
            var anchor = 0;
            for (var line = block.HeaderLine + 1; line <= last; line++)
            {
                if (StyleFamilyLine.IsMatch(lines[line - 1])) anchor = line;
            }
            if (anchor == 0)
            {
                for (var line = last; line > block.HeaderLine; line--)
                {
                    if (!string.IsNullOrWhiteSpace(lines[line - 1])) { anchor = line; break; }
                }
            }
            if (anchor == 0) return block.HeaderLine;
            if (block.Type != "flowchart") return anchor;

            // Subgraph depth at the anchor; if inside one, move to the end of the outermost open subgraph.
            var depth = 0;
            for (var line = block.HeaderLine + 1; line <= anchor; line++)
            {
                var code = lines[line - 1].Trim();
                if (Regex.IsMatch(code, @"^subgraph(\s|$)")) depth++;
                else if (depth > 0 && (code == "end" || code.StartsWith("end;", StringComparison.Ordinal) || code.StartsWith("end ", StringComparison.Ordinal))) depth--;
            }
            if (depth == 0) return anchor;
            for (var line = anchor + 1; line <= last; line++)
            {
                var code = lines[line - 1].Trim();
                if (Regex.IsMatch(code, @"^subgraph(\s|$)")) depth++;
                else if (code == "end" || code.StartsWith("end;", StringComparison.Ordinal) || code.StartsWith("end ", StringComparison.Ordinal))
                {
                    depth--;
                    if (depth == 0) return line;
                }
            }
            return anchor;
        }

        private static string Truncate(string value, int max) => value.Length <= max ? value : value.Substring(0, max) + "…";

        #endregion

        #region Icon map

        /// <summary>
        /// The render payload's <c>iconMap</c>:
        /// <c>{"icons":{"aws:lambda":{"vb":"0 0 24 24","body":"…"}},"nodes":[{"d":0,"id":"lambda1","icon":"aws:lambda","dir":"TB"}]}</c>.
        /// Only icons used by an <c>%% @icon</c> directive; unknown ids skipped; the first directive per
        /// node wins; <c>dir</c> is the flowchart direction (TB/BT/LR/RL; TB otherwise). Capped at
        /// <see cref="MaxIconMapChars"/> (later nodes dropped). Default encoder: safe to splice into a script.
        /// </summary>
        public string BuildIconMapJson(string? text, bool isMarkdown)
        {
            var icons = new Dictionary<string, object>(StringComparer.Ordinal);
            var nodes = new List<object>();
            try
            {
                var lines = MarkdownFenceScanner.SplitLines(text);
                var size = 24;
                var dropped = 0;
                foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown))
                {
                    if (block.HeaderLine <= 0) continue;
                    var dir = DirectionOf(lines[block.HeaderLine - 1]);
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    var last = System.Math.Min(block.ContentEndLine, lines.Length);
                    for (var line = block.HeaderLine + 1; line <= last; line++)
                    {
                        var match = IconDirectiveLine.Match(lines[line - 1]);
                        if (!match.Success) continue;
                        var nodeId = match.Groups["id"].Value;
                        var iconId = match.Groups["icon"].Value;
                        if (nodeId.Length > 200 || !seen.Add(nodeId)) continue;
                        var icon = Find(iconId);
                        if (icon == null) continue;

                        var node = new NodeEntry(block.Index, nodeId, icon.Id, dir);
                        var cost = JsonSerializer.Serialize(node).Length + 1;
                        IconEntry? iconEntry = null;
                        if (!icons.ContainsKey(icon.Id))
                        {
                            iconEntry = new IconEntry(SafeViewBox(icon.ViewBox), icon.SvgBody);
                            cost += JsonSerializer.Serialize(icon.Id).Length + JsonSerializer.Serialize(iconEntry).Length + 2;
                        }
                        if (size + cost > MaxIconMapChars)
                        {
                            dropped++;
                            continue;
                        }
                        size += cost;
                        if (iconEntry != null) icons[icon.Id] = iconEntry;
                        nodes.Add(node);
                    }
                }
                if (dropped > 0) System.Diagnostics.Debug.WriteLine($"Icon map capped at {MaxIconMapChars} characters; {dropped} icon directive(s) dropped.");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                System.Diagnostics.Debug.WriteLine($"Icon map failed: {ex.Message}");
            }
            return JsonSerializer.Serialize(new Dictionary<string, object> { ["icons"] = icons, ["nodes"] = nodes });
        }

        private static string DirectionOf(string headerLine)
        {
            var match = FlowchartDirection.Match(headerLine);
            if (!match.Success) return "TB";
            var dir = match.Groups["dir"].Value.ToUpperInvariant();
            return dir == "TD" ? "TB" : dir;
        }

        private sealed record NodeEntry(
            [property: System.Text.Json.Serialization.JsonPropertyName("d")] int D,
            [property: System.Text.Json.Serialization.JsonPropertyName("id")] string Id,
            [property: System.Text.Json.Serialization.JsonPropertyName("icon")] string Icon,
            [property: System.Text.Json.Serialization.JsonPropertyName("dir")] string Dir);

        private sealed record IconEntry(
            [property: System.Text.Json.Serialization.JsonPropertyName("vb")] string Vb,
            [property: System.Text.Json.Serialization.JsonPropertyName("body")] string Body);

        #endregion

        #region Macros

        /// <summary>The <c>${name}</c> placeholders of a template, in first-use order.</summary>
        public static IReadOnlyList<string> FindPlaceholders(string? template)
        {
            if (string.IsNullOrEmpty(template)) return Array.Empty<string>();
            return Placeholder.Matches(template).Select(m => m.Groups["name"].Value).Distinct(StringComparer.Ordinal).ToList().AsReadOnly();
        }

        /// <summary>
        /// Expands <paramref name="macro"/> (every <c>${name}</c> replaced with its validated value,
        /// <c>"</c> written as <c>#quot;</c>) and plans the insert: the full diagram outside a diagram,
        /// or its body lines when the caret is inside a diagram of the macro's kind. A placeholder the
        /// macro doesn't declare, a value for an unknown placeholder or a missing/invalid value fails.
        /// </summary>
        public MermaidInsertionPlan PlanMacro(string? documentText, bool isMarkdown, int caretLine, int caretColumn,
            IconMacro macro, IReadOnlyDictionary<string, string> values)
        {
            try
            {
                if (macro == null || string.IsNullOrWhiteSpace(macro.Template)) return Fail(InsertionMode.NewFenceAtCursor, MermaidInsertionPlanner.NothingToInsertMessage);
                var declared = new HashSet<string>(macro.Placeholders ?? Array.Empty<string>(), StringComparer.Ordinal);
                values ??= new Dictionary<string, string>();

                foreach (var key in values.Keys)
                {
                    if (!declared.Contains(key)) return Fail(InsertionMode.NewFenceAtCursor, $"Unknown placeholder '{Truncate(key, 40)}'");
                }

                string? error = null;
                var expanded = Placeholder.Replace(macro.Template, m =>
                {
                    var name = m.Groups["name"].Value;
                    if (error != null) return m.Value;
                    if (!declared.Contains(name))
                    {
                        error = $"Unknown placeholder '{name}'";
                        return m.Value;
                    }
                    if (!values.TryGetValue(name, out var value))
                    {
                        error = $"Fill in '{name}'";
                        return m.Value;
                    }
                    var valueError = MermaidSourceEditService.ValidateLabel(value);
                    if (valueError != null)
                    {
                        error = $"{name}: {valueError}";
                        return m.Value;
                    }
                    return value.Replace("\"", "#quot;", StringComparison.Ordinal);
                });
                if (error != null) return Fail(InsertionMode.NewFenceAtCursor, error);

                var text = documentText ?? string.Empty;
                var lines = MarkdownFenceScanner.SplitLines(text);
                var caret = System.Math.Clamp(caretLine, 1, lines.Length);
                var block = BlockAtCaret(text, isMarkdown, caret);
                if (block != null)
                {
                    if (!string.Equals(block.Type, macro.DiagramKind, StringComparison.OrdinalIgnoreCase))
                    {
                        return Fail(InsertionMode.IntoExistingDiagram, $"This macro needs a {macro.DiagramKind} diagram (or put the cursor outside a diagram)");
                    }
                    var body = StripHeader(expanded);
                    return MermaidInsertionPlanner.PlanInsert(text, isMarkdown, caret, caretColumn, body, isFullDiagram: false);
                }
                return MermaidInsertionPlanner.PlanInsert(text, isMarkdown, caret, caretColumn, expanded, isFullDiagram: true);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or RegexMatchTimeoutException)
            {
                return Fail(InsertionMode.NewFenceAtCursor, ex.Message);
            }
        }

        /// <summary>The template without front matter, init directives and its header line (body lines only).</summary>
        private static string StripHeader(string template)
        {
            var blocks = MermaidElementLocator.EnumerateBlocks(template, isMarkdown: false);
            if (blocks.Count == 0 || blocks[0].HeaderLine <= 0) return template;
            var lines = MarkdownFenceScanner.SplitLines(template);
            return string.Join("\n", lines.Skip(blocks[0].HeaderLine));
        }

        #endregion

        private static MermaidInsertionPlan Fail(InsertionMode mode, string error) => new(false, mode, null, 0, error, error);
    }
}
