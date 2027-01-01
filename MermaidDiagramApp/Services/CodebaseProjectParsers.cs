using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace MermaidDiagramApp.Services;

/// <summary>A project line of a <c>.sln</c> (or a <c>&lt;Project&gt;</c> of a <c>.slnx</c>).</summary>
/// <param name="Name">Display name (the <c>.slnx</c> file name without extension).</param>
/// <param name="RelativePath">As written, relative to the solution's folder, with '/' separators.</param>
/// <param name="TypeGuid">Project type GUID without braces (upper case); empty when the format has none.</param>
/// <param name="ProjectGuid">Project GUID without braces (upper case); empty when the format has none.</param>
public sealed record SlnProject(string Name, string RelativePath, string TypeGuid, string ProjectGuid);

/// <summary>A solution project resolved against the scanned root.</summary>
/// <param name="RootRelativePath">Root-relative project path with '/' separators.</param>
/// <param name="FolderPath">Solution-folder path ("src/libs"), or null when the project is not nested.</param>
public sealed record SolutionProjectEntry(string Name, string RootRelativePath, string? FolderPath);

/// <summary>What <see cref="CodebaseProjectParsers.ParseSolutionFile"/> found; paths that escape the root are dropped with a warning.</summary>
public sealed record SolutionInfo(IReadOnlyList<SolutionProjectEntry> Projects)
{
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>A <c>&lt;PackageReference Include="Id" Version="1.0" /&gt;</c>.</summary>
public sealed record CsPackageReference(string Id, string? Version);

/// <summary>What <see cref="CodebaseProjectParsers.ParseCsProject"/> read from a project file.</summary>
/// <param name="Name"><c>AssemblyName</c> when set, else the file name without extension.</param>
/// <param name="TargetFrameworks"><c>TargetFramework</c> or the <c>;</c>-separated <c>TargetFrameworks</c>, in order.</param>
/// <param name="ProjectReferences">Root-relative, '/'-separated, distinct (case-insensitive), in document order.</param>
public sealed record CsProjectInfo(string Name, IReadOnlyList<string> TargetFrameworks, string? OutputType,
                                   IReadOnlyList<string> ProjectReferences, IReadOnlyList<CsPackageReference> PackageReferences)
{
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>A project drawn by <see cref="CodebaseMermaidEmitter.EmitProjects"/>.</summary>
internal sealed class ProjectNode
{
    public string Key { get; init; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<string> TargetFrameworks { get; } = new();
    public string? OutputType { get; set; }
    public string? FolderPath { get; set; }
    public List<CsPackageReference> Packages { get; } = new();
    public bool Parsed { get; set; }
}

/// <summary>The project graph: nodes keyed by root-relative path (case-insensitive), edges referencing → referenced.</summary>
internal sealed class ProjectModel
{
    public List<ProjectNode> Projects { get; } = new();
    public List<(string From, string To)> Edges { get; } = new();
    public List<string> Warnings { get; } = new();
    /// <summary><c>.sln</c>/<c>.slnx</c>/<c>.csproj</c> files that were parsed.</summary>
    public int FileCount { get; set; }
    public List<string> Cycles { get; } = new();
}

/// <summary>
/// v2.0 project-graph parsers: <c>.sln</c> (line regex), <c>.slnx</c> and <c>.csproj</c> (hardened
/// <see cref="XmlReader"/>: DTDs prohibited, no resolver, 2 M characters). Never throw on malformed
/// input; problems come back as warnings.
/// </summary>
public static class CodebaseProjectParsers
{
    /// <summary>Solution folders ("virtual" projects) have this type GUID and are not projects.</summary>
    public const string SolutionFolderTypeGuid = "2150E333-8FDC-42A3-9474-1A3956D46DE8";

    public const int MaxDocumentCharacters = 2_000_000;
    public const int MaxProjectsPerSolution = 2000;
    public const int MaxReferencesPerProject = 500;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly Regex SlnProjectLine = new(
        @"^Project\(""\{(?<t>[0-9A-Fa-f-]{36})\}""\)\s*=\s*""(?<n>[^""]+)"",\s*""(?<p>[^""]+)"",\s*""\{(?<g>[0-9A-Fa-f-]{36})\}""",
        RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly Regex SlnNestedLine = new(
        @"^\s*\{(?<c>[0-9A-Fa-f-]{36})\}\s*=\s*\{(?<p>[0-9A-Fa-f-]{36})\}\s*$",
        RegexOptions.CultureInvariant, RegexTimeout);

    private static readonly string[] ProjectExtensions = { ".csproj", ".fsproj", ".vbproj" };

    // ------------------------------------------------------------------ .sln / .slnx

    /// <summary>Projects of a <c>.sln</c> (or <c>.slnx</c> XML), solution folders skipped, in file order.</summary>
    public static IReadOnlyList<SlnProject> ParseSolution(string text) => ParseSolutionCore(text, out _, out _, new List<string>());

    /// <summary>
    /// Projects of the solution at <paramref name="solutionRelativePath"/> (root-relative), resolved to
    /// root-relative paths with their solution-folder path. Paths that leave the root are dropped with a warning.
    /// </summary>
    public static SolutionInfo ParseSolutionFile(string text, string solutionRelativePath)
    {
        var warnings = new List<string>();
        var projects = ParseSolutionCore(text, out var folderOf, out _, warnings);
        var baseDir = DirectoryOf(NormalizeSlashes(solutionRelativePath ?? string.Empty));
        var result = new List<SolutionProjectEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            var resolved = ResolveUnderRoot(baseDir, project.RelativePath);
            if (resolved == null)
            {
                warnings.Add($"Project '{Truncate(project.RelativePath)}' is outside the scanned folder and was skipped.");
                continue;
            }

            if (!seen.Add(resolved)) continue;
            folderOf.TryGetValue(project.ProjectGuid.Length > 0 ? project.ProjectGuid : "path:" + project.RelativePath, out var folder);
            result.Add(new SolutionProjectEntry(project.Name, resolved, folder));
        }

        return new SolutionInfo(result) { Warnings = warnings };
    }

    private static List<SlnProject> ParseSolutionCore(string? text, out Dictionary<string, string> folderOf, out bool isXml, List<string> warnings)
    {
        folderOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        isXml = false;
        var projects = new List<SlnProject>();
        if (string.IsNullOrEmpty(text)) return projects;
        if (text.Length > MaxDocumentCharacters)
        {
            warnings.Add("The solution file is larger than 2,000,000 characters and was skipped.");
            return projects;
        }

        var trimmed = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith("<", StringComparison.Ordinal))
        {
            isXml = true;
            return ParseSlnx(text, folderOf, warnings);
        }

        var folderNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var inNested = false;
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            try
            {
                if (line.StartsWith("GlobalSection(NestedProjects)", StringComparison.OrdinalIgnoreCase)) { inNested = true; continue; }
                if (inNested && line.StartsWith("EndGlobalSection", StringComparison.OrdinalIgnoreCase)) { inNested = false; continue; }
                if (inNested)
                {
                    var nested = SlnNestedLine.Match(line);
                    if (nested.Success) parents[nested.Groups["c"].Value.ToUpperInvariant()] = nested.Groups["p"].Value.ToUpperInvariant();
                    continue;
                }

                if (!line.StartsWith("Project(", StringComparison.Ordinal)) continue;
                var m = SlnProjectLine.Match(line);
                if (!m.Success) continue;
                var type = m.Groups["t"].Value.ToUpperInvariant();
                var guid = m.Groups["g"].Value.ToUpperInvariant();
                var name = m.Groups["n"].Value.Trim();
                if (type == SolutionFolderTypeGuid)
                {
                    folderNames[guid] = name;
                    continue;
                }

                if (projects.Count >= MaxProjectsPerSolution)
                {
                    warnings.Add($"Only the first {MaxProjectsPerSolution.ToString("N0", CultureInfo.InvariantCulture)} solution projects are read.");
                    break;
                }

                projects.Add(new SlnProject(name, NormalizeSlashes(m.Groups["p"].Value.Trim()), type, guid));
            }
            catch (RegexMatchTimeoutException)
            {
                warnings.Add("A solution line took too long to read and was skipped.");
            }
        }

        foreach (var project in projects)
        {
            var chain = new List<string>();
            var current = project.ProjectGuid;
            var guard = 0;
            while (parents.TryGetValue(current, out var parent) && guard++ < 32)
            {
                if (!folderNames.TryGetValue(parent, out var folderName)) break;
                chain.Insert(0, SanitizeFolder(folderName));
                current = parent;
            }

            if (chain.Count > 0) folderOf[project.ProjectGuid] = string.Join("/", chain);
        }

        return projects;
    }

    private static List<SlnProject> ParseSlnx(string text, Dictionary<string, string> folderOf, List<string> warnings)
    {
        var projects = new List<SlnProject>();
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), CreateReaderSettings());
            var folderStack = new Stack<(int Depth, string Path)>();
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                while (folderStack.Count > 0 && folderStack.Peek().Depth >= reader.Depth) folderStack.Pop();
                if (reader.LocalName.Equals("Folder", StringComparison.OrdinalIgnoreCase))
                {
                    var name = (reader.GetAttribute("Name") ?? string.Empty).Replace('\\', '/').Trim('/');
                    var path = string.Join("/", name.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(SanitizeFolder));
                    if (!reader.IsEmptyElement) folderStack.Push((reader.Depth, path));
                    continue;
                }

