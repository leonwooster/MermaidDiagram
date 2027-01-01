using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary>Emitted Mermaid plus counts; <see cref="IsEmpty"/> when there was nothing to draw.</summary>
internal sealed record CodebaseEmitResult(string Text, int NodeCount, int EdgeCount, IReadOnlyList<string> Warnings, bool IsEmpty);

/// <summary>
/// The four emitters and their id/label helpers. Ids are generated (e1, c1, m1, d1, f1, g1) and
/// match <c>^[A-Za-z][A-Za-z0-9_]*$</c>; labels are always quoted with <c>"</c> → <c>#quot;</c>.
/// Everything is sorted ordinally, so the same input always gives the same text.
/// </summary>
internal static class CodebaseMermaidEmitter
{
    public const int MaxAttributesPerEntity = 12;
    public const int MaxMembersPerClass = 8;
    private const int MaxMemberTextLength = 80;

    private static readonly Regex SafeIdRegex = new("^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // ------------------------------------------------------------------ helpers

    /// <summary>Text safe inside <c>["…"]</c>: entity codes for # " &lt; &gt; and backtick; line breaks become spaces.</summary>
    internal static string EscapeLabel(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            switch (c)
            {
                case '#': sb.Append("#35;"); break;
                case '"': sb.Append("#quot;"); break;
                case '<': sb.Append("#lt;"); break;
                case '>': sb.Append("#gt;"); break;
                case '`': sb.Append("#96;"); break;
                case '\r':
                case '\n':
                case '\t': sb.Append(' '); break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }

    internal static string Quoted(string text) => "\"" + EscapeLabel(text) + "\"";

    internal static bool IsSafeId(string id) => SafeIdRegex.IsMatch(id);

    internal static string Id(string prefix, int number) => prefix + number.ToString(CultureInfo.InvariantCulture);

    private static string Plural(int count, string singular) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? singular : singular + "s");

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Keeps the <paramref name="max"/> best-connected items (ties keep the original order).</summary>
    private static List<T> TopByDegree<T>(IReadOnlyList<T> items, Func<T, string> key, IEnumerable<(string A, string B)> edges, int max)
    {
        var degree = items.ToDictionary(key, _ => 0, StringComparer.Ordinal);
        foreach (var (a, b) in edges)
        {
            if (degree.ContainsKey(a)) degree[a]++;
            if (degree.ContainsKey(b) && b != a) degree[b]++;
        }

        var kept = items
            .Select((item, index) => (item, index))
            .OrderByDescending(x => degree[key(x.item)])
            .ThenBy(x => x.index)
            .Take(max)
            .Select(x => x.index)
            .ToHashSet();
        return items.Where((_, index) => kept.Contains(index)).ToList();
    }

    // ------------------------------------------------------------------ ER

    public static CodebaseEmitResult EmitEr(string header, ErModel model, int maxNodes)
    {
        var warnings = new List<string>();
        var entities = model.Entities
            .GroupBy(e => e.Name, StringComparer.Ordinal).Select(g => g.First())
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ToList();
        if (entities.Count == 0) return new CodebaseEmitResult(string.Empty, 0, 0, warnings, true);

        if (entities.Count > maxNodes)
        {
            var total = entities.Count;
            entities = TopByDegree(entities, e => e.Name, model.Relationships.Select(r => (r.Parent, r.Child)), maxNodes);
            warnings.Add($"Showing {N(maxNodes)} of {N(total)} tables (most connected)");
        }

        // Valid names are their own ids; anything else gets eN["original"].
        var plainIds = entities.Select(e => e.Name).Where(IsSafeId).ToHashSet(StringComparer.Ordinal);
        var ids = new Dictionary<string, (string Id, bool Aliased)>(StringComparer.Ordinal);
        var usedIds = new HashSet<string>(plainIds, StringComparer.Ordinal);
        for (var i = 0; i < entities.Count; i++)
        {
            var name = entities[i].Name;
            if (IsSafeId(name))
            {
                ids[name] = (name, false);
                continue;
            }

            var id = Id("e", i + 1);
            while (!usedIds.Add(id)) id += "_";
            ids[name] = (id, true);
        }

        var sb = new StringBuilder();
        sb.Append(header).Append('\n');
        sb.Append("erDiagram\n");
        foreach (var entity in entities)
        {
            var (id, aliased) = ids[entity.Name];
            var head = aliased ? $"{id}[{Quoted(entity.Name)}]" : id;
            if (entity.Attributes.Count == 0)
            {
                sb.Append("  ").Append(head).Append('\n');
                continue;
            }

            sb.Append("  ").Append(head).Append(" {\n");
            foreach (var attribute in entity.Attributes.Take(MaxAttributesPerEntity))
            {
                sb.Append("    ").Append(ErType(attribute.Type)).Append(' ').Append(ErAttributeName(attribute.Name));
                if (attribute.Keys.Length > 0) sb.Append(' ').Append(attribute.Keys);
                sb.Append('\n');
            }

            if (entity.Attributes.Count > MaxAttributesPerEntity)
            {
                sb.Append("    string _more_").Append(N(entity.Attributes.Count - MaxAttributesPerEntity)).Append("_columns\n");
            }

            sb.Append("  }\n");
        }

        var order = entities.Select((e, i) => (e.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.Ordinal);
        var relationships = model.Relationships
            .Where(r => ids.ContainsKey(r.Parent) && ids.ContainsKey(r.Child))
            .Distinct()
            .OrderBy(r => order[r.Parent]).ThenBy(r => order[r.Child]).ThenBy(r => r.Label, StringComparer.Ordinal).ThenBy(r => r.Cardinality, StringComparer.Ordinal)
            .ToList();
        foreach (var r in relationships)
        {
            sb.Append("  ").Append(ids[r.Parent].Id).Append(' ').Append(r.Cardinality).Append(' ').Append(ids[r.Child].Id)
              .Append(" : ").Append(Quoted(r.Label)).Append('\n');
        }

        return new CodebaseEmitResult(sb.ToString(), entities.Count, relationships.Count, warnings, false);
    }

    /// <summary>"varchar(255)" → "varchar", "double precision" → "double_precision"; anything else odd → "string".</summary>
    internal static string ErType(string type)
    {
        var t = Regex.Replace(type ?? string.Empty, @"\([^)]*\)", string.Empty).Trim();
        t = Regex.Replace(t, @"\s+", "_");
        t = t.Replace("[]", "_array");
        return IsSafeId(t) ? t : "string";
    }

    /// <summary>Attribute names keep [A-Za-z0-9_]; other characters become '_'.</summary>
    internal static string ErAttributeName(string name)
    {
        var n = Regex.Replace(name ?? string.Empty, @"[^A-Za-z0-9_]", "_");
        if (n.Length == 0) return "column";
        return char.IsDigit(n[0]) ? "c_" + n : n;
    }

    // ------------------------------------------------------------------ Class

    public static CodebaseEmitResult EmitClass(string header, TypeModel model, int maxNodes)
    {
        var warnings = new List<string>();
        if (model.Types.Count == 0) return new CodebaseEmitResult(string.Empty, 0, 0, warnings, true);

        var referencedExternals = model.Relations.Select(r => r.From).Concat(model.Relations.Select(r => r.To)).ToHashSet(StringComparer.Ordinal);
        var nodes = model.Types.Concat(model.ExternalTypes.Where(t => referencedExternals.Contains(t.Key))).ToList();
        if (nodes.Count > maxNodes)
        {
            var total = nodes.Count;
            nodes = TopByDegree(nodes, n => n.Key, model.Relations.Select(r => (r.From, r.To)), maxNodes);
            warnings.Add($"Showing {N(maxNodes)} of {N(total)} types (most connected)");
        }

        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < nodes.Count; i++)
        {
            ids[nodes[i].Key] = Id("c", i + 1);
            order[nodes[i].Key] = i;
        }

        var sb = new StringBuilder();
        sb.Append(header).Append('\n');
        sb.Append("classDiagram\n");
        foreach (var node in nodes)
        {
            var id = ids[node.Key];
            var generics = node.GenericParameters.Select(g => Regex.Replace(g, @"[^\w]", string.Empty)).Where(g => g.Length > 0).ToList();
            var head = generics.Count > 0 ? $"class {id}~{string.Join(", ", generics)}~[{Quoted(node.DisplayName)}]" : $"class {id}[{Quoted(node.DisplayName)}]";

            var lines = new List<string>();
            var annotation = Annotation(node);
            if (annotation != null) lines.Add($"<<{annotation}>>");
            foreach (var member in node.Members.Take(MaxMembersPerClass)) lines.Add(MemberText(member));
            if (node.Members.Count > MaxMembersPerClass) lines.Add($"+{N(node.Members.Count - MaxMembersPerClass)} more…");

            if (lines.Count == 0)
            {
                sb.Append("  ").Append(head).Append('\n');
                continue;
            }

            sb.Append("  ").Append(head).Append(" {\n");
            foreach (var line in lines) sb.Append("    ").Append(line).Append('\n');
            sb.Append("  }\n");
        }

        var relations = model.Relations
            .Where(r => ids.ContainsKey(r.From) && ids.ContainsKey(r.To))
            .OrderBy(r => order[r.From]).ThenBy(r => order[r.To]).ThenBy(r => r.Kind).ThenBy(r => r.Label ?? string.Empty, StringComparer.Ordinal)
            .ToList();
        foreach (var r in relations)
        {
            var from = ids[r.From];
            var to = ids[r.To];
            var label = r.Label == null ? string.Empty : Regex.Replace(r.Label, @"[^\w]", string.Empty);
            var line = r.Kind switch
            {
                TypeRelationKind.Inheritance => $"{from} <|-- {to}",
                TypeRelationKind.Realization => $"{from} <|.. {to}",
                TypeRelationKind.CollectionAssociation => $"{from} \"1\" --> \"*\" {to}",
                _ => $"{from} --> {to}"
            };
            if (label.Length > 0 && r.Kind is TypeRelationKind.Association or TypeRelationKind.CollectionAssociation) line += " : " + label;
            sb.Append("  ").Append(line).Append('\n');
        }

        return new CodebaseEmitResult(sb.ToString(), nodes.Count, relations.Count, warnings, false);
    }

    private static string? Annotation(TypeNode node) => node.Kind switch
    {
        CodeTypeKind.Interface => "interface",
        CodeTypeKind.Enum => "enum",
        CodeTypeKind.Record => "record",
        CodeTypeKind.Struct => "struct",
        CodeTypeKind.TypeAlias => "type",
        _ => node.IsAbstract ? "abstract" : null
    };

    /// <summary>"+string Name", "-Load(string path) Task~bool~", "Red" (enum value).</summary>
    internal static string MemberText(ParsedMember member)
    {
        var name = CleanMemberText(member.Name, keepParentheses: false);
        string text;
        switch (member.Kind)
        {
            case CodeMemberKind.EnumValue:
                return Truncate(name);
            case CodeMemberKind.Method:
                var parameters = CleanMemberText(member.Parameters ?? string.Empty, keepParentheses: false);
                if (parameters.Length > 40) parameters = parameters.Substring(0, 39).TrimEnd() + "…";
                var returns = member.Type == null ? string.Empty : CleanMemberText(member.Type, keepParentheses: false);
                text = $"{name}({parameters})" + (returns.Length > 0 ? " " + returns : string.Empty);
                break;
            default:
                var type = member.Type == null ? string.Empty : CleanMemberText(member.Type, keepParentheses: false);
                text = type.Length > 0 ? $"{type} {name}" : name;
                break;
        }

        return member.Visibility + Truncate(text);
    }

    private static string CleanMemberText(string text, bool keepParentheses)
    {
        var t = Regex.Replace(text, "[{}\"'`;#*$\\\\]", string.Empty);
        t = t.Replace('<', '~').Replace('>', '~');
        if (!keepParentheses) t = t.Replace('(', '[').Replace(')', ']');
        return Regex.Replace(t, @"\s+", " ").Trim();
    }

    private static string Truncate(string text) =>
        text.Length <= MaxMemberTextLength ? text : text.Substring(0, MaxMemberTextLength - 1).TrimEnd() + "…";

    // ------------------------------------------------------------------ Dependency graph

    public static CodebaseEmitResult EmitDependency(string header, DependencyModel model, int maxNodes)
    {
        var warnings = new List<string>();
        if (model.Edges.Count == 0) return new CodebaseEmitResult(string.Empty, 0, 0, warnings, true);

        var nodes = model.Nodes.ToDictionary(n => n.Key, StringComparer.Ordinal);
        var currentNodes = model.Nodes.ToList();
        var currentEdges = model.Edges.ToList();

        if (currentNodes.Count > maxNodes)
        {
            var maxDirectoryDepth = model.Nodes.Where(n => !n.IsExternal && !n.IsNamespace).Select(n => n.Segments.Count).DefaultIfEmpty(0).Max();
            var maxNamespaceParts = model.Nodes.Where(n => n.IsNamespace).Select(n => n.Segments.Count).DefaultIfEmpty(1).Max();
            for (var step = 0; ; step++)
            {
                var fileCap = maxDirectoryDepth - step;
                var namespaceCap = maxNamespaceParts - 1 - step;
                (currentNodes, currentEdges) = Collapse(model, nodes, System.Math.Max(0, fileCap), System.Math.Max(1, namespaceCap));
                if (currentNodes.Count <= maxNodes || (fileCap <= 0 && namespaceCap <= 1)) break;
            }

            warnings.Add($"Grouped by folder to fit {N(maxNodes)} nodes");
            if (currentNodes.Count > maxNodes)
            {
                var total = currentNodes.Count;
                currentNodes = TopByDegree(currentNodes, n => n.Key, currentEdges, maxNodes);
                warnings.Add($"Showing {N(maxNodes)} of {N(total)} nodes (most connected)");
            }
        }

        currentNodes = currentNodes
            .OrderBy(n => n.IsExternal)
            .ThenBy(n => n.Label, StringComparer.Ordinal)
            .ThenBy(n => n.Key, StringComparer.Ordinal)
            .ToList();
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < currentNodes.Count; i++)
        {
            ids[currentNodes[i].Key] = Id("m", i + 1);
            order[currentNodes[i].Key] = i;
        }

        var sb = new StringBuilder();
        sb.Append(header).Append('\n');
        sb.Append("flowchart LR\n");
        if (currentNodes.Any(n => n.IsExternal)) sb.Append("  classDef external stroke-dasharray: 4 3\n");

        string? TopFolder(DependencyNode n)
        {
            if (n.IsExternal || n.IsNamespace) return null;
            if (n.Key.StartsWith("f:", StringComparison.Ordinal)) return n.Segments.Count >= 1 ? n.Segments[0] : null;
            return n.Segments.Count >= 2 ? n.Segments[0] : null;
        }

        string NodeLine(DependencyNode n) => $"{ids[n.Key]}[{Quoted(n.Label)}]" + (n.IsExternal ? ":::external" : string.Empty);

        foreach (var node in currentNodes.Where(n => !n.IsExternal && TopFolder(n) == null))
        {
            sb.Append("  ").Append(NodeLine(node)).Append('\n');
        }

        var groups = currentNodes.Where(n => TopFolder(n) != null)
            .GroupBy(n => TopFolder(n)!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        for (var g = 0; g < groups.Count; g++)
        {
            sb.Append("  subgraph ").Append(Id("g", g + 1)).Append('[').Append(Quoted(groups[g].Key)).Append("]\n");
            foreach (var node in groups[g]) sb.Append("    ").Append(NodeLine(node)).Append('\n');
            sb.Append("  end\n");
        }

        foreach (var node in currentNodes.Where(n => n.IsExternal))
        {
            sb.Append("  ").Append(NodeLine(node)).Append('\n');
        }

        var edges = currentEdges
            .Where(e => ids.ContainsKey(e.From) && ids.ContainsKey(e.To))
            .Distinct()
            .OrderBy(e => order[e.From]).ThenBy(e => order[e.To])
            .ToList();
        foreach (var (from, to) in edges)
        {
            sb.Append("  ").Append(ids[from]).Append(" --> ").Append(ids[to]).Append('\n');
        }

        return new CodebaseEmitResult(sb.ToString(), currentNodes.Count, edges.Count, warnings, false);
    }

    /// <summary>Maps files to their folder (at most <paramref name="fileCap"/> levels deep) and namespaces to their first <paramref name="namespaceCap"/> parts.</summary>
    private static (List<DependencyNode> Nodes, List<(string From, string To)> Edges) Collapse(
        DependencyModel model, Dictionary<string, DependencyNode> nodes, int fileCap, int namespaceCap)
    {
        var mapped = new Dictionary<string, DependencyNode>(StringComparer.Ordinal);
        DependencyNode Map(DependencyNode n)
        {
            if (n.IsExternal) return n;
            if (n.IsNamespace)
            {
                if (n.Segments.Count <= namespaceCap) return n;
                var ns = string.Join(".", n.Segments.Take(namespaceCap));
                return new DependencyNode("n:" + ns, ns, false, true, n.Segments.Take(namespaceCap).ToArray());
            }

            var segments = n.Segments.Take(System.Math.Min(fileCap, n.Segments.Count)).ToArray();
            var folder = string.Join("/", segments);
            return new DependencyNode("d:" + folder, folder.Length == 0 ? "./" : folder + "/", false, false, segments);
        }

        foreach (var node in model.Nodes)
        {
            var target = Map(node);
            mapped[node.Key] = target;
        }

        var resultNodes = mapped.Values.GroupBy(n => n.Key, StringComparer.Ordinal).Select(g => g.First()).ToList();
        var resultEdges = new List<(string, string)>();
        var seen = new HashSet<(string, string)>();
        foreach (var (from, to) in model.Edges)
        {
            if (!nodes.ContainsKey(from) || !nodes.ContainsKey(to)) continue;
            var a = mapped[from].Key;
            var b = mapped[to].Key;
            if (a == b || !seen.Add((a, b))) continue;
            resultEdges.Add((a, b));
        }

        return (resultNodes, resultEdges);
    }

    // ------------------------------------------------------------------ Folder architecture

    private sealed class FolderNode
    {
        public FolderNode(string name, string path, int depth)
        {
            Name = name;
            Path = path;
            Depth = depth;
        }

        public string Name { get; }
        public string Path { get; }
        public int Depth { get; }
        public SortedDictionary<string, FolderNode> Children { get; } = new(StringComparer.Ordinal);
        public List<string> Files { get; } = new();
        public bool Summarised { get; set; }

        /// <summary>Nodes drawn inside this folder (not counting the folder's own subgraph).</summary>
        public int VisibleCount()
        {
            if (Summarised) return SummaryCount;
            var count = Files.Count;
            foreach (var child in Children.Values) count += 1 + child.VisibleCount();
            return count;
        }

        public int SummaryCount => (Files.Count > 0 ? 1 : 0) + (Children.Count > 0 ? 1 : 0);
    }

    public static CodebaseEmitResult EmitFolder(string header, string folderName, IReadOnlyList<string> files, int maxNodes)
    {
        var warnings = new List<string>();
        if (files.Count == 0) return new CodebaseEmitResult(string.Empty, 0, 0, warnings, true);

        var root = new FolderNode(folderName, string.Empty, 0);
        var all = new List<FolderNode>();
        foreach (var file in files.OrderBy(f => f, StringComparer.Ordinal))
        {
            var parts = file.Split('/');
            var current = root;
            for (var i = 0; i < parts.Length - 1; i++)
            {
                if (!current.Children.TryGetValue(parts[i], out var child))
                {
                    child = new FolderNode(parts[i], current.Path.Length == 0 ? parts[i] : current.Path + "/" + parts[i], current.Depth + 1);
                    current.Children[parts[i]] = child;
                    all.Add(child);
                }

                current = child;
            }

            current.Files.Add(parts[^1]);
        }

        // Deepest folders are summarised first until the diagram fits (root node included).
        var total = 1 + root.VisibleCount();
        if (total > maxNodes)
        {
            var summarised = 0;
            foreach (var folder in all.OrderByDescending(f => f.Depth).ThenBy(f => f.Path, StringComparer.Ordinal))
            {
                if (total <= maxNodes) break;
                var gain = folder.VisibleCount() - folder.SummaryCount;
                if (gain <= 0) continue;
                folder.Summarised = true;
                summarised++;
                total -= gain;
            }

            if (total > maxNodes)
            {
                total -= root.VisibleCount() - root.SummaryCount;
                root.Summarised = true;
                summarised++;
            }

            warnings.Add($"Summarised {Plural(summarised, "folder")} to fit {N(maxNodes)} nodes");
        }

        var sb = new StringBuilder();
        sb.Append(header).Append('\n');
        sb.Append("flowchart TD\n");
        sb.Append("  root[").Append(Quoted(folderName)).Append("]\n");

        var fileCounter = 0;
        var folderCounter = 0;
        var rootEdges = new List<string>();
        var nodeCount = 1;

        void EmitContents(FolderNode folder, string indent, List<string>? edgeTargets)
        {
            if (folder.Summarised)
            {
                if (folder.Files.Count > 0)
                {
                    var id = Id("f", ++fileCounter);
                    sb.Append(indent).Append(id).Append('[').Append(Quoted("+ " + Plural(folder.Files.Count, "file"))).Append("]\n");
                    edgeTargets?.Add(id);
                    nodeCount++;
                }

                if (folder.Children.Count > 0)
                {
                    var id = Id("d", ++folderCounter);
                    sb.Append(indent).Append(id).Append('[').Append(Quoted("+ " + Plural(folder.Children.Count, "folder"))).Append("]\n");
                    edgeTargets?.Add(id);
                    nodeCount++;
                }

                return;
            }

            foreach (var file in folder.Files)
            {
                var id = Id("f", ++fileCounter);
                sb.Append(indent).Append(id).Append('[').Append(Quoted(file)).Append("]\n");
                edgeTargets?.Add(id);
                nodeCount++;
            }

            foreach (var child in folder.Children.Values)
            {
                var id = Id("d", ++folderCounter);
                sb.Append(indent).Append("subgraph ").Append(id).Append('[').Append(Quoted(child.Name + "/")).Append("]\n");
                sb.Append(indent).Append("  direction TB\n");
                edgeTargets?.Add(id);
                nodeCount++;
                EmitContents(child, indent + "  ", null);
                sb.Append(indent).Append("end\n");
            }
        }

        EmitContents(root, "  ", rootEdges);
        foreach (var target in rootEdges) sb.Append("  root --> ").Append(target).Append('\n');

        return new CodebaseEmitResult(sb.ToString(), nodeCount, rootEdges.Count, warnings, false);
    }

    // ------------------------------------------------------------------ Project dependencies (v2.0)

    /// <summary>
    /// <c>flowchart LR</c> of projects (<c>n1["Name&lt;br/&gt;net8.0"]</c>) with project references
    /// <c>n1 --&gt; n2</c>, solution folders as (nested) subgraphs <c>g1..</c> and, when
    /// <paramref name="includeExternal"/>, NuGet packages <c>x1..</c> joined with <c>-.-&gt;</c>.
    /// </summary>
    public static CodebaseEmitResult EmitProjects(string header, ProjectModel model, bool includeExternal, int maxNodes)
    {
        var warnings = new List<string>();
        if (model.Projects.Count == 0) return new CodebaseEmitResult(string.Empty, 0, 0, warnings, true);

        var projects = model.Projects
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .ToList();
        if (projects.Count > maxNodes)
        {
            var total = projects.Count;
            projects = TopByDegree(projects, p => p.Key, model.Edges, maxNodes);
            warnings.Add($"Showing {N(maxNodes)} of {N(total)} projects (most connected)");
        }

        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < projects.Count; i++)
        {
            ids[projects[i].Key] = Id("n", i + 1);
            order[projects[i].Key] = i;
        }

        string Label(ProjectNode p)
        {
            var frameworks = string.Join(", ", p.TargetFrameworks);
            return "\"" + EscapeLabel(p.Name) + (frameworks.Length > 0 ? "<br/>" + EscapeLabel(frameworks) : string.Empty) + "\"";
        }

        var sb = new StringBuilder();
        sb.Append(header).Append('\n');
        sb.Append("flowchart LR\n");

        foreach (var project in projects.Where(p => string.IsNullOrEmpty(p.FolderPath)))
        {
            sb.Append("  ").Append(ids[project.Key]).Append('[').Append(Label(project)).Append("]\n");
        }

        // Solution folders: a tree of path segments, emitted depth-first in ordinal order.
        var folderCounter = 0;
        var nested = projects.Where(p => !string.IsNullOrEmpty(p.FolderPath)).ToList();
        void EmitFolder(string prefix, string indent)
        {
            var childNames = nested
                .Select(p => p.FolderPath!)
                .Where(f => prefix.Length == 0 || f.StartsWith(prefix + "/", StringComparison.Ordinal))
                .Select(f => (prefix.Length == 0 ? f : f.Substring(prefix.Length + 1)).Split('/')[0])
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
            foreach (var name in childNames)
            {
                var path = prefix.Length == 0 ? name : prefix + "/" + name;
                sb.Append(indent).Append("subgraph ").Append(Id("g", ++folderCounter)).Append('[').Append(Quoted(name)).Append("]\n");
                foreach (var project in nested.Where(p => p.FolderPath == path))
                {
                    sb.Append(indent).Append("  ").Append(ids[project.Key]).Append('[').Append(Label(project)).Append("]\n");
                }

                EmitFolder(path, indent + "  ");
                sb.Append(indent).Append("end\n");
            }
        }

        EmitFolder(string.Empty, "  ");

        var packageEdges = new List<(string From, string Package)>();
        var packageIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var nodeCount = projects.Count;
        if (includeExternal)
        {
            var packages = projects.SelectMany(p => p.Packages.Select(r => r.Id))
                .GroupBy(id => id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderBy(x => x, StringComparer.Ordinal).First())
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ThenBy(id => id, StringComparer.Ordinal)
                .ToList();
            var budget = System.Math.Max(0, maxNodes - projects.Count);
            if (packages.Count > budget)
            {
                warnings.Add($"Showing {N(budget)} of {N(packages.Count)} packages");
                packages = packages.Take(budget).ToList();
            }

            for (var i = 0; i < packages.Count; i++)
            {
                packageIds[packages[i]] = Id("x", i + 1);
                sb.Append("  ").Append(Id("x", i + 1)).Append('[').Append(Quoted(packages[i])).Append("]\n");
            }

            nodeCount += packages.Count;
            foreach (var project in projects)
            {
                foreach (var id in project.Packages.Select(r => r.Id).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (packageIds.ContainsKey(id)) packageEdges.Add((project.Key, id));
                }
            }
        }

        var edges = model.Edges
            .Where(e => ids.ContainsKey(e.From) && ids.ContainsKey(e.To))
            .OrderBy(e => order[e.From]).ThenBy(e => order[e.To])
            .ToList();
        foreach (var (from, to) in edges)
        {
            sb.Append("  ").Append(ids[from]).Append(" --> ").Append(ids[to]).Append('\n');
        }

        foreach (var (from, package) in packageEdges.OrderBy(e => order[e.From]).ThenBy(e => int.Parse(packageIds[e.Package].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture)))
        {
            sb.Append("  ").Append(ids[from]).Append(" -.-> ").Append(packageIds[package]).Append('\n');
        }

        return new CodebaseEmitResult(sb.ToString(), nodeCount, edges.Count + packageEdges.Count, warnings, false);
    }
}
