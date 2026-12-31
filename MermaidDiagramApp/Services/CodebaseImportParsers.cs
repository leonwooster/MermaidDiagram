using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary><c>import a.b</c> (Level 0), <c>from ..pkg import x</c> (Level 2, Module "pkg", Names [x]).</summary>
internal sealed record PythonImport(string Module, int Level, IReadOnlyList<string> Names);

/// <summary>What one file imports (only the members for its language are filled).</summary>
internal sealed class FileImports
{
    /// <summary>C#: namespaces declared in the file (block or file-scoped).</summary>
    public List<string> Namespaces { get; } = new();
    /// <summary>C#: <c>using X.Y;</c>, <c>global using</c>, <c>using static</c> and alias targets.</summary>
    public List<string> Usings { get; } = new();
    /// <summary>JS/TS: literal module specifiers.</summary>
    public List<string> Specifiers { get; } = new();
    public List<PythonImport> PythonImports { get; } = new();
}

/// <summary>A dependency graph node: a file ("f:path"), a C# namespace ("n:Ns") or an external package ("x:name").</summary>
/// <param name="Segments">Folder segments (files) or namespace parts, used to collapse by folder.</param>
internal sealed record DependencyNode(string Key, string Label, bool IsExternal, bool IsNamespace, IReadOnlyList<string> Segments);

/// <summary>Import edges between scanned files / namespaces (plus externals when asked for).</summary>
internal sealed class DependencyModel
{
    public List<DependencyNode> Nodes { get; } = new();
    public List<(string From, string To)> Edges { get; } = new();
    public int InternalEdgeCount { get; set; }
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// Import extraction (C# usings, ES/CommonJS imports, Python imports) on blanked text, and
/// resolution against the scanned files. Only literal specifiers count; tsconfig paths are not resolved.
/// </summary>
internal static class CodebaseImportParsers
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    public const string PathAliasWarning = "tsconfig \"paths\" aliases are not resolved; those imports are treated as external packages.";

