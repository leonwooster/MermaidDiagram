using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Manifest builders and fixtures shared by the v1.9 plugin SDK tests.</summary>
internal static class PluginTestData
{
    public static readonly SemVersion App190 = new(1, 9, 0);

    public const string LinuxRoot = "/data/plugins";
    public const string WindowsRoot = @"C:\data\plugins";

    /// <summary>The bundled draw.io plugin manifest of spec §3.2.1.</summary>
    public const string DrawioManifest = """
{
  "$schema": "../../Assets/plugin-manifest.schema.json",
  "manifestVersion": 1,
  "id": "com.mermaiddiagram.drawio-interop",
  "name": "draw.io Interop",
  "version": "1.0.0",
  "publisher": "MermaidDiagram",
  "description": "Export Mermaid diagrams to editable draw.io files and import draw.io diagrams back to Mermaid.",
  "license": "MIT",
  "homepage": "https://github.com/leonwooster/MermaidDiagram/blob/main/docs/PLUGIN_SDK.md",
  "tier": "web",
  "entry": "main.js",
  "activation": "onUse",
  "minAppVersion": "1.9.0",
  "permissions": ["document.read", "document.write", "files.import", "files.export", "clipboard.write", "ui.notify", "host.drawio"],
  "contributes": {
    "importers": [
      { "id": "drawio", "label": "draw.io Diagram", "extensions": [".drawio", ".drawio.xml", ".drawio.svg", ".xml"], "sniff": true }
    ],
    "exporters": [
      { "id": "drawio", "label": "draw.io Diagram", "extension": ".drawio", "diagramTypes": ["flowchart", "sequence", "er", "class", "state"] },
      { "id": "drawio-svg", "label": "Editable SVG for draw.io", "extension": ".drawio.svg", "diagramTypes": ["flowchart", "sequence", "er", "class", "state"] }
    ],
    "linters": [
      { "id": "drawio-compat", "label": "draw.io compatibility", "diagramTypes": ["*"], "runOn": "check" }
    ],
    "commands": [
      { "id": "open-desktop", "title": "Open in draw.io", "category": "draw.io", "when": "diagram" },
      { "id": "open-web", "title": "Open in draw.io (web)", "category": "draw.io", "when": "diagram" },
      { "id": "reimport", "title": "Re-import from draw.io", "category": "draw.io", "when": "bridgeActive" },
      { "id": "copy-xml", "title": "Copy as draw.io XML", "category": "draw.io", "when": "diagram" }
    ]
  }
}
""";

    /// <summary>A minimal valid declarative web plugin (no entry needed).</summary>
    public static JsonObject Minimal(string id = "acme.sample", string name = "Sample", string version = "1.0.0") => new()
    {
        ["manifestVersion"] = 1,
        ["id"] = id,
        ["name"] = name,
        ["version"] = version,
        ["publisher"] = "Acme",
        ["tier"] = "web",
        ["minAppVersion"] = "1.9.0",
        ["permissions"] = new JsonArray(),
        ["contributes"] = new JsonObject(),
    };

    /// <summary>A web plugin with an entry and one command.</summary>
    public static JsonObject WithCommand(string id = "acme.sample", string commandId = "run", string title = "Run it", params string[] permissions)
    {
        var m = Minimal(id);
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray(permissions.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
        m["contributes"] = new JsonObject
        {
            ["commands"] = new JsonArray(new JsonObject { ["id"] = commandId, ["title"] = title }),
        };
        return m;
    }

    /// <summary>A sidecar plugin with entry bin/tool.exe.</summary>
    public static JsonObject Sidecar(string id = "acme.native", params string[] permissions)
    {
        var m = Minimal(id, "Native");
        m["tier"] = "sidecar";
        m["entry"] = "bin/tool.exe";
        m["permissions"] = new JsonArray(permissions.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
        return m;
    }

    public static string Json(JsonObject manifest) => manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    public static string Folder(string root, string name) => root.Contains('\\') ? root + "\\" + name : root + "/" + name;

    /// <summary>Adds a plugin folder (plugin.json + main.js / bin/tool.exe when referenced) to the fake.</summary>
    public static string AddPlugin(InMemoryPluginFileSystem fs, string root, string folderName, JsonObject manifest)
    {
        var folder = Folder(root, folderName);
        fs.AddFile(folder + "/plugin.json", Json(manifest));
        var entry = manifest["entry"]?.GetValue<string>();
        if (entry != null) fs.AddFile(folder + "/" + entry.Replace('\\', '/'), "export default {};");
        return folder;
    }

    public static PluginManifestValidationResult Parse(JsonObject manifest, InMemoryPluginFileSystem? fs = null, string folder = LinuxRoot + "/acme.sample", PluginSource source = PluginSource.User, SemVersion? app = null)
    {
        fs ??= new InMemoryPluginFileSystem();
        var entry = manifest["entry"] is JsonValue v && v.TryGetValue<string>(out var e) ? e : null;
        if (entry != null && !fs.FileExists(folder + "/" + entry.Replace('\\', '/')) && PluginIdRules.TryNormalizeRelativePath(entry, out _))
        {
            fs.AddFile(folder + "/" + entry.Replace('\\', '/'), "x");
        }
        return PluginManifestParser.Parse(Json(manifest), folder, fs, app ?? App190, source);
    }

    public static PluginManifestValidationResult ParseRaw(string json, InMemoryPluginFileSystem? fs = null, string folder = LinuxRoot + "/acme.sample", PluginSource source = PluginSource.User) =>
        PluginManifestParser.Parse(json, folder, fs ?? new InMemoryPluginFileSystem(), App190, source);

    public static IReadOnlyList<string> Codes(PluginManifestValidationResult result) => result.Diagnostics.Select(d => d.Code).ToList();

    public static PluginManifest ValidManifest(JsonObject manifest, InMemoryPluginFileSystem? fs = null, PluginSource source = PluginSource.User)
    {
        var result = Parse(manifest, fs, source: source);
        Assert.True(result.IsValid, string.Join("; ", result.Diagnostics.Select(d => d.Code + " " + d.JsonPath + " " + d.Message)));
        return result.Manifest!;
    }
}
