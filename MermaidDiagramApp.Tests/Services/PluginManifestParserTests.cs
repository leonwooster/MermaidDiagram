using System.Text;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PluginTestData;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>plugin.json validation (spec §3.2.2, §3.3, T4).</summary>
public class PluginManifestParserTests
{
    private const string DrawioFolder = "/app/bundled-plugins/drawio-interop";

    private static InMemoryPluginFileSystem DrawioFiles(string folder = DrawioFolder) =>
        new InMemoryPluginFileSystem().AddFile(folder + "/main.js", "export default {}");

    private static void AssertCode(PluginManifestValidationResult result, string code, string? path = null)
    {
        Assert.True(result.Diagnostics.Any(d => d.Code == code && (path == null || d.JsonPath == path)),
            $"Expected {code} at {path ?? "*"}; got: " + string.Join("; ", result.Diagnostics.Select(d => d.Code + "@" + d.JsonPath)));
    }

    // ---- The bundled draw.io manifest ----

    [Fact]
    public void DrawioManifest_Bundled_IsValidWithZeroDiagnostics()
    {
        var result = PluginManifestParser.Parse(DrawioManifest, DrawioFolder, DrawioFiles(), App190, PluginSource.Bundled);
        Assert.Empty(result.Diagnostics);
        Assert.True(result.IsValid);
        Assert.True(result.IsCompatible);
        var m = result.Manifest!;
        Assert.Equal("com.mermaiddiagram.drawio-interop", m.Id);
        Assert.Equal(PluginTier.Web, m.Tier);
        Assert.Equal(PluginActivation.OnUse, m.Activation);
        Assert.Equal(new SemVersion(1, 0, 0), m.Version);
        Assert.Equal(new SemVersion(1, 9, 0), m.MinAppVersion);
        Assert.Null(m.MaxAppVersion);
        Assert.Equal(7, m.Permissions.Count);
        Assert.Equal(8, m.Contributes.Count);
        Assert.Null(m.Sidecar);
    }

    [Fact]
    public void DrawioManifest_Contributions_AreParsed()
    {
        var m = PluginManifestParser.Parse(DrawioManifest, DrawioFolder, DrawioFiles(), App190, PluginSource.Bundled).Manifest!;
        var importer = Assert.Single(m.Contributes.Importers);
        Assert.Equal(new[] { ".drawio", ".drawio.xml", ".drawio.svg", ".xml" }, importer.Extensions);
        Assert.True(importer.Sniff);
        Assert.False(importer.Binary);
        Assert.Equal(new[] { "drawio", "drawio-svg" }, m.Contributes.Exporters.Select(e => e.Id));
        Assert.Equal(".drawio.svg", m.Contributes.Exporters[1].Extension);
        Assert.Equal(PluginLinterRunOn.Check, m.Contributes.Linters[0].RunOn);
        Assert.Equal(new[] { "*" }, m.Contributes.Linters[0].DiagramTypes);
        Assert.Equal(PluginCommandWhen.BridgeActive, m.Contributes.Commands[2].When);
        Assert.Equal("draw.io", m.Contributes.Commands[0].Category);
    }

    [Fact]
    public void DrawioManifest_AsUserPlugin_IsReservedId()
    {
        var result = PluginManifestParser.Parse(DrawioManifest, DrawioFolder, DrawioFiles(), App190);
        AssertCode(result, "E-ID-RESERVED", "$.id");
        Assert.Null(result.Manifest);
    }

