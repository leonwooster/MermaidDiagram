using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Shared builders for the v2.0 marketplace test classes (no network, no file system).</summary>
internal static class MarketplaceTestData
{
    public const string Sha = "3f2a9c1d4b5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f8";
    public const string Download = "https://github.com/example/c4-export/releases/download/v1.2.0/c4-export-1.2.0.zip";

    public static JsonObject EntryNode(string id = "org.example.c4-export", string version = "1.2.0", string tier = "web", bool? bundled = null)
    {
        var node = new JsonObject
        {
            ["id"] = id,
            ["name"] = "C4 Export",
            ["publisher"] = "Example",
            ["description"] = "Exports C4 models.",
            ["categories"] = new JsonArray("exporters"),
            ["tier"] = tier,
            ["homepage"] = "https://github.com/example/c4-export",
            ["permissions"] = new JsonArray("document.read", "files.export"),
            ["verified"] = true,
            ["latest"] = new JsonObject
            {
                ["version"] = version,
                ["minAppVersion"] = "2.0.0",
                ["maxAppVersion"] = null,
                ["download"] = Download,
                ["sha256"] = Sha,
                ["size"] = 48213,
                ["released"] = "2026-12-01",
            },
        };
        if (bundled is bool b) node["bundled"] = b;
        return node;
    }

    public static JsonObject BundledNode(string id = "com.mermaiddiagram.drawio-interop")
    {
        var node = EntryNode(id);
        node["bundled"] = true;
        var latest = (JsonObject)node["latest"]!;
        latest.Remove("download");
        latest.Remove("sha256");
        latest.Remove("size");
        return node;
    }

    public static string Registry(params JsonNode[] entries)
    {
        var array = new JsonArray();
        foreach (var entry in entries) array.Add(entry);
        return new JsonObject { ["registryVersion"] = 1, ["generated"] = "2027-01-01T00:00:00Z", ["plugins"] = array }.ToJsonString();
    }

    public static string ValidRegistry => Registry(EntryNode());

    public static MarketplaceEntry Entry(
        string id = "org.example.c4-export",
        string version = "1.2.0",
        PluginTier tier = PluginTier.Web,
        string[]? permissions = null,
        bool bundled = false,
        string? min = null,
        string? max = null,
        long size = 1000,
        string? sha = Sha,
        string? download = Download,
        string name = "C4 Export",
        string[]? categories = null,
        string description = "Exports C4 models.",
        string publisher = "Example") =>
        new(id, name, publisher, description, categories ?? new[] { "exporters" }, tier, "https://github.com/example/c4-export",
            permissions ?? new[] { "document.read", "files.export" }, true, bundled,
            new MarketplaceRelease(SemVersion.Parse(version), min == null ? null : SemVersion.Parse(min), max == null ? null : SemVersion.Parse(max),
                bundled ? null : download, bundled ? null : sha, size, "2026-12-01"));

    public static PluginManifest Manifest(string id, string version, PluginTier tier = PluginTier.Web, string[]? permissions = null) =>
        new(1, id, "Plugin", SemVersion.Parse(version), "Example", null, null, null, null, tier, tier == PluginTier.Web ? "main.js" : null,
            PluginActivation.OnUse, SemVersion.Parse("1.9.0"), null, permissions ?? new[] { "document.read" }, PluginContributions.Empty,
            tier == PluginTier.Sidecar ? PluginSidecarSpec.Default : null);

    public static PluginDescriptor Installed(string id, string version, PluginSource source = PluginSource.User, PluginTier tier = PluginTier.Web, string[]? permissions = null) =>
        new(Path.Combine("plugins", id), source, Manifest(id, version, tier, permissions), Array.Empty<PluginDiagnostic>(), "hash", PluginState.Enabled, null);

    /// <summary>Repository root (the folder holding MermaidDiagramApp; symlinked harness folders resolved).</summary>
    public static string RepoRoot
    {
        get
        {
            var marker = AppStoragePathsTests.FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs");
            var app = new DirectoryInfo(Path.GetDirectoryName(marker)!);
            var resolved = app.LinkTarget != null ? app.ResolveLinkTarget(true) as DirectoryInfo ?? app : app;
            return resolved.Parent!.FullName;
        }
    }

    public static string NewTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void DeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
    }
}
