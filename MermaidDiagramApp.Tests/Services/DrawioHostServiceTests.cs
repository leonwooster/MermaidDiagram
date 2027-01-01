using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class DrawioHostServiceTests
{
    private const string Doc = "flowchart TD\n    A --> B";

    private sealed class FakeEnvironment : IDrawioHostEnvironment
    {
        public Dictionary<string, DrawioHostDocument> Tabs { get; } = new();
        public string? ActiveTab { get; set; } = "tab1";
        public Dictionary<string, string> Files { get; } = new();
        public List<string> Deleted { get; } = new();
        public List<Uri> LaunchedWeb { get; } = new();
        public List<string> Copied { get; } = new();
        public List<(string Name, string Text, string Info)> NewTabs { get; } = new();
        public List<(string Tab, int Index, string Expected, string New)> Replacements { get; } = new();
        public string? Watching { get; private set; }
        public DrawioLaunchOutcome LaunchOutcome { get; set; } = DrawioLaunchOutcome.Launched;
        public bool FailWrites { get; set; }
        public string TempFolder { get; set; } = Path.GetFullPath("host-temp");

        public DrawioHostDocument? GetActiveDocument() => ActiveTab != null && Tabs.TryGetValue(ActiveTab, out var d) ? d : null;
        public DrawioHostDocument? GetDocument(string tabId) => Tabs.TryGetValue(tabId, out var d) ? d : null;

        public bool TryWriteFile(string path, string content, out string? error)
        {
            error = FailWrites ? "disk full" : null;
            if (!FailWrites) Files[path] = content;
            return !FailWrites;
        }

        public string? TryReadFile(string path) => Files.TryGetValue(path, out var text) ? text : null;
        public void DeleteFile(string path) { Deleted.Add(path); Files.Remove(path); }
        public DrawioLaunchResult LaunchDesktop(string path) => new(LaunchOutcome, LaunchOutcome == DrawioLaunchOutcome.Launched ? "draw.io.exe" : null,
            LaunchOutcome == DrawioLaunchOutcome.Launched ? "Opened in draw.io." : DrawioDesktopLauncher.NotFoundMessage);
        public bool LaunchWeb(Uri uri) { LaunchedWeb.Add(uri); return true; }
        public bool CopyText(string text) { Copied.Add(text); return true; }

        public bool TryReplaceBlock(string tabId, int diagramIndex, string expectedBlockText, string newBlockText, out string? message)
        {
            message = null;
            var doc = Tabs[tabId];
            if (DrawioInteropService.GetBlockText(doc.Text, doc.IsMarkdown, diagramIndex) != expectedBlockText)
            {
                message = "The diagram changed. Try again.";
                return false;
            }
            Replacements.Add((tabId, diagramIndex, expectedBlockText, newBlockText));
            Tabs[tabId] = doc with { Text = doc.Text.Replace(expectedBlockText, newBlockText) };
            return true;
        }

        public void OpenNewTab(string fileName, string text, string infoMessage) => NewTabs.Add((fileName, text, infoMessage));
        public void StartWatching(string path) => Watching = path;
        public void StopWatching() => Watching = null;
    }

    private static (DrawioHostService Service, FakeEnvironment Env) Create(string text = Doc, bool isMarkdown = false)
    {
        var env = new FakeEnvironment();
        env.Tabs["tab1"] = new DrawioHostDocument("tab1", text, isMarkdown, "architecture.mmd");
        return (new DrawioHostService(new DrawioInteropService(), env), env);
    }

    private static JsonNode Ok(DrawioHostResponse response)
    {
        Assert.True(response.Ok, response.Message);
        return response.Result!;
    }

    [Fact]
    public void UnknownMethod_IsRejected()
    {
        var (service, _) = Create();
        var response = service.Invoke("deleteEverything", "{}");
        Assert.False(response.Ok);
        Assert.Equal(DrawioHostService.UnknownMethod, response.ErrorCode);
        Assert.Equal(DrawioHostService.UnknownMethod, service.Invoke(null, "{}").ErrorCode);
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("\"x\"")]
    [InlineData("{not json")]
    public void NonObjectParams_AreRejected(string json)
    {
        var (service, _) = Create();
        Assert.Equal(DrawioHostService.InvalidParams, service.Invoke("export", json).ErrorCode);
    }

    [Fact]
    public void Export_ReadsTheActiveEditor()
    {
        var (service, _) = Create();
        var result = Ok(service.Invoke("export", "{\"diagramIndex\":0,\"format\":\"drawio\"}"));
        Assert.StartsWith("<mxfile", (string)result["content"]!);
        Assert.Equal(2, (int)result["shapes"]!);
        Assert.Equal(1, (int)result["connectors"]!);
        Assert.Empty(result["warnings"]!.AsArray());
    }

    [Fact]
    public void Export_IgnoresInjectedSource()
    {
        var (service, _) = Create();
        var result = Ok(service.Invoke("export", "{\"diagramIndex\":0,\"source\":\"flowchart TD\\n X --> Y --> Z\"}"));
        Assert.DoesNotContain("mdd-id=\"Z\"", (string)result["content"]!);
    }

    [Theory]
    [InlineData("{\"diagramIndex\":-1}")]
    [InlineData("{\"diagramIndex\":\"0\"}")]
    [InlineData("{\"diagramIndex\":1.5}")]
    [InlineData("{\"format\":\"png\"}")]
    [InlineData("{\"compressed\":\"yes\"}")]
    [InlineData("{\"layout\":42}")]
    [InlineData("{\"layout\":\"{bad\"}")]
    [InlineData("{\"svg\":12}")]
    public void Export_InvalidParams_AreRejected(string json)
    {
        var (service, _) = Create();
        Assert.Equal(DrawioHostService.InvalidParams, service.Invoke("export", json).ErrorCode);
    }

    [Fact]
    public void Export_FormatsAndCompression()
    {
        var (service, _) = Create();
        Assert.StartsWith("<svg", (string)Ok(service.Invoke("export", "{\"format\":\"drawio-svg\"}"))["content"]!);
        Assert.DoesNotContain("<mxGraphModel", (string)Ok(service.Invoke("export", "{\"compressed\":true}"))["content"]!);
        Assert.Contains("<mxGraphModel", (string)Ok(service.Invoke("export", "{\"format\":\"xml\"}"))["content"]!);
    }

    [Fact]
    public void Export_LayoutObject_IsUsed()
    {
        var (service, _) = Create();
        var content = (string)Ok(service.Invoke("export", "{\"layout\":{\"nodes\":[{\"id\":\"A\",\"x\":0,\"y\":0,\"width\":123,\"height\":40},{\"id\":\"B\",\"x\":0,\"y\":100,\"width\":80,\"height\":40}]}}"))["content"]!;
        Assert.Contains("width=\"123\"", content);
    }

    [Fact]
    public void Export_NoDocument_AndUnsupported()
    {
        var (service, env) = Create("pie\n    \"a\" : 1");
        Assert.Equal(DrawioHostService.Failed, service.Invoke("export", "{}").ErrorCode);
        env.ActiveTab = null;
        Assert.Equal(DrawioHostService.NoDocument, service.Invoke("export", "{}").ErrorCode);
    }

    [Fact]
    public void Import_ReturnsMermaidAndMetadata()
    {
        var (service, _) = Create();
        var xml = new DrawioInteropService().Export(Doc, false, 0).Xml;
        var result = Ok(service.Invoke("import", new JsonObject { ["text"] = xml, ["fileName"] = "a.drawio" }.ToJsonString()));
        Assert.Equal(Doc, (string)result["mermaid"]!);
        Assert.Equal("flowchart", (string)result["diagramType"]!);
        Assert.Equal(1, (int)result["pageCount"]!);
        Assert.True((bool)result["usedRoundTripSource"]!);
        Assert.Equal("flowchart", (string)result["pageNames"]![0]!);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"text\":5}")]
    [InlineData("{\"text\":\"<mxfile/>\",\"pageIndex\":-1}")]
    [InlineData("{\"text\":\"<mxfile/>\",\"pageIndex\":\"1\"}")]
    [InlineData("{\"text\":\"<mxfile/>\",\"allPages\":1}")]
    [InlineData("{\"text\":\"<mxfile/>\",\"fileName\":\"a\\u0000b\"}")]
    public void Import_InvalidParams_AreRejected(string json)
    {
        var (service, _) = Create();
        Assert.Equal(DrawioHostService.InvalidParams, service.Invoke("import", json).ErrorCode);
    }

    [Fact]
    public void Import_DamagedFile_IsAFailure()
    {
        var (service, _) = Create();
        var response = service.Invoke("import", "{\"text\":\"<mxfile><diagram>\"}");
        Assert.False(response.Ok);
        Assert.Equal(DrawioHostService.Failed, response.ErrorCode);
        Assert.Equal("This draw.io file is damaged or too large", response.Message);
    }

    [Fact]
    public void Detect_ReportsKindAndPages()
    {
        var (service, _) = Create();
        var result = Ok(service.Invoke("detect", new JsonObject { ["text"] = new DrawioInteropService().Export(Doc, false, 0).Xml }.ToJsonString()));
        Assert.True((bool)result["isDrawio"]!);
        Assert.Equal("mxfile", (string)result["kind"]!);
        Assert.Equal(1, (int)result["pageCount"]!);
        Assert.Equal(DrawioHostService.InvalidParams, service.Invoke("detect", "{}").ErrorCode);
    }

    [Fact]
    public void OpenInDesktop_WritesTempFile_StartsBridge_Launches()
    {
        var (service, env) = Create();
        var result = Ok(service.Invoke("openInDesktop", "{\"diagramIndex\":0}"));
        var path = (string)result["path"]!;
        Assert.True((bool)result["launched"]!);
        Assert.Equal(Path.Combine(env.TempFolder, "drawio-bridge", "tab1-architecture.drawio"), path);
        Assert.StartsWith("<mxfile", env.Files[path]);
        Assert.Equal(path, env.Watching);
        Assert.True(service.Bridge.IsActive);
        Assert.Equal(Doc, service.Bridge.CapturedBlockText);
    }

    [Fact]
    public void OpenInDesktop_NotInstalled_KeepsBridge_ButReportsMessage()
    {
        var (service, env) = Create();
        env.LaunchOutcome = DrawioLaunchOutcome.NotFound;
        var result = Ok(service.Invoke("openInDesktop", "{}"));
        Assert.False((bool)result["launched"]!);
        Assert.Equal(DrawioDesktopLauncher.NotFoundMessage, (string)result["message"]!);
    }

    [Fact]
    public void OpenInDesktop_WriteFailure_IsAnError()
    {
        var (service, env) = Create();
        env.FailWrites = true;
        var response = service.Invoke("openInDesktop", "{}");
        Assert.False(response.Ok);
        Assert.False(service.Bridge.IsActive);
    }

    [Fact]
    public void OpenInDesktop_BadIndex_IsInvalid()
    {
        var (service, _) = Create();
        Assert.Equal(DrawioHostService.InvalidParams, service.Invoke("openInDesktop", "{\"diagramIndex\":3}").ErrorCode);
    }

    [Fact]
    public void OpenInWeb_SmallDiagram_LaunchesCompressedLink()
    {
        var (service, env) = Create();
        var result = Ok(service.Invoke("openInWeb", "{}"));
        Assert.True((bool)result["launched"]!);
        Assert.False((bool)result["copiedToClipboard"]!);
        Assert.StartsWith("https://app.diagrams.net/#R", env.LaunchedWeb.Single().AbsoluteUri);
        Assert.Empty(env.Copied);
    }

    [Fact]
    public void OpenInWeb_LargeDiagram_CopiesXml_AndOpensBase()
    {
        var random = new Random(3);
        var lines = Enumerable.Range(0, 900).Select(i => "    n" + i + "[\"" + new string(Enumerable.Range(0, 30).Select(_ => (char)random.Next('a', 'z' + 1)).ToArray()) + "\"]");
        var (service, env) = Create("flowchart TD\n" + string.Join("\n", lines));
        var result = Ok(service.Invoke("openInWeb", "{}"));
        Assert.True((bool)result["copiedToClipboard"]!);
        Assert.Equal(DrawioWebLink.BaseUri, env.LaunchedWeb.Single());
        Assert.StartsWith("<mxfile", env.Copied.Single());
        Assert.Equal(DrawioWebLink.ClipboardMessage, (string)result["message"]!);
    }

    [Fact]
    public void BridgeStatus_ReflectsTheSession()
    {
        var (service, _) = Create();
        var before = Ok(service.Invoke("bridgeStatus", "{}"));
        Assert.False((bool)before["active"]!);
        service.Invoke("openInDesktop", "{}");
        var after = Ok(service.Invoke("bridgeStatus", "{}"));
        Assert.True((bool)after["active"]!);
        Assert.False((bool)after["changed"]!);
        Assert.Equal("tab1-architecture.drawio", (string)after["fileName"]!);

        var t = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        service.OnBridgeFileChanged(t);
        Assert.False(service.PollBridge(t.AddMilliseconds(100)));
        Assert.True(service.PollBridge(t.AddSeconds(1)));
        Assert.True((bool)Ok(service.Invoke("bridgeStatus", "{}"))["changed"]!);
    }

    private static void SimulateDrawioSave(FakeEnvironment env, DrawioHostService service, string newMermaid)
    {
        env.Files[service.Bridge.TempFilePath!] = new DrawioInteropService().Export(newMermaid, false, 0).Xml;
    }

    [Fact]
    public void Reimport_SameBlock_IsOneReplacement()
    {
        var (service, env) = Create();
        service.Invoke("openInDesktop", "{}");
        SimulateDrawioSave(env, service, "flowchart TD\n    A --> B\n    B --> C");
        var result = Ok(service.Invoke("reimport", "{}"));
        Assert.True((bool)result["applied"]!);
        var replacement = env.Replacements.Single();
        Assert.Equal(Doc, replacement.Expected);
        Assert.Equal("flowchart TD\n    A --> B\n    B --> C", replacement.New);
        Assert.Equal(replacement.New, service.Bridge.CapturedBlockText);
    }

    [Fact]
    public void Reimport_EditorChanged_IsAConflict()
    {
        var (service, env) = Create();
        service.Invoke("openInDesktop", "{}");
        env.Tabs["tab1"] = env.Tabs["tab1"] with { Text = "flowchart TD\n    A --> Z" };
        var result = Ok(service.Invoke("reimport", "{}"));
        Assert.False((bool)result["applied"]!);
        Assert.True((bool)result["conflict"]!);
        Assert.Equal(DrawioBridgeSession.BlockChangedMessage, (string)result["message"]!);
        Assert.Empty(env.Replacements);

        Assert.True(service.ReimportAsNewTab(out _));
        Assert.Equal("tab1-architecture.mmd", env.NewTabs.Single().Name);
    }

    [Fact]
    public void Reimport_TabClosed_OpensNewTab()
    {
        var (service, env) = Create();
        service.Invoke("openInDesktop", "{}");
        env.Tabs.Remove("tab1");
        var result = Ok(service.Invoke("reimport", "{}"));
        Assert.True((bool)result["newTab"]!);
        Assert.Equal(Doc + "\n", env.NewTabs.Single().Text);
    }

    [Fact]
    public void Reimport_Markdown_ReplacesOnlyTheBlock()
    {
        var (service, env) = Create("# T\n\n```mermaid\nflowchart TD\n    A --> B\n```\n", isMarkdown: true);
        service.Invoke("openInDesktop", "{\"diagramIndex\":0}");
        SimulateDrawioSave(env, service, "flowchart TD\n    A --> C");
        Assert.True((bool)Ok(service.Invoke("reimport", "{}"))["applied"]!);
        Assert.Equal("# T\n\n```mermaid\nflowchart TD\n    A --> C\n```\n", env.Tabs["tab1"].Text);
    }

    [Fact]
    public void Reimport_NoBridge_OrUnreadableFile()
    {
        var (service, env) = Create();
        Assert.Equal(DrawioHostService.NoBridgeMessage, (string)Ok(service.Invoke("reimport", "{}"))["message"]!);
        service.Invoke("openInDesktop", "{}");
        env.Files.Clear();
        Assert.False((bool)Ok(service.Invoke("reimport", "{}"))["applied"]!);
    }

    [Fact]
    public void StopBridge_DeletesTheFile_AndStopsWatching()
    {
        var (service, env) = Create();
        service.Invoke("openInDesktop", "{}");
        var path = service.Bridge.TempFilePath!;
        var response = service.Invoke("stopBridge", "{}");
        Assert.True(response.Ok);
        Assert.Null(response.Result);
        Assert.Contains(path, env.Deleted);
        Assert.Null(env.Watching);
        Assert.False(service.Bridge.IsActive);
    }

    [Fact]
    public void ClosingTheBridgeTab_StopsTheBridge()
    {
        var (service, env) = Create();
        service.Invoke("openInDesktop", "{}");
        service.OnTabClosed("other");
        Assert.True(service.Bridge.IsActive);
        service.OnTabClosed("tab1");
        Assert.False(service.Bridge.IsActive);
        Assert.Single(env.Deleted);
    }

    [Fact]
    public void Methods_ListMatchesTheSpec()
    {
        Assert.Equal(new[] { "export", "import", "detect", "openInDesktop", "openInWeb", "bridgeStatus", "reimport", "stopBridge" }, DrawioHostService.Methods);
        Assert.Equal("drawio", DrawioHostService.ServiceName);
    }
}
