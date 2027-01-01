using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class PluginRuntimeCoordinatorTests
{
    private const string Id = "acme.sample";
    private DateTimeOffset _now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private PluginRuntimeCoordinator Coordinator() => new(() => _now);

    private static JsonElement P(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static PluginResultMessage Ok(PluginCall call, string valueJson) => new(call.CallId, call.PluginId, true, P(valueJson), null);

    private PluginCall Begin(PluginRuntimeCoordinator c, PluginCallKind kind = PluginCallKind.Import, string contribution = "drawio") =>
        c.BeginCall(Id, kind, contribution).Call!;

    private static PluginDescriptor Descriptor()
    {
        const string tier = "web";
        var folder = "/data/plugins/acme.sample";
        var manifest = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["manifestVersion"] = 1, ["id"] = Id, ["name"] = "Sample", ["version"] = "1.2.3", ["publisher"] = "Acme", ["tier"] = tier,
            ["entry"] = tier == "web" ? "src\\main.js" : "bin/tool.exe", ["activation"] = tier == "web" ? "startup" : "onUse", ["minAppVersion"] = "1.9.0",
            ["permissions"] = new[] { "document.read", "document.write", "files.import", "files.export", "ui.overlay" },
            ["contributes"] = new Dictionary<string, object?>
            {
                ["importers"] = new[] { new { id = "drawio", label = "draw.io", extensions = new[] { ".drawio" } } },
                ["exporters"] = new[] { new { id = "drawio", label = "draw.io", extension = ".drawio", diagramTypes = new[] { "flowchart" } } },
                ["linters"] = new[] { new { id = "compat", label = "Compat", diagramTypes = new[] { "*" }, runOn = "render" } },
                ["commands"] = new[] { new { id = "open-web", title = "Open" } },
                ["overlays"] = new[] { new { id = "badges", label = "Badges", diagramTypes = new[] { "flowchart" } } },
            },
        });
        var files = new InMemoryPluginFileSystem().AddFile(folder + "/src/main.js", "x").AddFile(folder + "/bin/tool.exe", "MZ");
        var parsed = PluginManifestParser.Parse(manifest, folder, files, SemVersion.Parse("1.9.0"));
        Assert.True(parsed.IsValid, string.Join("; ", parsed.Diagnostics.Select(d => d.Code + " " + d.Message)));
        return new PluginDescriptor(folder, PluginSource.User, parsed.Manifest, parsed.Diagnostics, "abc", PluginState.Enabled, null);
    }

    // ---- load payload ----

    [Fact]
    public void LoadPayload_HasSpecShape()
    {
        var json = PluginRuntimeCoordinator.BuildLoadPayload(Descriptor(), "code();")!;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(Id, root.GetProperty("pluginId").GetString());
        Assert.Equal("1.2.3", root.GetProperty("version").GetString());
        Assert.Equal("src/main.js", root.GetProperty("entry").GetString());
        Assert.Equal("code();", root.GetProperty("code").GetString());
        Assert.Equal("startup", root.GetProperty("activation").GetString());
        var contributions = root.GetProperty("contributions");
        Assert.Equal("drawio", contributions.GetProperty("importers")[0].GetString());
        Assert.Equal("drawio", contributions.GetProperty("exporters")[0].GetString());
        Assert.Equal("open-web", contributions.GetProperty("commands")[0].GetString());
        Assert.Equal("render", contributions.GetProperty("linters")[0].GetProperty("runOn").GetString());
        Assert.Equal("*", contributions.GetProperty("linters")[0].GetProperty("diagramTypes")[0].GetString());
        Assert.Equal("badges", contributions.GetProperty("overlays")[0].GetProperty("id").GetString());
        var limits = root.GetProperty("limits");
        Assert.Equal(3000, limits.GetProperty("activationMs").GetInt32());
        Assert.Equal(5000, limits.GetProperty("callMs").GetInt32());
        Assert.Equal(15000, limits.GetProperty("ioCallMs").GetInt32());
        Assert.Equal(1024 * 1024, limits.GetProperty("maxMessageBytes").GetInt32());
        Assert.Equal(16 * 1024 * 1024, limits.GetProperty("maxIoBytes").GetInt32());
    }

    [Fact]
    public void LoadPayload_PermissionsDefaultToManifest_AndGrantedAreIntersected()
    {
        var all = JsonDocument.Parse(PluginRuntimeCoordinator.BuildLoadPayload(Descriptor(), "x")!).RootElement.GetProperty("permissions");
        Assert.Equal(5, all.GetArrayLength());
        var some = JsonDocument.Parse(PluginRuntimeCoordinator.BuildLoadPayload(Descriptor(), "x", new[] { "document.read", "secrets" })!)
            .RootElement.GetProperty("permissions");
        Assert.Equal(new[] { "document.read" }, some.EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void LoadPayload_EscapesCodeSafely()
    {
        const string code = "</script><script>alert(1)</script>\"'\u2028";
        var json = PluginRuntimeCoordinator.BuildLoadPayload(Descriptor(), code)!;
        Assert.DoesNotContain("</script>", json);
        Assert.Equal(code, JsonDocument.Parse(json).RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public void LoadPayload_RefusesSidecar_NullManifest_AndOversizedCode()
    {
        var web = Descriptor();
        Assert.Null(PluginRuntimeCoordinator.BuildLoadPayload(web with { Manifest = web.Manifest! with { Tier = PluginTier.Sidecar } }, "x"));
        Assert.Null(PluginRuntimeCoordinator.BuildLoadPayload(Descriptor() with { Manifest = null }, "x"));
        Assert.Null(PluginRuntimeCoordinator.BuildLoadPayload(Descriptor(), new string('c', PluginRuntimeCoordinator.MaxCodeLength + 1)));
        Assert.Null(PluginRuntimeCoordinator.BuildLoadPayload(Descriptor(), null));
        Assert.Null(PluginRuntimeCoordinator.BuildLoadPayload(null, "x"));
    }

    // ---- invoke / reply payloads ----

    [Fact]
    public void InvokePayload_Shape_AndCommandInvocationId()
    {
        var c = Coordinator();
        var call = Begin(c, PluginCallKind.Command, "open-web");
        var json = PluginRuntimeCoordinator.BuildInvokePayload(call, "{\"docId\":\"d\",\"invocationId\":\"forged\"}")!;
        var root = JsonDocument.Parse(json).RootElement;
        Assert.Equal(call.CallId, root.GetProperty("callId").GetString());
        Assert.Equal("command", root.GetProperty("kind").GetString());
        Assert.Equal("open-web", root.GetProperty("contributionId").GetString());
        Assert.Equal("d", root.GetProperty("context").GetProperty("docId").GetString());
        Assert.Equal(call.InvocationId, root.GetProperty("context").GetProperty("invocationId").GetString());
    }

    [Fact]
    public void InvokePayload_ContextMustBeObject()
    {
        var call = Begin(Coordinator());
        Assert.Null(PluginRuntimeCoordinator.BuildInvokePayload(call, "[1]"));
        Assert.Null(PluginRuntimeCoordinator.BuildInvokePayload(call, "{bad"));
        Assert.NotNull(PluginRuntimeCoordinator.BuildInvokePayload(call, null));
        Assert.Null(PluginRuntimeCoordinator.BuildInvokePayload(null, "{}"));
    }

    [Theory]
    [InlineData(PluginCallKind.Import, "import")]
    [InlineData(PluginCallKind.Export, "export")]
    [InlineData(PluginCallKind.Lint, "lint")]
    [InlineData(PluginCallKind.Command, "command")]
    [InlineData(PluginCallKind.Overlay, "overlay")]
    public void KindNames(PluginCallKind kind, string name) => Assert.Equal(name, PluginRuntimeCoordinator.KindName(kind));

    [Fact]
    public void ReplyPayload_OkAndError()
    {
        var ok = JsonDocument.Parse(PluginRuntimeCoordinator.BuildReplyPayload("r1", Id, true, "{\"a\":1}")).RootElement;
        Assert.True(ok.GetProperty("ok").GetBoolean());
        Assert.Equal(1, ok.GetProperty("result").GetProperty("a").GetInt32());
        var error = JsonDocument.Parse(PluginRuntimeCoordinator.BuildReplyPayload("r1", Id, false, errorCode: "stale", errorMessage: "changed")).RootElement;
        Assert.False(error.GetProperty("ok").GetBoolean());
        Assert.Equal("stale", error.GetProperty("error").GetProperty("code").GetString());
        var invalid = JsonDocument.Parse(PluginRuntimeCoordinator.BuildReplyPayload("r1", Id, true, "{not json")).RootElement;
        Assert.Equal(JsonValueKind.Null, invalid.GetProperty("result").ValueKind);
    }

    // ---- call bookkeeping ----

    [Theory]
    [InlineData(PluginCallKind.Import, 15000)]
    [InlineData(PluginCallKind.Export, 15000)]
    [InlineData(PluginCallKind.Lint, 5000)]
    [InlineData(PluginCallKind.Command, 5000)]
    [InlineData(PluginCallKind.Overlay, 5000)]
    public void BeginCall_DeadlineIsPageLimitPlusGrace(PluginCallKind kind, int pageMs)
    {
        var call = Begin(Coordinator(), kind);
        Assert.Equal(_now.AddMilliseconds(pageMs + PluginRuntimeCoordinator.HostGraceMs), call.Deadline);
        Assert.True(Guid.TryParseExact(call.CallId, "D", out _));
    }

    [Fact]
    public void BeginCall_InvalidArguments()
    {
        var c = Coordinator();
        Assert.Equal(PluginCallRefusal.InvalidArguments, c.BeginCall("Bad Id", PluginCallKind.Import, "x").Refusal);
        Assert.Equal(PluginCallRefusal.InvalidArguments, c.BeginCall(Id, PluginCallKind.Import, "Bad Id").Refusal);
    }

    [Fact]
    public void BeginCall_36Outstanding_ThenBusy()
    {
        var c = Coordinator();
        for (var i = 0; i < PluginRuntimeCoordinator.MaxOutstandingCalls; i++) Assert.True(c.BeginCall(Id, PluginCallKind.Lint, "l").Started);
        var refused = c.BeginCall(Id, PluginCallKind.Lint, "l");
        Assert.Equal(PluginCallRefusal.Busy, refused.Refusal);
        Assert.True(c.BeginCall("acme.other", PluginCallKind.Lint, "l").Started);
    }

    [Fact]
    public void Complete_RemovesCall_AndValidates()
    {
        var c = Coordinator();
        var call = Begin(c);
        var completion = c.Complete(Ok(call, "{\"mermaid\":\"graph TD\\nA-->B\",\"suggestedName\":\"flow\"}"))!;
        Assert.True(completion.Ok);
        Assert.Equal("graph TD\nA-->B", completion.Import!.Mermaid);
        Assert.Equal("flow", completion.Import.SuggestedName);
        Assert.False(c.IsOutstanding(call.CallId));
        Assert.Null(c.Complete(Ok(call, "{}"))); // second completion ignored
    }

    [Fact]
    public void Complete_UnknownCall_OrOtherPlugin_IsIgnored()
    {
        var c = Coordinator();
        var call = Begin(c);
        Assert.Null(c.Complete(new PluginResultMessage(Guid.NewGuid().ToString("D"), Id, true, null, null)));
        Assert.Null(c.Complete(new PluginResultMessage(call.CallId, "acme.other", true, null, null)));
        Assert.True(c.IsOutstanding(call.CallId));
        Assert.Null(c.Complete(null));
    }

    [Fact]
    public void Complete_PluginError_IsPassedThrough()
    {
        var c = Coordinator();
        var call = Begin(c);
        var completion = c.Complete(new PluginResultMessage(call.CallId, Id, false, null, new PluginError("plugin-error", "boom")))!;
        Assert.False(completion.Ok);
        Assert.Equal("plugin-error", completion.ErrorCode);
        Assert.Equal("boom", completion.ErrorMessage);
    }

    [Fact]
    public void Timeout_ExpireReturnsOverdueCalls()
    {
        var c = Coordinator();
        var command = Begin(c, PluginCallKind.Command, "run");
        var import = Begin(c, PluginCallKind.Import);
        _now = _now.AddMilliseconds(7000);
        var expired = c.Expire();
        Assert.Equal(command.CallId, Assert.Single(expired).Call.CallId);
        Assert.Equal(PluginHostErrorCodes.Timeout, expired[0].ErrorCode);
        Assert.True(c.IsOutstanding(import.CallId));
        _now = _now.AddMilliseconds(10000);
        Assert.Single(c.Expire());
        Assert.Equal(0, c.OutstandingCount(Id));
    }

    [Fact]
    public void Timeout_LateResultAfterExpiry_IsIgnored()
    {
        var c = Coordinator();
        var call = Begin(c, PluginCallKind.Lint, "l");
        _now = _now.AddSeconds(8);
        c.Expire();
        Assert.Null(c.Complete(Ok(call, "[]")));
    }

    [Fact]
    public void Timeout_BeforeDeadline_NothingExpires()
    {
        var c = Coordinator();
        Begin(c, PluginCallKind.Lint, "l");
        _now = _now.AddMilliseconds(6999);
        Assert.Empty(c.Expire());
    }

    [Fact]
    public void CancelAll_FailsPluginCalls_AndInvocations()
    {
        var c = Coordinator();
        var call = Begin(c, PluginCallKind.Command, "run");
        var other = c.BeginCall("acme.other", PluginCallKind.Lint, "l").Call!;
        Assert.True(c.BeginHostRequest(Id, "r1", "ui.notify"));
        var cancelled = c.CancelAll(Id);
        Assert.Equal(PluginHostErrorCodes.Cancelled, Assert.Single(cancelled).ErrorCode);
        Assert.False(c.IsLiveInvocation(Id, call.InvocationId));
        Assert.True(c.IsOutstanding(other.CallId));
        Assert.False(c.EndHostRequest(Id, "r1"));
    }

    // ---- invocations ----

    [Fact]
    public void Invocation_LiveFor10Seconds_SamePluginOnly()
    {
        var c = Coordinator();
        var id = c.BeginInvocation(Id);
        Assert.True(c.IsLiveInvocation(Id, id));
        Assert.False(c.IsLiveInvocation("acme.other", id));
        Assert.False(c.IsLiveInvocation(Id, "nope"));
        Assert.True(c.IsLiveInvocation(Id, id, _now.AddMilliseconds(9999)));
        Assert.False(c.IsLiveInvocation(Id, id, _now.AddSeconds(10)));
    }

    [Fact]
    public void Invocation_CommandCallsGetOne_OthersDont()
    {
        var c = Coordinator();
        var command = Begin(c, PluginCallKind.Command, "run");
        var lint = Begin(c, PluginCallKind.Lint, "l");
        Assert.True(c.IsLiveInvocation(Id, command.InvocationId));
        Assert.Null(lint.InvocationId);
    }

    [Fact]
    public void Invocation_EndInvocation_Revokes()
    {
        var c = Coordinator();
        var id = c.BeginInvocation(Id);
        c.EndInvocation(id);
        Assert.False(c.IsLiveInvocation(Id, id));
    }

    // ---- host requests ----

    [Fact]
    public void HostRequests_DuplicateRejected_And10SecondExpiry()
    {
        var c = Coordinator();
        Assert.True(c.BeginHostRequest(Id, "r1", "document.getActive"));
        Assert.False(c.BeginHostRequest(Id, "r1", "document.getActive"));
        Assert.True(c.BeginHostRequest("acme.other", "r1", "document.getActive"));
        _now = _now.AddSeconds(10);
        var expired = c.ExpireHostRequests();
        Assert.Equal(2, expired.Count);
        Assert.False(c.EndHostRequest(Id, "r1"));
    }

    [Fact]
    public void HostRequests_EndBeforeExpiry()
    {
        var c = Coordinator();
        c.BeginHostRequest(Id, "r1", "ui.notify");
        Assert.True(c.EndHostRequest(Id, "r1"));
        _now = _now.AddSeconds(20);
        Assert.Empty(c.ExpireHostRequests());
    }

    // ---- faults ----

    [Fact]
    public void Faults_ThreeWithinTenMinutes_Suspend()
    {
        var c = Coordinator();
        Assert.False(c.RecordFault(Id, "timeout"));
        _now = _now.AddMinutes(4);
        Assert.False(c.RecordFault(Id, "crash"));
        _now = _now.AddMinutes(4);
        Assert.True(c.RecordFault(Id, "protocol"));
        Assert.True(c.IsSuspended(Id));
        Assert.Equal(PluginCallRefusal.Suspended, c.BeginCall(Id, PluginCallKind.Command, "run").Refusal);
    }

    [Fact]
    public void Faults_SpreadOverMoreThanTenMinutes_DontSuspend()
    {
        var c = Coordinator();
        c.RecordFault(Id, "timeout");
        _now = _now.AddMinutes(6);
        c.RecordFault(Id, "timeout");
        _now = _now.AddMinutes(6);
        Assert.False(c.RecordFault(Id, "timeout"));
        Assert.Equal(2, c.GetRecentFaults(Id).Count);
    }

    [Fact]
    public void Faults_ResetFaults_Unsuspends()
    {
        var c = Coordinator();
        for (var i = 0; i < 3; i++) c.RecordFault(Id, "crash");
        c.ResetFaults(Id);
        Assert.False(c.IsSuspended(Id));
        Assert.Empty(c.GetRecentFaults(Id));
        Assert.True(c.BeginCall(Id, PluginCallKind.Command, "run").Started);
    }

    [Fact]
    public void Faults_SeededFromState_CountTowardsSuspension()
    {
        var c = Coordinator();
        c.SeedFaults(Id, new[] { new PluginFaultRecord(_now.AddMinutes(-3), "timeout"), new PluginFaultRecord(_now.AddMinutes(-1), "crash") });
        Assert.True(c.RecordFault(Id, "protocol"));
    }

    [Fact]
    public void Faults_ArePerPlugin_AndCodesAreCapped()
    {
        var c = Coordinator();
        for (var i = 0; i < 3; i++) c.RecordFault(Id, new string('x', 100));
        Assert.False(c.IsSuspended("acme.other"));
        Assert.All(c.GetRecentFaults(Id), f => Assert.True(f.Code.Length <= 40));
    }

    // ---- result validation ----

    [Theory]
    [InlineData("graph TD\nA-->B")]
    [InlineData("flowchart LR; A-->B")]
    [InlineData("---\ntitle: x\n---\nsequenceDiagram\nA->>B: hi")]
    [InlineData("%% comment\n%%{init: {}}%%\n\nerDiagram\nA ||--o{ B : has")]
    [InlineData("stateDiagram-v2\n[*] --> A")]
    [InlineData("classDiagram\nclass A")]
    public void Import_MermaidLikeText_HasNoWarning(string mermaid)
    {
        var c = Coordinator();
        var completion = c.Complete(Ok(Begin(c), JsonSerializer.Serialize(new { mermaid })))!;
        Assert.True(completion.Ok);
        Assert.DoesNotContain(PluginRuntimeCoordinator.NotMermaidWarning, completion.Warnings);
    }

    [Theory]
    [InlineData("hello world")]
    [InlineData("<mxfile/>")]
    [InlineData("---\ntitle: only front matter\n---\n")]
    public void Import_NonMermaidText_StillOpens_WithWarning(string mermaid)
    {
        var c = Coordinator();
        var completion = c.Complete(Ok(Begin(c), JsonSerializer.Serialize(new { mermaid })))!;
        Assert.True(completion.Ok);
        Assert.Contains(PluginRuntimeCoordinator.NotMermaidWarning, completion.Warnings);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"mermaid\":\"\"}")]
    [InlineData("{\"mermaid\":5}")]
    [InlineData("[]")]
    [InlineData("null")]
    public void Import_InvalidResult(string value)
    {
        var c = Coordinator();
        var completion = c.Complete(Ok(Begin(c), value))!;
        Assert.False(completion.Ok);
        Assert.Equal("invalid-result", completion.ErrorCode);
    }

    [Fact]
    public void Import_Over2Mb_IsInvalid()
    {
        var c = Coordinator();
        var completion = c.Complete(Ok(Begin(c), JsonSerializer.Serialize(new { mermaid = "graph TD\n" + new string('a', 2 * 1024 * 1024) })))!;
        Assert.False(completion.Ok);
    }

    [Fact]
    public void Import_WarningsAreCappedAndCleaned()
    {
        var c = Coordinator();
        var warnings = Enumerable.Range(0, 30).Select(i => "w\n" + i).Append(new string('x', 400)).ToArray();
        var completion = c.Complete(Ok(Begin(c), JsonSerializer.Serialize(new { mermaid = "graph TD", warnings })))!;
        Assert.Equal(20, completion.Warnings.Count);
        Assert.Equal("w 0", completion.Warnings[0]);
    }

    [Fact]
    public void Export_Utf8Content()
    {
        var c = Coordinator();
        var completion = c.Complete(Ok(Begin(c, PluginCallKind.Export), "{\"content\":\"<mxfile/>\"}"))!;
        Assert.Equal("<mxfile/>", completion.Export!.Text);
        Assert.Null(completion.Export.Bytes);
    }

    [Fact]
    public void Export_Base64Content_IsDecoded()
    {
        var c = Coordinator();
        var completion = c.Complete(Ok(Begin(c, PluginCallKind.Export), "{\"content\":\"AAEC\",\"encoding\":\"base64\"}"))!;
        Assert.Equal(new byte[] { 0, 1, 2 }, completion.Export!.Bytes);
    }

    [Theory]
    [InlineData("{\"content\":\"!!!\",\"encoding\":\"base64\"}")]
    [InlineData("{\"content\":\"x\",\"encoding\":\"utf16\"}")]
    [InlineData("{}")]
    [InlineData("\"text\"")]
    public void Export_Invalid(string value)
    {
        var c = Coordinator();
        Assert.False(c.Complete(Ok(Begin(c, PluginCallKind.Export), value))!.Ok);
    }

    [Fact]
    public void Lint_ReadsValidDiagnostics_DropsInvalid()
    {
        var c = Coordinator();
        var value = "[{\"line\":3,\"column\":2,\"severity\":\"warning\",\"message\":\"m\\nx\",\"code\":\"DC1\"},{\"line\":0,\"severity\":\"error\",\"message\":\"bad\"},{\"line\":1,\"severity\":\"fatal\",\"message\":\"bad\"},{\"line\":1,\"severity\":\"info\"},5]";
        var completion = c.Complete(Ok(Begin(c, PluginCallKind.Lint, "l"), value))!;
        Assert.True(completion.Ok);
        var diagnostic = Assert.Single(completion.Diagnostics!);
        Assert.Equal(new PluginLintDiagnostic(3, 2, PluginLintSeverity.Warning, "m x", "DC1"), diagnostic);
        Assert.Contains(completion.Warnings, w => w.Contains("4 invalid"));
    }

    [Fact]
    public void Lint_ClampedTo200()
    {
        var c = Coordinator();
        var items = Enumerable.Range(1, 250).Select(i => new { line = i, severity = "info", message = "m" });
        var completion = c.Complete(Ok(Begin(c, PluginCallKind.Lint, "l"), JsonSerializer.Serialize(items)))!;
        Assert.Equal(200, completion.Diagnostics!.Count);
        Assert.Contains(PluginRuntimeCoordinator.LintTruncatedWarning, completion.Warnings);
    }

    [Fact]
    public void Lint_NotAList_IsInvalid()
    {
        var c = Coordinator();
        Assert.False(c.Complete(Ok(Begin(c, PluginCallKind.Lint, "l"), "{}"))!.Ok);
    }

    [Fact]
    public void Overlay_ClampedTo500()
    {
        var c = Coordinator();
        var items = Enumerable.Range(0, 600).Select(i => new { target = new { kind = "node", id = "n" + i } });
        var completion = c.Complete(Ok(Begin(c, PluginCallKind.Overlay, "badges"), JsonSerializer.Serialize(items)))!;
        Assert.Equal(500, completion.OverlayCount);
        Assert.Equal(500, JsonDocument.Parse(completion.OverlayJson!).RootElement.GetArrayLength());
        Assert.Contains(PluginRuntimeCoordinator.OverlayTruncatedWarning, completion.Warnings);
    }

    [Fact]
    public void Command_ResultIsIgnored()
    {
        var c = Coordinator();
        var completion = c.Complete(Ok(Begin(c, PluginCallKind.Command, "run"), "{\"anything\":true}"))!;
        Assert.True(completion.Ok);
        Assert.Null(completion.Import);
        Assert.Null(completion.Export);
    }

    [Fact]
    public void RequestContext_WiresInvocationAndNotifyLimiter()
    {
        var c = Coordinator();
        var ctx = c.CreateRequestContext(Id, new[] { "ui.notify" }, "doc");
        Assert.Same(c.NotifyLimiter, ctx.NotifyLimiter);
        Assert.NotNull(ctx.IsLiveInvocation);
        Assert.Equal("doc", ctx.ActiveDocId);
    }
}