                if (!reader.LocalName.Equals("Project", StringComparison.OrdinalIgnoreCase)) continue;
                var projectPath = reader.GetAttribute("Path");
                if (string.IsNullOrWhiteSpace(projectPath)) continue;
                if (projects.Count >= MaxProjectsPerSolution)
                {
                    warnings.Add($"Only the first {MaxProjectsPerSolution.ToString("N0", CultureInfo.InvariantCulture)} solution projects are read.");
                    break;
                }

                var normalized = NormalizeSlashes(projectPath.Trim());
                var guid = (reader.GetAttribute("Id") ?? string.Empty).Trim('{', '}', ' ').ToUpperInvariant();
                var type = (reader.GetAttribute("Type") ?? string.Empty).Trim('{', '}', ' ').ToUpperInvariant();
                var fileName = normalized.Substring(normalized.LastIndexOf('/') + 1);
                var projectName = Path.GetFileNameWithoutExtension(fileName);
                projects.Add(new SlnProject(projectName.Length == 0 ? fileName : projectName, normalized, type, guid));
                var folder = folderStack.Count > 0 ? folderStack.Peek().Path : string.Empty;
                if (folder.Length > 0) folderOf[guid.Length > 0 ? guid : "path:" + normalized] = folder;
            }
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
        {
            warnings.Add("The .slnx file isn't valid XML (DTDs are not allowed): " + Truncate(ex.Message));
        }

        return projects;
    }

    // ------------------------------------------------------------------ .csproj

    /// <summary>
    /// Reads a project file at <paramref name="relPath"/> (root-relative). Project references are
    /// resolved relative to the project's folder; any that leave the root (or use MSBuild
    /// properties) are dropped with a warning. DTDs (and so external entities) are refused.
    /// </summary>
    public static CsProjectInfo ParseCsProject(string xml, string relPath)
    {
        var path = NormalizeSlashes(relPath ?? string.Empty);
        var fileName = path.Substring(path.LastIndexOf('/') + 1);
        var defaultName = Path.GetFileNameWithoutExtension(fileName);
        if (defaultName.Length == 0) defaultName = fileName.Length == 0 ? "Project" : fileName;
        var baseDir = DirectoryOf(path);
        var warnings = new List<string>();
        var frameworks = new List<string>();
        var references = new List<string>();
        var referenceSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = new List<CsPackageReference>();
        var packageSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? assemblyName = null;
        string? outputType = null;

        if (string.IsNullOrWhiteSpace(xml))
        {
            warnings.Add("The project file is empty.");
            return new CsProjectInfo(defaultName, frameworks, null, references, packages) { Warnings = warnings };
        }

        if (xml.Length > MaxDocumentCharacters)
        {
            warnings.Add("The project file is larger than 2,000,000 characters and was skipped.");
            return new CsProjectInfo(defaultName, frameworks, null, references, packages) { Warnings = warnings };
        }

        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), CreateReaderSettings());
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                var name = reader.LocalName;
                switch (name)
                {
                    case "TargetFramework":
                    case "TargetFrameworks":
                        if (frameworks.Count == 0 || name == "TargetFrameworks")
                        {
                            var value = ReadElementText(reader);
                            if (value != null && !value.Contains("$(", StringComparison.Ordinal))
                            {
                                frameworks.Clear();
                                foreach (var tfm in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                                {
                                    if (!frameworks.Contains(tfm, StringComparer.OrdinalIgnoreCase)) frameworks.Add(tfm);
                                }
                            }
                        }
                        break;
                    case "OutputType":
                        var output = ReadElementText(reader);
                        if (!string.IsNullOrWhiteSpace(output) && !output.Contains("$(", StringComparison.Ordinal)) outputType = output.Trim();
                        break;
                    case "AssemblyName":
                        var assembly = ReadElementText(reader);
                        if (!string.IsNullOrWhiteSpace(assembly) && !assembly.Contains("$(", StringComparison.Ordinal)) assemblyName = assembly.Trim();
                        break;
                    case "ProjectReference":
                        var include = reader.GetAttribute("Include");
                        if (string.IsNullOrWhiteSpace(include)) break;
                        foreach (var item in include.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (item.Contains("$(", StringComparison.Ordinal) || item.Contains('*'))
                            {
                                warnings.Add($"Project reference '{Truncate(item)}' uses MSBuild properties or wildcards and was skipped.");
                                continue;
                            }

                            var resolved = ResolveUnderRoot(baseDir, item);
                            if (resolved == null)
                            {
                                warnings.Add($"Project reference '{Truncate(item)}' is outside the scanned folder and was skipped.");
                                continue;
                            }

                            if (references.Count >= MaxReferencesPerProject)
                            {
                                warnings.Add($"Only the first {MaxReferencesPerProject} project references are read.");
                                break;
                            }

                            if (referenceSet.Add(resolved)) references.Add(resolved);
                        }
                        break;
                    case "PackageReference":
                        var id = reader.GetAttribute("Include");
                        if (string.IsNullOrWhiteSpace(id) || id.Contains("$(", StringComparison.Ordinal)) break;
                        var version = reader.GetAttribute("Version");
                        if (version == null && !reader.IsEmptyElement) version = ReadChildVersion(reader);
                        if (packages.Count < MaxReferencesPerProject && packageSet.Add(id.Trim()))
                        {
                            packages.Add(new CsPackageReference(id.Trim(), string.IsNullOrWhiteSpace(version) ? null : version.Trim()));
                        }
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
        {
            warnings.Add("The project file isn't valid XML (DTDs are not allowed): " + Truncate(ex.Message));
        }

        return new CsProjectInfo(assemblyName ?? defaultName, frameworks, outputType, references, packages) { Warnings = warnings };
    }

    /// <summary>
    /// The hardened settings shared by the .csproj and .slnx readers: DtdProcessing = DtdProcessing.Prohibit,
    /// XmlResolver = null, MaxCharactersInDocument = 2_000_000, no entity expansion beyond the document.
    /// </summary>
    internal static XmlReaderSettings CreateReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 2_000_000,
        MaxCharactersFromEntities = 1024,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
        CloseInput = true
    };

    private static string? ReadElementText(XmlReader reader)
    {
        if (reader.IsEmptyElement) return null;
        var depth = reader.Depth;
        var text = new System.Text.StringBuilder();
        while (reader.Read())
        {
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA) text.Append(reader.Value);
            else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) break;
            else if (reader.NodeType == XmlNodeType.Element) return null; // not a simple property
        }

        var value = text.ToString().Trim();
        return value.Length == 0 ? null : value;
    }

    private static string? ReadChildVersion(XmlReader reader)
    {
        var depth = reader.Depth;
        string? version = null;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) break;
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Version") version = ReadElementText(reader);
        }

        return version;
    }

    // ------------------------------------------------------------------ project model

    /// <summary>
    /// Builds the project graph from the scanned <c>.sln</c>/<c>.slnx</c>/<c>.csproj</c> files
    /// (root-relative paths). Project files are read first (in path order), then solutions add
    /// missing projects and solution-folder paths (first solution wins). Cycles are warned about.
    /// </summary>
    internal static ProjectModel BuildProjectModel(IEnumerable<(string RelativePath, string Text)> files)
    {
        var model = new ProjectModel();
        var byKey = new Dictionary<string, ProjectNode>(StringComparer.OrdinalIgnoreCase);
        var edges = new HashSet<(string, string)>();
        var ordered = files.Where(f => f.RelativePath != null && f.Text != null)
            .GroupBy(f => f.RelativePath, StringComparer.Ordinal).Select(g => g.First())
            .OrderBy(f => f.RelativePath, StringComparer.Ordinal).ToList();

        ProjectNode Ensure(string key, string? name)
        {
            if (byKey.TryGetValue(key, out var existing)) return existing;
            var fileName = key.Substring(key.LastIndexOf('/') + 1);
            var fallback = Path.GetFileNameWithoutExtension(fileName);
            var node = new ProjectNode { Key = key, Name = string.IsNullOrWhiteSpace(name) ? (fallback.Length == 0 ? fileName : fallback) : name.Trim() };
            byKey[key] = node;
            model.Projects.Add(node);
            return node;
        }

        foreach (var (path, text) in ordered.Where(f => IsProjectFile(f.RelativePath)))
        {
            model.FileCount++;
            var info = ParseCsProject(text, path);
            foreach (var warning in info.Warnings) model.Warnings.Add($"{path}: {warning}");
            var node = Ensure(path, null);
            node.Name = info.Name;
            node.Parsed = true;
            node.OutputType = info.OutputType;
            node.TargetFrameworks.Clear();
            node.TargetFrameworks.AddRange(info.TargetFrameworks);
            node.Packages.Clear();
            node.Packages.AddRange(info.PackageReferences);
            foreach (var reference in info.ProjectReferences)
            {
                var target = Ensure(reference, null);
                if (!string.Equals(target.Key, node.Key, StringComparison.OrdinalIgnoreCase)) edges.Add((node.Key, target.Key));
            }
        }

        foreach (var (path, text) in ordered.Where(f => IsSolutionFile(f.RelativePath)))
        {
            model.FileCount++;
            var solution = ParseSolutionFile(text, path);
            foreach (var warning in solution.Warnings) model.Warnings.Add($"{path}: {warning}");
            foreach (var entry in solution.Projects)
            {
                if (!IsProjectFile(entry.RootRelativePath)) continue;
                var known = byKey.ContainsKey(entry.RootRelativePath);
                var node = Ensure(entry.RootRelativePath, entry.Name);
                if (!known && !node.Parsed) node.Name = entry.Name;
                node.FolderPath ??= string.IsNullOrEmpty(entry.FolderPath) ? null : entry.FolderPath;
            }
        }

        model.Edges.AddRange(edges.OrderBy(e => e.Item1, StringComparer.Ordinal).ThenBy(e => e.Item2, StringComparer.Ordinal));
        foreach (var cycle in FindCycles(model))
        {
            model.Cycles.Add(cycle);
            model.Warnings.Add("Project reference cycle: " + cycle);
        }

        return model;
    }

    /// <summary>Up to 5 distinct cycles ("A → B → A"), found by a depth-first walk in project-name order.</summary>
    private static List<string> FindCycles(ProjectModel model)
    {
        var cycles = new List<string>();
        var names = model.Projects.ToDictionary(p => p.Key, p => p.Name, StringComparer.OrdinalIgnoreCase);
        var adjacency = model.Projects.ToDictionary(p => p.Key, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in model.Edges) adjacency[from].Add(to);
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 0 new, 1 on stack, 2 done
        var stack = new List<string>();
        var seenCycles = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string key)
        {
            if (cycles.Count >= 5) return;
            state[key] = 1;
            stack.Add(key);
            foreach (var next in adjacency[key])
            {
                state.TryGetValue(next, out var s);
                if (s == 1)
                {
                    var start = stack.FindIndex(k => string.Equals(k, next, StringComparison.OrdinalIgnoreCase));
                    var members = stack.Skip(start).ToList();
                    var signature = string.Join("|", members.OrderBy(m => m, StringComparer.OrdinalIgnoreCase));
                    if (seenCycles.Add(signature) && cycles.Count < 5)
                    {
                        cycles.Add(string.Join(" → ", members.Select(m => names[m]).Append(names[next])));
                    }
                }
                else if (s == 0)
                {
                    Visit(next);
                }
            }

            stack.RemoveAt(stack.Count - 1);
            state[key] = 2;
        }

        foreach (var project in model.Projects.OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Key, StringComparer.Ordinal))
        {
            state.TryGetValue(project.Key, out var s);
            if (s == 0) Visit(project.Key);
        }

        return cycles;
    }

    // ------------------------------------------------------------------ helpers

    internal static bool IsSolutionFile(string path) =>
        path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);

    internal static bool IsProjectFile(string path) =>
        ProjectExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeSlashes(string path) => path.Replace('\\', '/');

    private static string DirectoryOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path.Substring(0, slash);
    }

    /// <summary>
    /// <paramref name="relative"/> ('/' or '\' separators) applied to the root-relative
    /// <paramref name="baseDir"/>; null when it is rooted, a URL/UNC path, or climbs above the root.
    /// </summary>
    internal static string? ResolveUnderRoot(string baseDir, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.IndexOf('\0') >= 0) return null;
        var path = NormalizeSlashes(relative.Trim());
        if (path.StartsWith("/", StringComparison.Ordinal) || path.Contains("://", StringComparison.Ordinal)
            || (path.Length >= 2 && path[1] == ':' && char.IsLetter(path[0])))
        {
            return null;
        }

        var parts = baseDir.Length == 0 ? new List<string>() : baseDir.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var segment in path.Split('/'))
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

        return parts.Count == 0 ? null : string.Join("/", parts);
    }

    private static string SanitizeFolder(string name)
    {
        var cleaned = new string((name ?? string.Empty).Where(c => !char.IsControl(c) && c != '/' && c != '\\').ToArray()).Trim();
        return cleaned.Length == 0 ? "folder" : cleaned;
    }

    private static string Truncate(string text) => text.Length <= 80 ? text : text.Substring(0, 79) + "…";
}