    private static readonly string[] ScriptExtensions = { ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs" };

    private static readonly Regex CSharpNamespaceRegex = new(@"(?<![\w.])namespace\s+(?<name>[A-Za-z_][\w.]*)\s*[{;]", Options);
    private static readonly Regex CSharpUsingRegex = new(@"(?m)^[ \t]*(?:global\s+)?using\s+(?<static>static\s+)?(?:(?<alias>[A-Za-z_]\w*)\s*=\s*)?(?<name>[A-Za-z_][\w.]*)\s*;", Options);

    private static readonly Regex JsFromRegex = new(@"(?<![\w$.])(?:import|export)\s+(?:type\s+)?[\w*${},\s]+?\s+from\s*(?<q>['""])", Options);
    private static readonly Regex JsSideEffectRegex = new(@"(?<![\w$.])import\s*(?<q>['""])", Options);
    private static readonly Regex JsCallRegex = new(@"(?<![\w$.])(?:require|import)\s*\(\s*(?<q>['""])", Options);

    private static readonly Regex PythonImportRegex = new(@"^import\s+(?<list>.+)$", Options);
    private static readonly Regex PythonFromRegex = new(@"^from\s+(?<dots>\.*)\s*(?<module>[A-Za-z_][\w.]*)?\s+import\s+(?<names>.+)$", Options);

    // ------------------------------------------------------------------ Parsing

    public static FileImports ParseCSharp(string text)
    {
        var blanked = CodebaseLexers.BlankCSharp(text ?? string.Empty);
        var imports = new FileImports();
        foreach (Match m in CSharpNamespaceRegex.Matches(blanked))
        {
            var name = m.Groups["name"].Value;
            if (!imports.Namespaces.Contains(name)) imports.Namespaces.Add(name);
        }

        foreach (Match m in CSharpUsingRegex.Matches(blanked))
        {
            var name = m.Groups["name"].Value;
            if (!imports.Usings.Contains(name)) imports.Usings.Add(name);
        }

        return imports;
    }

    public static FileImports ParseJavaScript(string text)
    {
        text ??= string.Empty;
        var blanked = CodebaseLexers.BlankJavaScript(text);
        var found = new List<(int Index, string Specifier)>();
        foreach (var regex in new[] { JsFromRegex, JsSideEffectRegex, JsCallRegex })
        {
            foreach (Match m in regex.Matches(blanked))
            {
                var quote = m.Groups["q"];
                var close = blanked.IndexOf(quote.Value[0], quote.Index + 1);
                if (close < 0) continue;
                var newline = blanked.IndexOf('\n', quote.Index + 1);
                if (newline >= 0 && newline < close) continue;
                if (regex == JsCallRegex && !Regex.IsMatch(blanked.Substring(close + 1), @"^\s*\)")) continue; // Literal only.
                var specifier = text.Substring(quote.Index + 1, close - quote.Index - 1).Trim();
                if (specifier.Length > 0) found.Add((quote.Index, specifier));
            }
        }

        var imports = new FileImports();
        foreach (var (_, specifier) in found.OrderBy(f => f.Index))
        {
            if (!imports.Specifiers.Contains(specifier)) imports.Specifiers.Add(specifier);
        }

        return imports;
    }

    public static FileImports ParsePython(string text)
    {
        var blanked = CodebaseLexers.BlankPython(text ?? string.Empty);
        var imports = new FileImports();
        foreach (var line in LogicalLines(blanked))
        {
            var from = PythonFromRegex.Match(line);
            if (from.Success)
            {
                var names = from.Groups["names"].Value.Replace("(", " ").Replace(")", " ")
                    .Split(',')
                    .Select(n => Regex.Match(n.Trim(), @"^[A-Za-z_]\w*").Value)
                    .Where(n => n.Length > 0)
                    .ToList();
                var module = from.Groups["module"].Success ? from.Groups["module"].Value : string.Empty;
                var level = from.Groups["dots"].Value.Length;
                if (module.Length == 0 && level == 0) continue;
                imports.PythonImports.Add(new PythonImport(module, level, names));
                continue;
            }

            var import = PythonImportRegex.Match(line);
            if (!import.Success) continue;
            foreach (var part in import.Groups["list"].Value.Split(','))
            {
                var module = Regex.Match(part.Trim(), @"^[A-Za-z_][\w.]*").Value;
                if (module.Length > 0) imports.PythonImports.Add(new PythonImport(module, 0, Array.Empty<string>()));
            }
        }

        return imports;
    }

    private static IEnumerable<string> LogicalLines(string blanked)
    {
        var lines = blanked.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            var sb = new StringBuilder(line);
            var depth = line.Count(c => c == '(') - line.Count(c => c == ')');
            while ((depth > 0 || sb.ToString().EndsWith("\\", StringComparison.Ordinal)) && i + 1 < lines.Length)
            {
                i++;
                if (sb[sb.Length - 1] == '\\') sb.Length--;
                sb.Append(' ').Append(lines[i].Trim());
                depth += lines[i].Count(c => c == '(') - lines[i].Count(c => c == ')');
            }

            yield return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ Resolution

    /// <summary>"./a" from "src/b.ts" → "src/a.ts" (or .tsx/.js/…/index.*); null when not in <paramref name="files"/>.</summary>
    public static string? ResolveJavaScript(string fromFile, string specifier, ISet<string> files)
    {
        if (!IsRelativeSpecifier(specifier)) return null;
        var combined = CombineRelative(DirectoryOf(fromFile), specifier);
        if (combined == null) return null;

        var candidates = new List<string> { combined };
        candidates.AddRange(ScriptExtensions.Select(ext => combined + ext));
        // TS ESM style: import './a.js' resolves to a.ts.
        var swaps = new[] { (".js", ".ts"), (".jsx", ".tsx"), (".mjs", ".mts"), (".cjs", ".cts"), (".js", ".tsx") };
        foreach (var (from, to) in swaps)
        {
            if (combined.EndsWith(from, StringComparison.OrdinalIgnoreCase)) candidates.Add(combined.Substring(0, combined.Length - from.Length) + to);
        }

        candidates.AddRange(ScriptExtensions.Select(ext => (combined.Length == 0 ? "index" : combined + "/index") + ext));
        return candidates.FirstOrDefault(c => files.Contains(c) && CodebaseSourceFile.Classify(c) == CodebaseSourceKind.JavaScript);
    }

    public static bool IsRelativeSpecifier(string specifier) =>
        specifier == "." || specifier == ".." || specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal);

    /// <summary>"react" → "react", "@scope/pkg/sub" → "@scope/pkg", "node:fs" → "node:fs"; null for paths.</summary>
    public static string? PackageName(string specifier)
    {
        if (specifier.Length == 0 || IsRelativeSpecifier(specifier) || specifier.StartsWith("/", StringComparison.Ordinal)) return null;
        var parts = specifier.Split('/');
        if (specifier.StartsWith("@", StringComparison.Ordinal)) return parts.Length >= 2 ? parts[0] + "/" + parts[1] : null;
        return parts[0];
    }

    /// <summary>Module name → file for every .py file, by package roots (folders with __init__.py) and from the scan root.</summary>
    public static Dictionary<string, string> BuildPythonModuleIndex(IEnumerable<string> files)
    {
        var pyFiles = files.Where(f => f.EndsWith(".py", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal).ToList();
        var fileSet = new HashSet<string>(pyFiles, StringComparer.Ordinal);
        var index = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in pyFiles)
        {
            var withoutExtension = file.Substring(0, file.Length - 3);
            var segments = withoutExtension.Split('/').ToList();
            var isInit = segments[^1] == "__init__";
            if (isInit) segments.RemoveAt(segments.Count - 1);
            if (segments.Count == 0) continue;

            // From the scan root: "src/pkg/mod".
            var rootName = string.Join(".", segments);
            index.TryAdd(rootName, file);

            // From the first folder that is not a package: "pkg.mod".
            var start = segments.Count - 1;
            while (start > 0 && fileSet.Contains(string.Join("/", segments.Take(start)) + "/__init__.py")) start--;
            var packageName = string.Join(".", segments.Skip(start));
            index.TryAdd(packageName, file);
        }

        return index;
    }

    /// <summary>Files a Python import refers to (one per imported name when those are modules).</summary>
    public static IEnumerable<string> ResolvePython(string fromFile, PythonImport import, IReadOnlyDictionary<string, string> moduleIndex, ISet<string> files)
    {
        if (import.Level > 0)
        {
            var directory = DirectoryOf(fromFile);
            for (var i = 1; i < import.Level && directory != null; i++) directory = ParentOf(directory);
            if (directory == null) yield break;

            var basePath = import.Module.Length == 0 ? directory : Join(directory, import.Module.Replace('.', '/'));
            var resolvedAny = false;
            foreach (var name in import.Names)
            {
                var asModule = FindPythonFile(Join(basePath, name), files);
                if (asModule != null)
                {
                    resolvedAny = true;
                    yield return asModule;
                }
            }

            if (!resolvedAny)
            {
                var module = import.Module.Length == 0 ? FindPackageInit(basePath, files) : FindPythonFile(basePath, files);
                if (module != null) yield return module;
            }

            yield break;
        }

        var found = false;
        foreach (var name in import.Names)
        {
            if (moduleIndex.TryGetValue(import.Module + "." + name, out var submodule))
            {
                found = true;
                yield return submodule;
            }
        }

        if (found) yield break;
        if (moduleIndex.TryGetValue(import.Module, out var file)) yield return file;
    }

    private static string? FindPythonFile(string path, ISet<string> files)
    {
        if (files.Contains(path + ".py")) return path + ".py";
        return FindPackageInit(path, files);
    }

    private static string? FindPackageInit(string path, ISet<string> files)
    {
        var init = path.Length == 0 ? "__init__.py" : path + "/__init__.py";
        return files.Contains(init) ? init : null;
    }

    /// <summary>Builds the graph from every parsed source (in path order).</summary>
    public static DependencyModel BuildDependencyModel(IEnumerable<CodebaseSourceFile> sources, IReadOnlyCollection<string> files, bool includeExternal)
    {
        var list = sources.ToList();
        var fileSet = new HashSet<string>(files, StringComparer.Ordinal);
        var model = new DependencyModel();
        var nodes = new Dictionary<string, DependencyNode>(StringComparer.Ordinal);
        var edges = new HashSet<(string, string)>();
        var internalEdges = 0;

        void AddEdge(DependencyNode from, DependencyNode to)
        {
            if (from.Key == to.Key) return;
            if (!edges.Add((from.Key, to.Key))) return;
            nodes.TryAdd(from.Key, from);
            nodes.TryAdd(to.Key, to);
            if (!from.IsExternal && !to.IsExternal) internalEdges++;
        }

        // C#: namespace → namespace.
        var internalNamespaces = new HashSet<string>(list.Where(s => s.Kind == CodebaseSourceKind.CSharp && s.Imports != null).SelectMany(s => s.Imports!.Namespaces), StringComparer.Ordinal);
        foreach (var source in list.Where(s => s.Kind == CodebaseSourceKind.CSharp && s.Imports != null))
        {
            foreach (var ns in source.Imports!.Namespaces)
            {
                var from = NamespaceNode(ns);
                foreach (var target in source.Imports.Usings)
                {
                    var resolved = ResolveNamespace(target, internalNamespaces);
                    if (resolved != null) AddEdge(from, NamespaceNode(resolved));
                    else if (includeExternal) AddEdge(from, ExternalNode(target));
                }
            }
        }

        // JS/TS: file → file.
        var sawUnresolvedAlias = false;
        foreach (var source in list.Where(s => s.Kind == CodebaseSourceKind.JavaScript && s.Imports != null))
        {
            var from = FileNode(source.RelativePath);
            foreach (var specifier in source.Imports!.Specifiers)
            {
                var resolved = ResolveJavaScript(source.RelativePath, specifier, fileSet);
                if (resolved != null)
                {
                    AddEdge(from, FileNode(resolved));
                    continue;
                }

                var package = PackageName(specifier);
                if (package == null) continue;
                if (package.StartsWith("@/", StringComparison.Ordinal) || package == "@" || package.StartsWith("~", StringComparison.Ordinal) || package.StartsWith("#", StringComparison.Ordinal)) sawUnresolvedAlias = true;
                if (includeExternal) AddEdge(from, ExternalNode(package));
            }
        }

        if (list.Any(s => s.DeclaresPathAliases) || sawUnresolvedAlias) model.Warnings.Add(PathAliasWarning);

        // Python: file → file.
        var pythonSources = list.Where(s => s.Kind == CodebaseSourceKind.Python && s.Imports != null).ToList();
        if (pythonSources.Count > 0)
        {
            var moduleIndex = BuildPythonModuleIndex(files);
            foreach (var source in pythonSources)
            {
                var from = FileNode(source.RelativePath);
                foreach (var import in source.Imports!.PythonImports)
                {
                    var targets = ResolvePython(source.RelativePath, import, moduleIndex, fileSet).ToList();
                    foreach (var target in targets) AddEdge(from, FileNode(target));
                    if (targets.Count == 0 && import.Level == 0 && includeExternal)
                    {
                        AddEdge(from, ExternalNode(import.Module.Split('.')[0]));
                    }
                }
            }
        }

        model.Nodes.AddRange(nodes.Values.OrderBy(n => n.IsExternal).ThenBy(n => n.Label, StringComparer.Ordinal).ThenBy(n => n.Key, StringComparer.Ordinal));
        model.Edges.AddRange(edges.OrderBy(e => e.Item1, StringComparer.Ordinal).ThenBy(e => e.Item2, StringComparer.Ordinal));
        model.InternalEdgeCount = internalEdges;
        return model;
    }

    /// <summary>Exact internal namespace, or for <c>using static A.B.Type</c> / aliases the longest internal prefix.</summary>
    private static string? ResolveNamespace(string target, HashSet<string> internalNamespaces)
    {
        if (internalNamespaces.Contains(target)) return target;
        var candidate = target;
        while (candidate.Contains('.'))
        {
            candidate = candidate.Substring(0, candidate.LastIndexOf('.'));
            if (internalNamespaces.Contains(candidate)) return candidate;
        }

        return null;
    }

    internal static DependencyNode FileNode(string relativePath)
    {
        var dot = relativePath.LastIndexOf('.');
        var slash = relativePath.LastIndexOf('/');
        var label = dot > slash + 1 ? relativePath.Substring(0, dot) : relativePath;
        var segments = slash < 0 ? Array.Empty<string>() : relativePath.Substring(0, slash).Split('/');
        return new DependencyNode("f:" + relativePath, label, false, false, segments);
    }

    private static DependencyNode NamespaceNode(string ns) => new("n:" + ns, ns, false, true, ns.Split('.'));

    private static DependencyNode ExternalNode(string name) => new("x:" + name, name, true, false, Array.Empty<string>());

    private static string DirectoryOf(string relativePath)
    {
        var slash = relativePath.LastIndexOf('/');
        return slash < 0 ? string.Empty : relativePath.Substring(0, slash);
    }

    private static string? ParentOf(string directory)
    {
        if (directory.Length == 0) return null;
        var slash = directory.LastIndexOf('/');
        return slash < 0 ? string.Empty : directory.Substring(0, slash);
    }

    private static string Join(string directory, string relative) => directory.Length == 0 ? relative : directory + "/" + relative;

    /// <summary>Applies "./" and "../" segments; null when the path would leave the scanned root.</summary>
    private static string? CombineRelative(string directory, string specifier)
    {
        var parts = directory.Length == 0 ? new List<string>() : directory.Split('/').ToList();
        foreach (var segment in specifier.Split('/'))
        {
            if (segment.Length == 0 || segment == ".") continue;
            if (segment == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
                continue;
            }

            parts.Add(segment);
        }

        return string.Join("/", parts);
    }
}
