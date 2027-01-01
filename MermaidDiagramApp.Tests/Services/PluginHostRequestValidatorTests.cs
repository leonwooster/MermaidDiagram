using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class PluginHostRequestValidatorTests
{
    private const string Id = "acme.sample";
    private const string Doc = "doc-1";

    private static readonly string[] AllPermissions =
    {
        "document.read", "document.write", "clipboard.write", "ui.notify", "ui.theme", "ui.iconPack", "storage", "host.drawio",
    };

    private DateTimeOffset _now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static JsonElement P(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string J(object value) => JsonSerializer.Serialize(value);

    private PluginHostRequestContext Ctx(string[]? granted = null, string? activeDoc = Doc, string? invocation = null,
        Func<string, bool>? live = null, PluginNotifyRateLimiter? limiter = null, Func<string, int, string?>? source = null) =>
        new(Id, granted ?? AllPermissions, activeDoc, invocation, live, limiter, source);

    private PluginHostValidationResult V(string method, string json, PluginHostRequestContext? ctx = null) =>
        PluginHostRequestValidator.Validate(method, P(json), ctx ?? Ctx());

    // ---- method / permission matrix ----

    [Theory]
    [InlineData("fs.read")]
    [InlineData("document.delete")]
    [InlineData("")]
    [InlineData("UI.NOTIFY")]
    public void UnknownMethod(string method) =>
        Assert.Equal(PluginHostErrorCodes.UnknownMethod, V(method, "{}").ErrorCode);

    [Fact]
    public void NullMethod_IsUnknown() =>
        Assert.Equal(PluginHostErrorCodes.UnknownMethod, PluginHostRequestValidator.Validate(null, P("{}"), Ctx()).ErrorCode);

    public static IEnumerable<object[]> MethodPermissions() => new[]
    {
        new object[] { "ui.notify", "ui.notify", "{\"message\":\"hi\"}" },
        new object[] { "document.getActive", "document.read", "{}" },
        new object[] { "document.replaceDiagram", "document.write", "{\"docId\":\"doc-1\",\"diagramIndex\":0,\"expectedSource\":\"a\",\"newSource\":\"b\"}" },
        new object[] { "document.insertDiagram", "document.write", "{\"docId\":\"doc-1\",\"source\":\"graph TD\"}" },
        new object[] { "document.openNew", "document.write", "{\"source\":\"graph TD\"}" },
        new object[] { "clipboard.writeText", "clipboard.write", "{\"text\":\"t\"}" },
        new object[] { "storage.get", "storage", "{\"key\":\"k\"}" },
        new object[] { "storage.set", "storage", "{\"key\":\"k\",\"value\":1}" },
        new object[] { "storage.delete", "storage", "{\"key\":\"k\"}" },
        new object[] { "host.invoke", "host.drawio", "{\"service\":\"drawio\",\"method\":\"export\",\"params\":{}}" },
        new object[] { "theme.register", "ui.theme", "{\"id\":\"dark-blue\"}" },
        new object[] { "iconPack.register", "ui.iconPack", "{\"id\":\"p\",\"label\":\"P\",\"icons\":[{\"name\":\"a\",\"svg\":\"<svg/>\"}]}" },
    };

    [Theory]
    [MemberData(nameof(MethodPermissions))]
    public void Method_WithPermission_IsValid(string method, string permission, string json)
    {
        var result = V(method, json, Ctx(invocation: "inv-1", live: _ => true));
        Assert.True(result.IsValid, $"{method} ({permission}): {result.ErrorCode} {result.ErrorMessage}");
        Assert.Equal(method, result.Request!.Method);
    }

    [Theory]
    [MemberData(nameof(MethodPermissions))]
    public void Method_WithoutPermission_IsDenied(string method, string permission, string json)
    {
        var granted = AllPermissions.Where(p => p != permission).ToArray();
        var result = V(method, json, Ctx(granted, invocation: "inv-1", live: _ => true));
        Assert.False(result.IsValid);
        Assert.Equal(PluginHostErrorCodes.PermissionDenied, result.ErrorCode);
        Assert.Contains(permission, result.ErrorMessage);
    }

    [Fact]
    public void PermissionIsCheckedBeforeParams()
    {
        var result = V("document.replaceDiagram", "{}", Ctx(Array.Empty<string>()));
        Assert.Equal(PluginHostErrorCodes.PermissionDenied, result.ErrorCode);
    }

    [Fact]
    public void ParamsMustBeAnObject()
    {
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.getActive", "[]").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.getActive", "\"x\"").ErrorCode);
    }

    [Fact]
    public void NullParams_TreatedAsEmptyObject() =>
        Assert.True(V("document.getActive", "null").IsValid);

    // ---- ui.notify ----

    [Fact]
    public void Notify_ParsesToneAndTrims()
    {
        var request = Assert.IsType<PluginNotifyRequest>(V("ui.notify", "{\"message\":\"  Done \\n now \",\"tone\":\"success\"}").Request);
        Assert.Equal("Done   now", request.Message);
        Assert.Equal(PluginNotifyTone.Success, request.Tone);
    }

    [Fact]
    public void Notify_DefaultToneIsInfo() =>
        Assert.Equal(PluginNotifyTone.Info, ((PluginNotifyRequest)V("ui.notify", "{\"message\":\"x\"}").Request!).Tone);

    [Theory]
    [InlineData("{\"message\":\"x\",\"tone\":\"loud\"}")]
    [InlineData("{\"message\":\"x\",\"tone\":3}")]
    [InlineData("{\"message\":\"\"}")]
    [InlineData("{\"message\":\"   \"}")]
    [InlineData("{}")]
    [InlineData("{\"message\":42}")]
    public void Notify_InvalidParams(string json) =>
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("ui.notify", json).ErrorCode);

    [Fact]
    public void Notify_Over300Chars_TooLarge()
    {
        Assert.True(V("ui.notify", J(new { message = new string('m', 300) })).IsValid);
        Assert.Equal(PluginHostErrorCodes.TooLarge, V("ui.notify", J(new { message = new string('m', 301) })).ErrorCode);
    }

    [Fact]
    public void Notify_RateLimit_5Per10Seconds()
    {
        var limiter = new PluginNotifyRateLimiter(() => _now);
        var ctx = Ctx(limiter: limiter);
        for (var i = 0; i < 5; i++) Assert.True(V("ui.notify", "{\"message\":\"x\"}", ctx).IsValid);
        Assert.Equal(PluginHostErrorCodes.RateLimited, V("ui.notify", "{\"message\":\"x\"}", ctx).ErrorCode);
        _now = _now.AddSeconds(2);
        Assert.True(V("ui.notify", "{\"message\":\"x\"}", ctx).IsValid);
        Assert.Equal(PluginHostErrorCodes.RateLimited, V("ui.notify", "{\"message\":\"x\"}", ctx).ErrorCode);
    }

    [Fact]
    public void Notify_RateLimit_IsPerPlugin()
    {
        var limiter = new PluginNotifyRateLimiter(() => _now);
        for (var i = 0; i < 6; i++) V("ui.notify", "{\"message\":\"x\"}", Ctx(limiter: limiter));
        var other = new PluginHostRequestContext("acme.other", AllPermissions, Doc, NotifyLimiter: limiter);
        Assert.True(PluginHostRequestValidator.Validate("ui.notify", P("{\"message\":\"x\"}"), other).IsValid);
    }

    // ---- document.replaceDiagram (T8) ----

    private static string Replace(string docId = Doc, object? index = null, string expected = "graph TD\nA", string newSource = "graph TD\nB") =>
        J(new Dictionary<string, object?> { ["docId"] = docId, ["diagramIndex"] = index ?? 0, ["expectedSource"] = expected, ["newSource"] = newSource });

    [Fact]
    public void Replace_Valid_CarriesAllFields()
    {
        var request = Assert.IsType<PluginReplaceDiagramRequest>(V("document.replaceDiagram", Replace(index: 2)).Request);
        Assert.Equal(Doc, request.DocId);
        Assert.Equal(2, request.DiagramIndex);
        Assert.Equal("graph TD\nA", request.ExpectedSource);
        Assert.Equal("graph TD\nB", request.NewSource);
    }

    [Fact]
    public void Replace_NotActiveDoc_IsNotAllowed() =>
        Assert.Equal(PluginHostErrorCodes.NotAllowed, V("document.replaceDiagram", Replace(docId: "doc-2")).ErrorCode);

    [Fact]
    public void Replace_NoActiveDoc_IsNotAllowed() =>
        Assert.Equal(PluginHostErrorCodes.NotAllowed, V("document.replaceDiagram", Replace(), Ctx(activeDoc: null)).ErrorCode);

    [Theory]
    [InlineData(-1)]
    [InlineData(10001)]
    [InlineData(1.5)]
    [InlineData("0")]
    public void Replace_BadIndex_IsInvalid(object index) =>
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.replaceDiagram", Replace(index: index)).ErrorCode);

    [Fact]
    public void Replace_MissingFields_AreInvalid()
    {
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.replaceDiagram", "{\"docId\":\"doc-1\",\"diagramIndex\":0,\"newSource\":\"b\"}").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.replaceDiagram", "{\"docId\":\"doc-1\",\"diagramIndex\":0,\"expectedSource\":\"a\"}").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.replaceDiagram", "{\"diagramIndex\":0,\"expectedSource\":\"a\",\"newSource\":\"b\"}").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.replaceDiagram", Replace(newSource: "  ")).ErrorCode);
    }

    [Fact]
    public void Replace_Over2Mb_IsTooLarge()
    {
        var big = new string('x', PluginHostRequestValidator.MaxTextLength + 1);
        Assert.Equal(PluginHostErrorCodes.TooLarge, V("document.replaceDiagram", Replace(newSource: big)).ErrorCode);
        Assert.Equal(PluginHostErrorCodes.TooLarge, V("document.replaceDiagram", Replace(expected: big)).ErrorCode);
    }

    [Fact]
    public void Replace_StaleSource_IsStale()
    {
        var ctx = Ctx(source: (doc, index) => "graph TD\nCHANGED");
        var result = V("document.replaceDiagram", Replace(), ctx);
        Assert.Equal(PluginHostErrorCodes.Stale, result.ErrorCode);
        Assert.Equal("The diagram changed. Try again.", result.ErrorMessage);
    }

    [Fact]
    public void Replace_MatchingSource_IsValid()
    {
        var ctx = Ctx(source: (doc, index) => doc == Doc && index == 0 ? "graph TD\nA" : null);
        Assert.True(V("document.replaceDiagram", Replace(), ctx).IsValid);
    }

    [Fact]
    public void Replace_SourceComparisonIsOrdinal_WhitespaceMatters()
    {
        var ctx = Ctx(source: (_, _) => "graph TD\nA ");
        Assert.Equal(PluginHostErrorCodes.Stale, V("document.replaceDiagram", Replace(), ctx).ErrorCode);
    }

    [Fact]
    public void Replace_DiagramMissing_IsInvalid()
    {
        var ctx = Ctx(source: (_, _) => null);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.replaceDiagram", Replace(index: 9), ctx).ErrorCode);
    }

    // ---- insert / openNew ----

    [Theory]
    [InlineData("caret", PluginInsertPosition.Caret)]
    [InlineData("end", PluginInsertPosition.End)]
    public void Insert_Positions(string at, PluginInsertPosition expected)
    {
        var request = Assert.IsType<PluginInsertDiagramRequest>(V("document.insertDiagram", J(new { docId = Doc, source = "graph TD", at })).Request);
        Assert.Equal(expected, request.At);
    }

    [Fact]
    public void Insert_BadPosition_And_OtherDoc()
    {
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.insertDiagram", J(new { docId = Doc, source = "x", at = "start" })).ErrorCode);
        Assert.Equal(PluginHostErrorCodes.NotAllowed, V("document.insertDiagram", J(new { docId = "other", source = "x" })).ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.insertDiagram", J(new { docId = Doc, source = "" })).ErrorCode);
    }

    [Theory]
    [InlineData("My Diagram", "My Diagram.mmd")]
    [InlineData("diagram.mmd", "diagram.mmd")]
    [InlineData("../../etc/passwd", "etcpasswd.mmd")]
    [InlineData("a<b>c:d|e?f*g\"h", "abcdefgh.mmd")]
    [InlineData("...", "Imported.mmd")]
    [InlineData("", "Imported.mmd")]
    [InlineData(null, "Imported.mmd")]
    [InlineData("con", "_con.mmd")]
    [InlineData("flow.drawio", "flow.drawio.mmd")]
    [InlineData("tab\tname", "tabname.mmd")]
    public void OpenNew_SanitizesName(string? suggested, string expected) =>
        Assert.Equal(expected, PluginHostRequestValidator.SanitizeDocumentName(suggested));

    [Fact]
    public void OpenNew_Valid()
    {
        var request = Assert.IsType<PluginOpenNewDocumentRequest>(V("document.openNew", J(new { source = "graph TD", suggestedName = "flow" })).Request);
        Assert.Equal("flow.mmd", request.FileName);
        Assert.Equal("graph TD", request.Source);
    }

    [Fact]
    public void OpenNew_Limits()
    {
        Assert.Equal(PluginHostErrorCodes.TooLarge, V("document.openNew", J(new { source = "x", suggestedName = new string('n', 101) })).ErrorCode);
        Assert.Equal(PluginHostErrorCodes.TooLarge, V("document.openNew", J(new { source = new string('x', PluginHostRequestValidator.MaxTextLength + 1) })).ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.openNew", "{}").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("document.openNew", "{\"source\":\"x\",\"suggestedName\":5}").ErrorCode);
    }

    [Fact]
    public void OpenNew_DoesNotNeedActiveDoc() =>
        Assert.True(V("document.openNew", "{\"source\":\"graph TD\"}", Ctx(activeDoc: null)).IsValid);

    // ---- clipboard (T7 invocation tokens) ----

    [Fact]
    public void Clipboard_WithoutInvocation_IsNotAllowed() =>
        Assert.Equal(PluginHostErrorCodes.NotAllowed, V("clipboard.writeText", "{\"text\":\"t\"}", Ctx(live: _ => true)).ErrorCode);

    [Fact]
    public void Clipboard_DeadInvocation_IsNotAllowed() =>
        Assert.Equal(PluginHostErrorCodes.NotAllowed, V("clipboard.writeText", "{\"text\":\"t\"}", Ctx(invocation: "inv-1", live: _ => false)).ErrorCode);

    [Fact]
    public void Clipboard_NoLivenessCheck_IsNotAllowed() =>
        Assert.Equal(PluginHostErrorCodes.NotAllowed, V("clipboard.writeText", "{\"text\":\"t\"}", Ctx(invocation: "inv-1")).ErrorCode);

    [Fact]
    public void Clipboard_LiveInvocation_PassesTokenThrough()
    {
        string? checkedId = null;
        var result = V("clipboard.writeText", "{\"text\":\"copy me\"}", Ctx(invocation: "inv-9", live: id => { checkedId = id; return true; }));
        var request = Assert.IsType<PluginClipboardWriteRequest>(result.Request);
        Assert.Equal("copy me", request.Text);
        Assert.Equal("inv-9", checkedId);
    }

    [Fact]
    public void Clipboard_WithCoordinatorTokens_ExpiresAfter10Seconds()
    {
        var coordinator = new PluginRuntimeCoordinator(() => _now);
        var invocation = coordinator.BeginInvocation(Id);
        var ctx = coordinator.CreateRequestContext(Id, AllPermissions, Doc, invocation);
        Assert.True(PluginHostRequestValidator.Validate("clipboard.writeText", P("{\"text\":\"t\"}"), ctx).IsValid);
        _now = _now.AddSeconds(10);
        Assert.Equal(PluginHostErrorCodes.NotAllowed, PluginHostRequestValidator.Validate("clipboard.writeText", P("{\"text\":\"t\"}"), ctx).ErrorCode);
    }

    [Fact]
    public void Clipboard_TokenOfAnotherPlugin_IsNotAllowed()
    {
        var coordinator = new PluginRuntimeCoordinator(() => _now);
        var invocation = coordinator.BeginInvocation("acme.other");
        var ctx = coordinator.CreateRequestContext(Id, AllPermissions, Doc, invocation);
        Assert.Equal(PluginHostErrorCodes.NotAllowed, PluginHostRequestValidator.Validate("clipboard.writeText", P("{\"text\":\"t\"}"), ctx).ErrorCode);
    }

    [Fact]
    public void Clipboard_Over2Mb_IsTooLarge() =>
        Assert.Equal(PluginHostErrorCodes.TooLarge,
            V("clipboard.writeText", J(new { text = new string('t', PluginHostRequestValidator.MaxTextLength + 1) }), Ctx(invocation: "i", live: _ => true)).ErrorCode);

    // ---- storage ----

    [Fact]
    public void Storage_Set_KeepsRawJsonValue()
    {
        var request = Assert.IsType<PluginStorageSetRequest>(V("storage.set", "{\"key\":\"k\",\"value\":{\"a\":[1,true]}}").Request);
        Assert.Equal("{\"a\":[1,true]}", request.ValueJson);
    }

    [Fact]
    public void Storage_Limits()
    {
        Assert.Equal(PluginHostErrorCodes.TooLarge, V("storage.get", J(new { key = new string('k', 101) })).ErrorCode);
        Assert.Equal(PluginHostErrorCodes.TooLarge, V("storage.set", J(new { key = "k", value = new string('v', 16 * 1024) })).ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("storage.set", "{\"key\":\"k\"}").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("storage.delete", "{\"key\":\"\"}").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("storage.get", "{\"key\":\"a\\u0000b\"}").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("storage.get", "{\"key\":5}").ErrorCode);
    }

    [Fact]
    public void Storage_SetNullValue_IsAllowed() =>
        Assert.Equal("null", ((PluginStorageSetRequest)V("storage.set", "{\"key\":\"k\",\"value\":null}").Request!).ValueJson);

    // ---- host.invoke ----

    [Fact]
    public void HostInvoke_Valid_CarriesServiceMethodAndParams()
    {
        var request = Assert.IsType<PluginHostInvokeRequest>(V("host.invoke", "{\"service\":\"drawio\",\"method\":\"toDrawio\",\"params\":{\"source\":\"graph TD\"}}").Request);
        Assert.Equal("drawio", request.Service);
        Assert.Equal("toDrawio", request.ServiceMethod);
        Assert.Equal("{\"source\":\"graph TD\"}", request.ParamsJson);
    }

    [Fact]
    public void HostInvoke_UnknownService() =>
        Assert.Equal(PluginHostErrorCodes.UnknownService, V("host.invoke", "{\"service\":\"shell\",\"method\":\"run\"}").ErrorCode);

    [Fact]
    public void HostInvoke_NeedsServicePermission() =>
        Assert.Equal(PluginHostErrorCodes.PermissionDenied,
            V("host.invoke", "{\"service\":\"drawio\",\"method\":\"x\"}", Ctx(new[] { "document.read" })).ErrorCode);

    [Theory]
    [InlineData("{\"service\":\"drawio\"}")]
    [InlineData("{\"service\":\"drawio\",\"method\":\"\"}")]
    [InlineData("{\"service\":\"drawio\",\"method\":\"a b\"}")]
    [InlineData("{\"service\":\"drawio\",\"method\":\"x\",\"params\":[]}")]
    [InlineData("{\"method\":\"x\"}")]
    [InlineData("{\"service\":\"Draw IO\",\"method\":\"x\"}")]
    public void HostInvoke_InvalidParams(string json) =>
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("host.invoke", json).ErrorCode);

    [Fact]
    public void HostInvoke_CustomServiceRegistry()
    {
        var ctx = new PluginHostRequestContext(Id, new[] { "host.extra" }, Doc, KnownServices: new[] { "extra" });
        Assert.True(PluginHostRequestValidator.Validate("host.invoke", P("{\"service\":\"extra\",\"method\":\"m\"}"), ctx).IsValid);
        Assert.Equal(PluginHostErrorCodes.UnknownService,
            PluginHostRequestValidator.Validate("host.invoke", P("{\"service\":\"drawio\",\"method\":\"m\"}"), ctx).ErrorCode);
    }

    // ---- theme / icon pack ----

    [Fact]
    public void Theme_RequiresContributionIdShape()
    {
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("theme.register", "{\"id\":\"Dark Blue\"}").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("theme.register", "{}").ErrorCode);
        Assert.Equal("ocean", ((PluginThemeRegisterRequest)V("theme.register", "{\"id\":\"ocean\",\"mode\":\"dark\"}").Request!).ThemeId);
    }

    [Fact]
    public void Theme_Over64Kb_IsTooLarge() =>
        Assert.Equal(PluginHostErrorCodes.TooLarge, V("theme.register", J(new { id = "big", pad = new string('p', 64 * 1024) })).ErrorCode);

    [Fact]
    public void IconPack_Valid_KeepsKeywordsWithinCaps()
    {
        var json = J(new
        {
            id = "shapes",
            label = " Shapes ",
            icons = new[] { new { name = "circle", svg = "<svg/>", keywords = Enumerable.Range(0, 20).Select(i => "k" + i).Append("").ToArray() } },
        });
        var request = Assert.IsType<PluginIconPackRegisterRequest>(V("iconPack.register", json).Request);
        Assert.Equal("Shapes", request.Label);
        Assert.Equal(16, request.Icons[0].Keywords.Count);
    }

    [Fact]
    public void IconPack_Over500Icons_IsTooLarge()
    {
        var icons = Enumerable.Range(0, 501).Select(i => new { name = "i" + i, svg = "<svg/>" }).ToArray();
        Assert.Equal(PluginHostErrorCodes.TooLarge, V("iconPack.register", J(new { id = "p", label = "P", icons })).ErrorCode);
    }

    [Theory]
    [InlineData("{\"id\":\"p\",\"label\":\"P\",\"icons\":[]}")]
    [InlineData("{\"id\":\"p\",\"label\":\"P\",\"icons\":[{\"name\":\"A B\",\"svg\":\"<svg/>\"}]}")]
    [InlineData("{\"id\":\"p\",\"label\":\"P\",\"icons\":[{\"name\":\"a\",\"svg\":\"<svg/>\"},{\"name\":\"a\",\"svg\":\"<svg/>\"}]}")]
    [InlineData("{\"id\":\"p\",\"label\":\"P\",\"icons\":[{\"name\":\"a\"}]}")]
    [InlineData("{\"id\":\"p\",\"label\":\"\",\"icons\":[{\"name\":\"a\",\"svg\":\"<svg/>\"}]}")]
    [InlineData("{\"id\":\"P!\",\"label\":\"P\",\"icons\":[{\"name\":\"a\",\"svg\":\"<svg/>\"}]}")]
    [InlineData("{\"id\":\"p\",\"label\":\"P\",\"icons\":{}}")]
    [InlineData("{\"id\":\"p\",\"label\":\"P\",\"icons\":[{\"name\":\"a\",\"svg\":\"<svg/>\",\"keywords\":[1]}]}")]
    public void IconPack_InvalidParams(string json) =>
        Assert.Equal(PluginHostErrorCodes.InvalidParams, V("iconPack.register", json).ErrorCode);

    [Fact]
    public void IconPack_SvgOver64Kb_IsTooLarge() =>
        Assert.Equal(PluginHostErrorCodes.TooLarge,
            V("iconPack.register", J(new { id = "p", label = "P", icons = new[] { new { name = "a", svg = new string('s', 64 * 1024 + 1) } } })).ErrorCode);

    // ---- tables ----

    [Fact]
    public void MethodTable_HasTwelveMethods_EachWithAKnownPermission()
    {
        Assert.Equal(12, PluginHostMethods.All.Count);
        foreach (var method in PluginHostMethods.All.Where(m => m != PluginHostMethods.HostInvoke))
        {
            Assert.True(PluginPermissionCatalog.IsKnown(PluginHostMethods.RequiredPermission(method)!), method);
        }
        Assert.Null(PluginHostMethods.RequiredPermission(PluginHostMethods.HostInvoke));
    }

    [Fact]
    public void ErrorCodes_MatchSpec() =>
        Assert.Equal(
            new[] { "permission-denied", "invalid-params", "too-large", "stale", "not-allowed", "rate-limited", "unknown-method", "unknown-service", "host-error", "timeout", "busy", "cancelled" },
            PluginHostErrorCodes.All);

    [Fact]
    public void NeverThrows_OnUndefinedElement()
    {
        var result = PluginHostRequestValidator.Validate("document.getActive", default, Ctx());
        Assert.True(result.IsValid);
    }
}