    [Fact]
    public void DrawioManifest_WindowsFolder_IsValid()
    {
        const string folder = @"C:\Program Files\MermaidDiagram\bundled-plugins\drawio-interop";
        var result = PluginManifestParser.Parse(DrawioManifest, folder, DrawioFiles(folder), App190, PluginSource.Bundled);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Minimal_DeclarativeManifest_IsValid()
    {
        var result = Parse(Minimal());
        Assert.True(result.IsValid);
        Assert.Empty(result.Diagnostics);
        Assert.Null(result.Manifest!.Entry);
        Assert.Equal(0, result.Manifest.Contributes.Count);
    }

    // ---- JSON level ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyText_IsJsonError(string? json) => AssertCode(ParseRaw(json!), "E-JSON", "$");

    [Fact]
    public void InvalidJson_ReportsLineAndColumn()
    {
        var result = ParseRaw("{\n  \"id\": \"a.b\",\n  \"name\": oops\n}");
        var d = Assert.Single(result.Diagnostics);
        Assert.Equal("E-JSON", d.Code);
        Assert.Contains("line 3", d.Message);
        Assert.Contains("column", d.Message);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("42")]
    public void NonObjectRoot_IsTypeError(string json) => AssertCode(ParseRaw(json), "E-TYPE", "$");

    [Fact]
    public void TooLarge_IsRejectedBeforeParsing()
    {
        var m = Minimal();
        m["description"] = new string('a', 70_000);
        var result = ParseRaw(Json(m));
        Assert.Equal("E-TOO-LARGE", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void TooLarge_CountsUtf8Bytes()
    {
        // 30,000 three-byte chars = 90 KB of UTF-8 though only 30 K chars.
        var json = "{\"x\":\"" + new string('€', 30_000) + "\"}";
        AssertCode(ParseRaw(json), "E-TOO-LARGE");
    }

    [Fact]
    public void CommentsAndTrailingCommas_AreAccepted()
    {
        var json = Json(Minimal()).TrimEnd().TrimEnd('}') + ", // trailing comma and comment\n}";
        json = "/* header */\n" + json;
        var result = ParseRaw(json);
        Assert.True(result.IsValid, string.Join(";", Codes(result)));
    }

    [Fact]
    public void DeepNesting_IsJsonError()
    {
        var deep = new StringBuilder();
        for (var i = 0; i < 20; i++) deep.Append("{\"a\":");
        deep.Append('1');
        for (var i = 0; i < 20; i++) deep.Append('}');
        var json = Json(Minimal()).TrimEnd().TrimEnd('}') + ", \"extra\": " + deep + "}";
        var result = ParseRaw(json);
        AssertCode(result, "E-JSON");
        Assert.Contains("nested", result.Diagnostics[0].Message);
    }

    [Fact]
    public void DuplicateTopLevelProperty_IsReported()
    {
        var json = Json(Minimal()).TrimEnd().TrimEnd('}') + ", \"id\": \"evil.other\"}";
        var result = ParseRaw(json);
        AssertCode(result, "E-DUPLICATE-PROPERTY", "$.id");
        Assert.Contains("'id' appears twice.", result.Diagnostics.Select(d => d.Message));
        Assert.Null(result.Manifest);
    }

    [Fact]
    public void DuplicateNestedProperty_IsReportedWithPath()
    {
        var m = WithCommand(permissions: Array.Empty<string>());
        var json = Json(m).Replace("\"title\": \"Run it\"", "\"title\": \"Run it\", \"title\": \"Other\"");
        AssertCode(ParseRaw(json, new InMemoryPluginFileSystem().AddFile(LinuxRoot + "/acme.sample/main.js", "x")), "E-DUPLICATE-PROPERTY", "$.contributes.commands[0].title");
    }

    [Fact]
    public void ParseNeverThrows_OnGarbage()
    {
        foreach (var junk in new[] { "{", "}", "{\"id\":", "\u0000", "{\"contributes\":{\"commands\":[1,2,3]}}", "{\"permissions\":{}}", "null" })
        {
            var result = ParseRaw(junk);
            Assert.False(result.IsValid);
        }
    }

    // ---- Required and types ----

    [Theory]
    [InlineData("manifestVersion")]
    [InlineData("id")]
    [InlineData("name")]
    [InlineData("version")]
    [InlineData("publisher")]
    [InlineData("tier")]
    [InlineData("minAppVersion")]
    [InlineData("permissions")]
    [InlineData("contributes")]
    public void MissingRequiredField_IsReported(string field)
    {
        var m = Minimal();
        m.Remove(field);
        var result = Parse(m);
        AssertCode(result, "E-MISSING", "$." + field);
        Assert.Contains($"'{field}' is required.", result.Diagnostics.Select(d => d.Message));
        Assert.Null(result.Manifest);
    }

    [Fact]
    public void AllDiagnostics_AreCollected_NotJustTheFirst()
    {
        var m = Minimal("BAD ID");
        m["version"] = "one";
        m["tier"] = "native";
        m["permissions"] = new JsonArray("network");
        m["homepage"] = "http://example.com";
        var codes = Codes(Parse(m));
        Assert.Contains("E-ID-FORMAT", codes);
        Assert.Contains("E-VERSION-FORMAT", codes);
        Assert.Contains("E-TIER", codes);
        Assert.Contains("E-PERMISSION-UNKNOWN", codes);
        Assert.Contains("E-URL", codes);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("\"1\"")]
    public void ManifestVersion_BadValues_AreTypeErrors(string raw)
    {
        var json = Json(Minimal()).Replace("\"manifestVersion\": 1", "\"manifestVersion\": " + raw);
        AssertCode(ParseRaw(json), "E-TYPE", "$.manifestVersion");
    }

    [Fact]
    public void ManifestVersion2_IsIncompatible_NotInvalid()
    {
        var m = Minimal();
        m["manifestVersion"] = 2;
        var result = Parse(m);
        Assert.False(result.IsCompatible);
        Assert.True(result.IsNewerManifestVersion);
        Assert.Equal("Made for a newer MermaidDiagram (manifest version 2)", result.IncompatibilityReason);
    }

    [Fact]
    public void MinAppVersion_AboveApp_IsIncompatibleButValid()
    {
        var m = Minimal();
        m["minAppVersion"] = "2.0.0";
        var result = Parse(m);
        Assert.True(result.IsValid);
        Assert.False(result.IsCompatible);
        Assert.Equal("Requires MermaidDiagram 2.0.0 or later", result.IncompatibilityReason);
    }

    // ---- id ----

    [Theory]
    [InlineData("nodot")]
    [InlineData("Acme.Sample")]
    [InlineData("acme..sample")]
    [InlineData(".acme.sample")]
    [InlineData("acme.sample.")]
    [InlineData("acme.-sample")]
    [InlineData("acme.sam_ple")]
    [InlineData("a.")]
    public void Id_BadFormat(string id) => AssertCode(Parse(Minimal(id)), "E-ID-FORMAT", "$.id");

    [Theory]
    [InlineData("com.mermaiddiagram.thing")]
    [InlineData("acme.con")]
    [InlineData("nul.plugin")]
    [InlineData("acme.com1.tools")]
    [InlineData("mdd.tools")]
    [InlineData("app.thing")]
    public void Id_Reserved(string id) => AssertCode(Parse(Minimal(id)), "E-ID-RESERVED", "$.id");

    [Fact]
    public void Id_NotString_IsTypeError()
    {
        var m = Minimal();
        m["id"] = 5;
        AssertCode(Parse(m), "E-TYPE", "$.id");
    }

    [Fact]
    public void RawId_IsReported_EvenWhenOtherFieldsFail()
    {
        var m = Minimal("acme.raw");
        m["version"] = "x";
        var result = Parse(m);
        Assert.Null(result.Manifest);
        Assert.Equal("acme.raw", result.RawId);
    }

    // ---- text fields / injection (T4) ----

    [Theory]
    [InlineData("Evil\u202EtxT.exe")]
    [InlineData("Bidi\u2066isolate")]
    [InlineData("Line\nbreak")]
    [InlineData("Tab\there")]
    [InlineData("Nul\0char")]
    [InlineData("Esc\u001B[31m")]
    [InlineData("Sep\u2028line")]
    public void Name_InjectionCharacters_AreRejected(string name)
    {
        var result = Parse(Minimal(name: name));
        AssertCode(result, "E-STRING", "$.name");
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains('\u202E') || d.Message.Contains('\0'));
    }

    [Fact]
    public void Name_HtmlMarkup_IsKeptVerbatimAsText()
    {
        var m = ValidManifest(Minimal(name: "<img src=x onerror=alert(1)>"));
        Assert.Equal("<img src=x onerror=alert(1)>", m.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Name_Empty_IsRejected(string name) => AssertCode(Parse(Minimal(name: name)), "E-STRING", "$.name");

    [Fact]
    public void Name_IsTrimmed_AndLengthChecked()
    {
        Assert.Equal("Sample", ValidManifest(Minimal(name: "  Sample  ")).Name);
        Assert.True(Parse(Minimal(name: new string('n', 60))).IsValid);
        AssertCode(Parse(Minimal(name: new string('n', 61))), "E-STRING", "$.name");
    }

    [Fact]
    public void Publisher_FollowsNameRules()
    {
        var m = Minimal();
        m["publisher"] = "Acme\u202E";
        AssertCode(Parse(m), "E-STRING", "$.publisher");
    }

    [Fact]
    public void Description_AllowsNewlines_ButNotBidi_AndCapsAt500()
    {
        var m = Minimal();
        m["description"] = "Line one\nLine two";
        Assert.Equal("Line one\nLine two", ValidManifest(m).Description);
        m["description"] = "x\u202Ey";
        AssertCode(Parse(m), "E-STRING", "$.description");
        m["description"] = new string('d', 501);
        AssertCode(Parse(m), "E-STRING", "$.description");
    }

    [Fact]
    public void License_CapsAt60()
    {
        var m = Minimal();
        m["license"] = new string('l', 61);
        AssertCode(Parse(m), "E-STRING", "$.license");
        m["license"] = "MIT";
        Assert.Equal("MIT", ValidManifest(m).License);
    }

    // ---- homepage ----

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("ftp://example.com")]
    [InlineData("https://user:pass@example.com/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://")]
    [InlineData("example.com")]
    [InlineData("https://exa mple.com")]
    public void Homepage_Invalid(string url)
    {
        var m = Minimal();
        m["homepage"] = url;
        AssertCode(Parse(m), "E-URL", "$.homepage");
    }

    [Fact]
    public void Homepage_TooLong_IsInvalid()
    {
        var m = Minimal();
        m["homepage"] = "https://example.com/" + new string('a', 300);
        AssertCode(Parse(m), "E-URL");
    }

    // ---- versions ----

    [Theory]
    [InlineData("1.0")]
    [InlineData("v1.0.0")]
    [InlineData("1.0.0.0")]
    [InlineData("01.0.0")]
    [InlineData("1.0.0-")]
    [InlineData("latest")]
    public void Version_NonSemVer_IsRejected(string version) => AssertCode(Parse(Minimal(version: version)), "E-VERSION-FORMAT", "$.version");

    [Theory]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("1.2.3-beta.1", "1.2.3-beta.1")]
    [InlineData("1.2.3+build.7", "1.2.3")]
    [InlineData("0.0.1-rc.1+sha.abc", "0.0.1-rc.1")]
    public void Version_SemVer_IsAccepted(string version, string expected) =>
        Assert.Equal(expected, ValidManifest(Minimal(version: version)).Version.ToString());

    [Fact]
    public void Version_TooLong_IsRejected() =>
        AssertCode(Parse(Minimal(version: "1.0.0-" + new string('a', 40))), "E-VERSION-FORMAT");

    [Fact]
    public void MaxAppVersion_BelowMin_IsRangeError()
    {
        var m = Minimal();
        m["minAppVersion"] = "1.9.0";
        m["maxAppVersion"] = "1.8.0";
        AssertCode(Parse(m), "E-APP-RANGE", "$.maxAppVersion");
    }

    [Fact]
    public void MaxAppVersion_IsParsed()
    {
        var m = Minimal();
        m["maxAppVersion"] = "1.9.5";
        Assert.Equal(new SemVersion(1, 9, 5), ValidManifest(m).MaxAppVersion);
    }

    // ---- tier / activation ----

    [Theory]
    [InlineData("Web")]
    [InlineData("native")]
    [InlineData("")]
    public void Tier_Invalid(string tier)
    {
        var m = Minimal();
        m["tier"] = tier;
        AssertCode(Parse(m), "E-TIER", "$.tier");
    }

    [Fact]
    public void SidecarSettings_OnWebPlugin_AreTierError()
    {
        var m = Minimal();
        m["sidecar"] = new JsonObject { ["args"] = new JsonArray("--stdio") };
        var result = Parse(m);
        AssertCode(result, "E-TIER", "$.sidecar");
        Assert.Contains("'sidecar' settings only apply to sidecar plugins.", result.Diagnostics.Select(d => d.Message));
    }

    [Fact]
    public void Activation_Startup_IsParsed_AndUnknownIsError()
    {
        var m = Minimal();
        m["activation"] = "startup";
        Assert.Equal(PluginActivation.Startup, ValidManifest(m).Activation);
        m["activation"] = "always";
        AssertCode(Parse(m), "E-TYPE", "$.activation");
    }

    [Fact]
    public void Activation_StartupOnSidecar_IsTierError()
    {
        var m = Sidecar();
        m["activation"] = "startup";
        AssertCode(Parse(m), "E-TIER", "$.activation");
    }

    // ---- permissions ----

    [Fact]
    public void Permissions_NotArray_IsTypeError()
    {
        var m = Minimal();
        m["permissions"] = "document.read";
        var result = Parse(m);
        AssertCode(result, "E-TYPE", "$.permissions");
        Assert.Contains("'permissions' must be a list of strings.", result.Diagnostics.Select(d => d.Message));
    }

    [Fact]
    public void Permissions_Unknown_HasIndexedPath()
    {
        var m = Minimal();
        m["permissions"] = new JsonArray("document.read", "network");
        var result = Parse(m);
        AssertCode(result, "E-PERMISSION-UNKNOWN", "$.permissions[1]");
        Assert.Contains("Unknown permission 'network'.", result.Diagnostics.Select(d => d.Message));
    }

    [Theory]
    [InlineData("fs.workspace.read")]
    [InlineData("fs.workspace.write")]
    [InlineData("network.mediated")]
    [InlineData("secrets")]
    public void SidecarOnlyPermission_OnWeb_IsTierError(string permission)
    {
        var m = Minimal();
        m["permissions"] = new JsonArray(permission);
        var result = Parse(m);
        AssertCode(result, "E-PERMISSION-TIER", "$.permissions[0]");
        Assert.Contains($"'{permission}' is only available to sidecar plugins.", result.Diagnostics.Select(d => d.Message));
    }

    [Theory]
    [InlineData("ui.notify")]
    [InlineData("ui.overlay")]
    [InlineData("host.drawio")]
    public void WebOnlyPermission_OnSidecar_IsTierError(string permission) =>
        AssertCode(Parse(Sidecar(permissions: permission)), "E-PERMISSION-TIER", "$.permissions[0]");

    [Fact]
    public void Permissions_Duplicate_AndTooMany()
    {
        var m = Minimal();
        m["permissions"] = new JsonArray("storage", "storage");
        AssertCode(Parse(m), "E-TYPE", "$.permissions[1]");
        m["permissions"] = new JsonArray(Enumerable.Range(0, 17).Select(_ => (JsonNode)JsonValue.Create("storage")!).ToArray());
        AssertCode(Parse(m), "E-TYPE", "$.permissions");
    }

    // ---- entry ----

    [Fact]
    public void CodeContributions_WithoutEntry_NeedEntry()
    {
        var m = WithCommand();
        m.Remove("entry");
        var result = Parse(m);
        AssertCode(result, "E-ENTRY-REQUIRED", "$.entry");
        Assert.Contains("This plugin contributes commands, so it needs an 'entry' file.", result.Diagnostics.Select(d => d.Message));
    }

    [Fact]
    public void Sidecar_WithoutEntry_NeedsEntry()
    {
        var m = Sidecar();
        m.Remove("entry");
        AssertCode(Parse(m), "E-ENTRY-REQUIRED");
    }

    [Theory]
    [InlineData("../main.js")]
    [InlineData("..\\main.js")]
    [InlineData("lib/../../main.js")]
    [InlineData("/etc/main.js")]
    [InlineData("\\\\server\\share\\main.js")]
    [InlineData("C:\\main.js")]
    [InlineData("C:main.js")]
    [InlineData("main.js:stream")]
    [InlineData("./main.js")]
    [InlineData("con/main.js")]
    [InlineData("lib./main.js")]
    public void Entry_PathEscapes_AreRejected(string entry)
    {
        var m = WithCommand();
        m["entry"] = entry;
        var result = Parse(m);
        AssertCode(result, "E-ENTRY-PATH", "$.entry");
    }

    [Fact]
    public void Entry_BackslashSeparators_AreAccepted()
    {
        var m = WithCommand();
        m["entry"] = "dist\\main.js";
        var fs = new InMemoryPluginFileSystem().AddFile(LinuxRoot + "/acme.sample/dist/main.js", "x");
        Assert.True(Parse(m, fs).IsValid);
    }

    [Fact]
    public void Entry_ThroughReparsePoint_IsRejected()
    {
        var m = WithCommand();
        m["entry"] = "dist/main.js";
        var fs = new InMemoryPluginFileSystem().AddFile(LinuxRoot + "/acme.sample/dist/main.js", "x").MarkReparsePoint(LinuxRoot + "/acme.sample/dist");
        AssertCode(Parse(m, fs), "E-ENTRY-PATH");
    }

    [Fact]
    public void Entry_Missing_IsReported()
    {
        var m = WithCommand();
        var result = PluginManifestParser.Parse(Json(m), LinuxRoot + "/acme.sample", new InMemoryPluginFileSystem(), App190);
        AssertCode(result, "E-ENTRY-MISSING", "$.entry");
        Assert.Contains("'main.js' doesn't exist.", result.Diagnostics.Select(d => d.Message));
    }

    [Fact]
    public void Entry_WebNeedsJs()
    {
        var m = WithCommand();
        m["entry"] = "main.ts";
        AssertCode(Parse(m), "E-ENTRY-TYPE");
    }

    [Fact]
    public void Entry_SidecarExe_IsAccepted_AndJsIsRejected()
    {
        Assert.True(Parse(Sidecar()).IsValid);
        var m = Sidecar();
        m["entry"] = "bin/tool.js";
        AssertCode(Parse(m), "E-ENTRY-TYPE");
    }

    [Fact]
    public void Entry_WebLargerThan2MB_IsRejected()
    {
        var m = WithCommand();
        var fs = new InMemoryPluginFileSystem().AddFileOfSize(LinuxRoot + "/acme.sample/main.js", 2 * 1024 * 1024 + 1);
        var result = Parse(m, fs);
        AssertCode(result, "E-ENTRY-SIZE");
        Assert.Contains("'main.js' is larger than 2 MB.", result.Diagnostics.Select(d => d.Message));
    }

    [Fact]
    public void Entry_ExactlyAtCap_IsAccepted()
    {
        var fs = new InMemoryPluginFileSystem().AddFileOfSize(LinuxRoot + "/acme.sample/main.js", 2 * 1024 * 1024);
        Assert.True(Parse(WithCommand(), fs).IsValid);
    }

    // ---- contributions ----

    [Theory]
    [InlineData("Open In")]
    [InlineData("-lead")]
    [InlineData("UPPER")]
    [InlineData("has.dot")]
    [InlineData("")]
    public void ContributionId_Invalid(string id)
    {
        var m = WithCommand(commandId: id);
        AssertCode(Parse(m), "E-CONTRIBUTION-ID", "$.contributes.commands[0].id");
    }

    [Fact]
    public void ContributionId_Duplicate_IsReported()
    {
        var m = WithCommand();
        ((JsonArray)m["contributes"]!["commands"]!).Add(new JsonObject { ["id"] = "run", ["title"] = "Again" });
        var result = Parse(m);
        AssertCode(result, "E-CONTRIBUTION-DUPLICATE", "$.contributes.commands[1].id");
        Assert.Contains("Two commands use the id 'run'.", result.Diagnostics.Select(d => d.Message));
    }

    [Fact]
    public void SameIdAcrossKinds_IsAllowed()
    {
        var fs = DrawioFiles();
        var result = PluginManifestParser.Parse(DrawioManifest, DrawioFolder, fs, App190, PluginSource.Bundled);
        Assert.Equal("drawio", result.Manifest!.Contributes.Importers[0].Id);
        Assert.Equal("drawio", result.Manifest.Contributes.Exporters[0].Id);
    }

    [Fact]
    public void Exporters_NeedFilesExportAndDocumentRead()
    {
        var m = Minimal();
        m["entry"] = "main.js";
        m["contributes"] = new JsonObject
        {
            ["exporters"] = new JsonArray(new JsonObject { ["id"] = "x", ["label"] = "X", ["extension"] = ".x", ["diagramTypes"] = new JsonArray("*") }),
        };
        var result = Parse(m);
        AssertCode(result, "E-CONTRIBUTION-PERMISSION", "$.contributes.exporters");
        Assert.Contains("Exporters need the 'files.export' and 'document.read' permissions.", result.Diagnostics.Select(d => d.Message));
    }

    [Fact]
    public void Importers_NeedFilesImportAndDocumentWrite()
    {
        var m = Minimal();
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray("files.import");
        m["contributes"] = new JsonObject
        {
            ["importers"] = new JsonArray(new JsonObject { ["id"] = "x", ["label"] = "X", ["extensions"] = new JsonArray(".x") }),
        };
        AssertCode(Parse(m), "E-CONTRIBUTION-PERMISSION", "$.contributes.importers");
    }

    [Fact]
    public void Overlays_NeedUiOverlay()
    {
        var m = Minimal();
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray("document.read");
        m["contributes"] = new JsonObject
        {
            ["overlays"] = new JsonArray(new JsonObject { ["id"] = "o", ["label"] = "O", ["diagramTypes"] = new JsonArray("flowchart") }),
        };
        AssertCode(Parse(m), "E-CONTRIBUTION-PERMISSION", "$.contributes.overlays");
        m["permissions"] = new JsonArray("document.read", "ui.overlay");
        Assert.True(Parse(m).IsValid);
    }

    [Theory]
    [InlineData(".Drawio")]
    [InlineData("drawio")]
    [InlineData(".a.b.c")]
    [InlineData(".toolongextension")]
    [InlineData(".dr awio")]
    public void Extension_Invalid(string ext)
    {
        var m = Minimal();
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray("files.import", "document.write");
        m["contributes"] = new JsonObject
        {
            ["importers"] = new JsonArray(new JsonObject { ["id"] = "x", ["label"] = "X", ["extensions"] = new JsonArray(ext) }),
        };
        var result = Parse(m);
        AssertCode(result, "E-CONTRIBUTION-VALUE", "$.contributes.importers[0].extensions[0]");
    }

    [Fact]
    public void Importer_ExtensionCount_1To8()
    {
        var m = Minimal();
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray("files.import", "document.write");
        m["contributes"] = new JsonObject
        {
            ["importers"] = new JsonArray(new JsonObject { ["id"] = "x", ["label"] = "X", ["extensions"] = new JsonArray() }),
        };
        AssertCode(Parse(m), "E-CONTRIBUTION-VALUE", "$.contributes.importers[0].extensions");
        m["contributes"]!["importers"]![0]!["extensions"] = new JsonArray(Enumerable.Range(0, 9).Select(i => (JsonNode)JsonValue.Create(".e" + i)!).ToArray());
        AssertCode(Parse(m), "E-CONTRIBUTION-VALUE", "$.contributes.importers[0].extensions");
    }

    [Fact]
    public void XmlImporter_WithoutSniff_IsWarningOnly()
    {
        var m = Minimal();
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray("files.import", "document.write");
        m["contributes"] = new JsonObject
        {
            ["importers"] = new JsonArray(new JsonObject { ["id"] = "x", ["label"] = "X", ["extensions"] = new JsonArray(".xml") }),
        };
        var result = Parse(m);
        Assert.True(result.IsValid);
        var w = Assert.Single(result.Warnings);
        Assert.Equal("W-EXT-SNIFF", w.Code);
    }

    [Fact]
    public void DiagramTypes_Unknown_IsValueError()
    {
        var m = Minimal();
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray("document.read");
        m["contributes"] = new JsonObject
        {
            ["linters"] = new JsonArray(new JsonObject { ["id"] = "l", ["label"] = "L", ["diagramTypes"] = new JsonArray("flowchart", "uml") }),
        };
        AssertCode(Parse(m), "E-CONTRIBUTION-VALUE", "$.contributes.linters[0].diagramTypes[1]");
    }

    [Fact]
    public void Linter_RunOnRender_RequiresStartupActivation()
    {
        var m = Minimal();
        m["entry"] = "main.js";
        m["permissions"] = new JsonArray("document.read");
        m["contributes"] = new JsonObject
        {
            ["linters"] = new JsonArray(new JsonObject { ["id"] = "l", ["label"] = "L", ["diagramTypes"] = new JsonArray("*"), ["runOn"] = "render" }),
        };
        AssertCode(Parse(m), "E-CONTRIBUTION-VALUE", "$.contributes.linters[0].runOn");
        m["activation"] = "startup";
        Assert.Equal(PluginLinterRunOn.Render, ValidManifest(m).Contributes.Linters[0].RunOn);
    }

    [Theory]
    [InlineData("always", PluginCommandWhen.Always)]
    [InlineData("diagram", PluginCommandWhen.Diagram)]
    [InlineData("bridgeActive", PluginCommandWhen.BridgeActive)]
    public void Command_When_IsParsed(string when, PluginCommandWhen expected)
    {
        var m = WithCommand();
        m["contributes"]!["commands"]![0]!["when"] = when;
        Assert.Equal(expected, ValidManifest(m).Contributes.Commands[0].When);
    }

    [Fact]
    public void Command_UnknownWhen_IsWarning_TreatedAsAlways()
    {
        var m = WithCommand();
        m["contributes"]!["commands"]![0]!["when"] = "selection";
        var result = Parse(m);
        Assert.True(result.IsValid);
        Assert.Equal(PluginCommandWhen.Always, result.Manifest!.Contributes.Commands[0].When);
        var w = Assert.Single(result.Warnings);
        Assert.Equal("W-WHEN", w.Code);
        Assert.Equal("Unknown 'when' value 'selection' was treated as 'always'.", w.Message);
    }

    [Fact]
    public void Command_TitleAndCategory_Rules()
    {
        var m = WithCommand(title: new string('t', 61));
        AssertCode(Parse(m), "E-STRING", "$.contributes.commands[0].title");
        m = WithCommand();
        m["contributes"]!["commands"]![0]!["category"] = new string('c', 31);
        AssertCode(Parse(m), "E-STRING", "$.contributes.commands[0].category");
        m = WithCommand();
        m["contributes"]!["commands"]![0]!.AsObject().Remove("title");
        AssertCode(Parse(m), "E-MISSING", "$.contributes.commands[0].title");
    }

    [Fact]
    public void Contributions_MoreThan20_IsRejected()
    {
        var m = WithCommand();
        var list = new JsonArray();
        for (var i = 0; i < 21; i++) list.Add(new JsonObject { ["id"] = "c" + i, ["title"] = "C" + i });
        m["contributes"]!["commands"] = list;
        AssertCode(Parse(m), "E-TYPE", "$.contributes.commands");
    }

    [Fact]
    public void Contribution_NotAnObject_IsTypeError()
    {
        var m = WithCommand();
        m["contributes"]!["commands"] = new JsonArray("run");
        AssertCode(Parse(m), "E-TYPE", "$.contributes.commands[0]");
    }

    [Fact]
    public void Theme_FileChecks()
    {
        var m = Minimal();
        m["contributes"] = new JsonObject
        {
            ["themes"] = new JsonArray(new JsonObject { ["id"] = "ocean", ["label"] = "Ocean", ["file"] = "themes/ocean.json" }),
        };
        AssertCode(Parse(m), "E-ASSET-MISSING", "$.contributes.themes[0].file");

        var fs = new InMemoryPluginFileSystem().AddFile(LinuxRoot + "/acme.sample/themes/ocean.json", "{}");
        Assert.True(Parse(m, fs).IsValid);

        fs.AddFileOfSize(LinuxRoot + "/acme.sample/themes/ocean.json", 64 * 1024 + 1);
        AssertCode(Parse(m, fs), "E-ASSET-SIZE");

        m["contributes"]!["themes"]![0]!["file"] = "../ocean.json";
        AssertCode(Parse(m, fs), "E-ASSET-PATH");
        m["contributes"]!["themes"]![0]!["file"] = "themes/ocean.css";
        AssertCode(Parse(m, fs), "E-ASSET-PATH");
    }

    [Fact]
    public void IconPack_FolderChecks()
    {
        var m = Minimal();
        m["contributes"] = new JsonObject
        {
            ["iconPacks"] = new JsonArray(new JsonObject { ["id"] = "cloud", ["label"] = "Cloud", ["folder"] = "icons" }),
        };
        AssertCode(Parse(m), "E-ASSET-MISSING", "$.contributes.iconPacks[0].folder");
        var fs = new InMemoryPluginFileSystem().AddFolder(LinuxRoot + "/acme.sample/icons");
        Assert.True(Parse(m, fs).IsValid);
        fs.MarkReparsePoint(LinuxRoot + "/acme.sample/icons");
        AssertCode(Parse(m, fs), "E-ASSET-PATH");
    }

    [Fact]
    public void DeclarativeThemesAndIconPacks_NeedNoEntryOrPermissions()
    {
        var m = Minimal();
        m["contributes"] = new JsonObject
        {
            ["themes"] = new JsonArray(new JsonObject { ["id"] = "ocean", ["label"] = "Ocean", ["file"] = "ocean.json" }),
            ["iconPacks"] = new JsonArray(new JsonObject { ["id"] = "cloud", ["label"] = "Cloud", ["folder"] = "icons/" }),
        };
        var fs = new InMemoryPluginFileSystem().AddFile(LinuxRoot + "/acme.sample/ocean.json", "{}").AddFolder(LinuxRoot + "/acme.sample/icons");
        var result = Parse(m, fs);
        Assert.True(result.IsValid, string.Join(";", Codes(result)));
        Assert.False(result.Manifest!.Contributes.HasCodeContributions);
    }

    // ---- sidecar ----

    [Fact]
    public void Sidecar_FullSpec_IsParsed()
    {
        var m = Sidecar(permissions: new[] { "document.read", "secrets" });
        m["sidecar"] = new JsonObject
        {
            ["args"] = new JsonArray("--stdio", "--verbose"),
            ["protocolVersion"] = 1,
            ["requestTimeoutMs"] = 30000,
            ["secrets"] = new JsonArray(new JsonObject { ["name"] = "api-token", ["label"] = "PlantUML server token" }),
        };
        var s = ValidManifest(m).Sidecar!;
        Assert.Equal(new[] { "--stdio", "--verbose" }, s.Args);
        Assert.Equal(30000, s.RequestTimeoutMs);
        Assert.Equal("api-token", Assert.Single(s.Secrets).Name);
    }

    [Fact]
    public void Sidecar_WithoutSettings_GetsDefaults()
    {
        var s = ValidManifest(Sidecar()).Sidecar!;
        Assert.Empty(s.Args);
        Assert.Equal(15000, s.RequestTimeoutMs);
        Assert.Equal(1, s.ProtocolVersion);
    }

    [Theory]
    [InlineData("--in\n")]
    [InlineData("a\rb")]
    [InlineData("--file={path}")]
    [InlineData("{workspace}")]
    [InlineData("nul\0")]
    public void Sidecar_BadArgs_AreRejected(string arg)
    {
        var m = Sidecar();
        m["sidecar"] = new JsonObject { ["args"] = new JsonArray(arg) };
        var result = Parse(m);
        AssertCode(result, "E-SIDECAR-ARGS", "$.sidecar.args[0]");
    }

    [Theory]
    [InlineData(999)]
    [InlineData(120001)]
    public void Sidecar_TimeoutOutOfRange_IsRejected(int timeout)
    {
        var m = Sidecar();
        m["sidecar"] = new JsonObject { ["requestTimeoutMs"] = timeout };
        AssertCode(Parse(m), "E-TYPE", "$.sidecar.requestTimeoutMs");
    }

    [Fact]
    public void Sidecar_SecretsNeedSecretsPermission_AndValidNames()
    {
        var m = Sidecar();
        m["sidecar"] = new JsonObject
        {
            ["secrets"] = new JsonArray(new JsonObject { ["name"] = "Bad Name", ["label"] = "x" }),
        };
        var codes = Codes(Parse(m));
        Assert.Contains("E-CONTRIBUTION-ID", codes);
        Assert.Contains("E-CONTRIBUTION-PERMISSION", codes);
    }

    [Fact]
    public void Sidecar_ProtocolVersion2_IsRejected()
    {
        var m = Sidecar();
        m["sidecar"] = new JsonObject { ["protocolVersion"] = 2 };
        AssertCode(Parse(m), "E-TYPE", "$.sidecar.protocolVersion");
    }

    // ---- icon ----

    [Fact]
    public void Icon_Svg_MustSanitize()
    {
        var m = Minimal();
        m["icon"] = "icon.svg";
        var fs = new InMemoryPluginFileSystem().AddFile(LinuxRoot + "/acme.sample/icon.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><rect width=\"10\" height=\"10\"/></svg>");
        Assert.True(Parse(m, fs).IsValid);
        fs.AddFile(LinuxRoot + "/acme.sample/icon.svg", "not svg at all");
        AssertCode(Parse(m, fs), "E-ASSET-SIZE", "$.icon");
    }

    [Fact]
    public void Icon_Png_SizeChecked()
    {
        var m = Minimal();
        m["icon"] = "icon.png";
        var fs = new InMemoryPluginFileSystem().AddFile(LinuxRoot + "/acme.sample/icon.png", Png(64, 64));
        Assert.True(Parse(m, fs).IsValid);
        fs.AddFile(LinuxRoot + "/acme.sample/icon.png", Png(512, 64));
        AssertCode(Parse(m, fs), "E-ASSET-SIZE", "$.icon");
        m["icon"] = "icon.gif";
        AssertCode(Parse(m, fs), "E-ASSET-PATH", "$.icon");
    }

    // ---- unknown properties ----

    [Fact]
    public void UnknownProperties_AreWarnings_AtAnyDepth()
    {
        var m = WithCommand();
        m["keybindings"] = new JsonArray();
        m["contributes"]!["commands"]![0]!["icon"] = "x";
        m["contributes"]!["views"] = new JsonArray();
        var result = Parse(m);
        Assert.True(result.IsValid);
        Assert.Equal(new[] { "$.keybindings", "$.contributes.views", "$.contributes.commands[0].icon" }.OrderBy(x => x),
            result.Warnings.Where(w => w.Code == "W-UNKNOWN-PROPERTY").Select(w => w.JsonPath).OrderBy(x => x));
        Assert.Contains("'keybindings' isn't used by this version and was ignored.", result.Diagnostics.Select(d => d.Message));
    }

    [Fact]
    public void SchemaProperty_IsIgnored()
    {
        var m = Minimal();
        m["$schema"] = "https://evil.example/schema.json";
        Assert.Empty(Parse(m).Diagnostics);
    }

    [Fact]
    public void WeirdPropertyNames_UseBracketPaths()
    {
        var m = Minimal();
        m["bad name"] = 1;
        Assert.Contains(Parse(m).Warnings, w => w.JsonPath == "$['bad name']");
    }

    [Fact]
    public void Diagnostics_NeverEchoControlCharacters()
    {
        var m = Minimal();
        m["permissions"] = new JsonArray("evil\u202E\u0007");
        var d = Parse(m).Diagnostics.Single(x => x.Code == "E-PERMISSION-UNKNOWN");
        Assert.DoesNotContain('\u202E', d.Message);
        Assert.DoesNotContain('\u0007', d.Message);
    }

    // ---- helpers ----

    [Theory]
    [InlineData("--stdio", true)]
    [InlineData("", true)]
    [InlineData("{}", false)]
    [InlineData("a{b}c", false)]
    [InlineData("brace { only", true)]
    public void IsValidSidecarArg(string arg, bool expected) => Assert.Equal(expected, PluginManifestParser.IsValidSidecarArg(arg));

    private static byte[] Png(int width, int height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(bytes, 0);
        bytes[16] = (byte)(width >> 24); bytes[17] = (byte)(width >> 16); bytes[18] = (byte)(width >> 8); bytes[19] = (byte)width;
        bytes[20] = (byte)(height >> 24); bytes[21] = (byte)(height >> 16); bytes[22] = (byte)(height >> 8); bytes[23] = (byte)height;
        bytes[24] = 8; bytes[25] = 6;
        return bytes;
    }
}
