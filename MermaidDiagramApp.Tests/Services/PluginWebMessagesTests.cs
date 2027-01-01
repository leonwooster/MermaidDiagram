using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class PluginWebMessagesTests
{
    private const string Id = "com.mermaiddiagram.drawio-interop";
    private const string CallId = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private static string J(Dictionary<string, object?> fields) => JsonSerializer.Serialize(fields);

    private static Dictionary<string, object?> Msg(string type, params (string Key, object? Value)[] fields)
    {
        var dict = new Dictionary<string, object?> { ["type"] = type };
        foreach (var (key, value) in fields) dict[key] = value;
        return dict;
    }

    private static WebMessage? Parse(Dictionary<string, object?> fields) =>
        WebMessageParser.TryParse(J(fields), out var message) ? message : null;

    // ---- constants ----

    [Theory]
    [InlineData(nameof(WebMessageTypes.PluginRuntimeReady), "pluginRuntimeReady")]
    [InlineData(nameof(WebMessageTypes.PluginActivated), "pluginActivated")]
    [InlineData(nameof(WebMessageTypes.PluginActivationFailed), "pluginActivationFailed")]
    [InlineData(nameof(WebMessageTypes.PluginResult), "pluginResult")]
    [InlineData(nameof(WebMessageTypes.PluginHostRequest), "pluginHostRequest")]
    [InlineData(nameof(WebMessageTypes.PluginFault), "pluginFault")]
    [InlineData(nameof(WebMessageTypes.PluginLog), "pluginLog")]
    [InlineData(nameof(WebMessageTypes.PluginOverlayState), "pluginOverlayState")]
    public void WebMessageTypes_HaveSpecValues(string field, string expected) =>
        Assert.Equal(expected, typeof(WebMessageTypes).GetField(field)!.GetValue(null));

    // ---- runtime ready ----

    [Fact]
    public void RuntimeReady_Protocol1()
    {
        Assert.Equal(1, PluginWebMessages.ReadRuntimeReady(Parse(Msg("pluginRuntimeReady", ("protocol", 1)))));
        Assert.Equal(1, PluginWebMessages.ReadRuntimeReady(J(Msg("pluginRuntimeReady", ("protocol", 1)))));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    [InlineData(null)]
    public void RuntimeReady_OtherProtocol_IsNull(object? protocol) =>
        Assert.Null(PluginWebMessages.ReadRuntimeReady(Parse(Msg("pluginRuntimeReady", ("protocol", protocol)))));

    [Fact]
    public void RuntimeReady_WrongType_IsNull() =>
        Assert.Null(PluginWebMessages.ReadRuntimeReady(Parse(Msg("ready", ("protocol", 1)))));

    // ---- activated ----

    private static string Activated(object? registrations, object? ms = null, string pluginId = Id) =>
        J(Msg("pluginActivated", ("pluginId", pluginId), ("registrations", registrations), ("ms", ms ?? 12)));

    [Fact]
    public void Activated_ReadsRegistrations()
    {
        var message = PluginWebMessages.ReadActivated(Activated(new object[]
        {
            new { kind = "importer", id = "drawio" }, new { kind = "exporter", id = "drawio-svg" }, new { kind = "command", id = "open-web" },
            new { kind = "linter", id = "compat" }, new { kind = "overlay", id = "badges" }, new { kind = "theme", id = "t" }, new { kind = "iconPack", id = "p" },
        }));
        Assert.NotNull(message);
        Assert.Equal(Id, message!.PluginId);
        Assert.Equal(12, message.Ms);
        Assert.Equal(7, message.Registrations.Count);
        Assert.Equal((PluginContributionKind.Importer, "drawio"), message.Registrations[0]);
        Assert.Equal((PluginContributionKind.IconPack, "p"), message.Registrations[6]);
    }

    [Fact]
    public void Activated_NoRegistrations_IsEmpty()
    {
        var message = PluginWebMessages.ReadActivated(J(Msg("pluginActivated", ("pluginId", Id))));
        Assert.Empty(message!.Registrations);
        Assert.Equal(0, message.Ms);
    }

    [Fact]
    public void Activated_140Registrations_Ok_141_Null()
    {
        var ok = Enumerable.Range(0, 140).Select(i => new { kind = "command", id = "c" + i }).ToArray();
        Assert.NotNull(PluginWebMessages.ReadActivated(Activated(ok)));
        var tooMany = Enumerable.Range(0, 141).Select(i => new { kind = "command", id = "c" + i }).ToArray();
        Assert.Null(PluginWebMessages.ReadActivated(Activated(tooMany)));
    }

    [Theory]
    [InlineData("keybinding", "x")]
    [InlineData("Importer", "x")]
    [InlineData("command", "Bad Id")]
    [InlineData("command", "")]
    [InlineData(null, "x")]
    public void Activated_BadRegistration_IsNull(string? kind, string id) =>
        Assert.Null(PluginWebMessages.ReadActivated(Activated(new object[] { new { kind, id } })));

    [Theory]
    [InlineData("not-an-id")]
    [InlineData("UPPER.case")]
    [InlineData("")]
    public void Activated_BadPluginId_IsNull(string pluginId) =>
        Assert.Null(PluginWebMessages.ReadActivated(Activated(Array.Empty<object>(), pluginId: pluginId)));

    [Fact]
    public void Activated_PluginIdOver64_IsNull() =>
        Assert.Null(PluginWebMessages.ReadActivated(Activated(Array.Empty<object>(), pluginId: "a." + new string('b', 63))));

    [Fact]
    public void Activated_NegativeMs_IsNull() =>
        Assert.Null(PluginWebMessages.ReadActivated(Activated(Array.Empty<object>(), -1)));

    [Fact]
    public void Activated_RegistrationsNotArray_IsNull() =>
        Assert.Null(PluginWebMessages.ReadActivated(Activated(new { kind = "command" })));

    [Fact]
    public void Activated_StringWrappedJson_IsAccepted()
    {
        var wrapped = JsonSerializer.Serialize(Activated(Array.Empty<object>()));
        Assert.NotNull(PluginWebMessages.ReadActivated(wrapped));
    }

    // ---- activation failed / fault / log ----

    [Theory]
    [InlineData("timeout")]
    [InlineData("exception")]
    [InlineData("undeclared")]
    [InlineData("protocol")]
    [InlineData("load")]
    public void ActivationFailed_Codes(string code)
    {
        var message = PluginWebMessages.ReadActivationFailed(Parse(Msg("pluginActivationFailed", ("pluginId", Id), ("code", code), ("message", "m"))));
        Assert.Equal(code, message!.Code);
        Assert.Equal("m", message.Message);
    }

    [Fact]
    public void ActivationFailed_UnknownCode_IsNull() =>
        Assert.Null(PluginWebMessages.ReadActivationFailed(Parse(Msg("pluginActivationFailed", ("pluginId", Id), ("code", "crash")))));

    [Fact]
    public void ActivationFailed_MessageCutTo500_AndMissingIsEmpty()
    {
        var cut = PluginWebMessages.ReadActivationFailed(J(Msg("pluginActivationFailed", ("pluginId", Id), ("code", "load"), ("message", new string('m', 900)))));
        Assert.Equal(500, cut!.Message.Length);
        var missing = PluginWebMessages.ReadActivationFailed(J(Msg("pluginActivationFailed", ("pluginId", Id), ("code", "load"))));
        Assert.Equal(string.Empty, missing!.Message);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("protocol")]
    [InlineData("crash")]
    [InlineData("navigation")]
    [InlineData("quota")]
    public void Fault_Codes(string code) =>
        Assert.Equal(code, PluginWebMessages.ReadFault(Parse(Msg("pluginFault", ("pluginId", Id), ("code", code))))!.Code);

    [Theory]
    [InlineData("exception")]
    [InlineData("TIMEOUT")]
    [InlineData(null)]
    public void Fault_BadCode_IsNull(string? code) =>
        Assert.Null(PluginWebMessages.ReadFault(Parse(Msg("pluginFault", ("pluginId", Id), ("code", code)))));

    [Fact]
    public void Fault_WrongType_IsNull() =>
        Assert.Null(PluginWebMessages.ReadFault(Parse(Msg("pluginLog", ("pluginId", Id), ("code", "crash")))));

    [Theory]
    [InlineData("info", PluginLogLevel.Info)]
    [InlineData("warn", PluginLogLevel.Warning)]
    [InlineData("error", PluginLogLevel.Error)]
    public void Log_Levels(string level, PluginLogLevel expected)
    {
        var message = PluginWebMessages.ReadLog(Parse(Msg("pluginLog", ("pluginId", Id), ("level", level), ("message", "hello"))));
        Assert.Equal(expected, message!.Level);
        Assert.Equal("hello", message.Message);
    }

    [Theory]
    [InlineData("debug")]
    [InlineData("warning")]
    [InlineData(null)]
    public void Log_BadLevel_IsNull(string? level) =>
        Assert.Null(PluginWebMessages.ReadLog(Parse(Msg("pluginLog", ("pluginId", Id), ("level", level), ("message", "x")))));

    [Fact]
    public void Log_MessageCutTo500() =>
        Assert.Equal(500, PluginWebMessages.ReadLog(J(Msg("pluginLog", ("pluginId", Id), ("level", "info"), ("message", new string('x', 501)))))!.Message.Length);

    [Fact]
    public void Log_MissingPluginId_IsNull() =>
        Assert.Null(PluginWebMessages.ReadLog(Parse(Msg("pluginLog", ("level", "info"), ("message", "x")))));

    // ---- overlay state ----

    [Fact]
    public void OverlayState_Valid()
    {
        var message = PluginWebMessages.ReadOverlayState(Parse(Msg("pluginOverlayState", ("pluginId", Id), ("overlayId", "badges"), ("diagramIndex", 2), ("count", 500))));
        Assert.Equal(new PluginOverlayStateMessage(Id, "badges", 2, 500), message);
    }

    [Theory]
    [InlineData("badges", -1, 1)]
    [InlineData("badges", 0, 501)]
    [InlineData("badges", 0, -1)]
    [InlineData("Bad Id", 0, 1)]
    public void OverlayState_OutOfRange_IsNull(string overlayId, int index, int count) =>
        Assert.Null(PluginWebMessages.ReadOverlayState(Parse(Msg("pluginOverlayState", ("pluginId", Id), ("overlayId", overlayId), ("diagramIndex", index), ("count", count)))));

    [Fact]
    public void OverlayState_MissingCount_IsNull() =>
        Assert.Null(PluginWebMessages.ReadOverlayState(Parse(Msg("pluginOverlayState", ("pluginId", Id), ("overlayId", "b"), ("diagramIndex", 0)))));

    // ---- result ----

    private static string Result(object? ok, object? value = null, object? error = null, string callId = CallId, bool includeValue = true)
    {
        var fields = Msg("pluginResult", ("callId", callId), ("pluginId", Id), ("ok", ok));
        if (includeValue) fields["value"] = value;
        if (error != null) fields["error"] = error;
        return J(fields);
    }

    [Fact]
    public void Result_Ok_WithObjectValue()
    {
        var message = PluginWebMessages.ReadResult(Result(true, new { mermaid = "graph TD" }));
        Assert.True(message!.Ok);
        Assert.Equal("graph TD", message.Value!.Value.GetProperty("mermaid").GetString());
        Assert.Null(message.Error);
        Assert.Equal(CallId, message.CallId);
    }

    [Fact]
    public void Result_ValueSurvivesAfterParse_IsDetachedClone()
    {
        var message = PluginWebMessages.ReadResult(Result(true, new[] { 1, 2, 3 }));
        GC.Collect();
        Assert.Equal(3, message!.Value!.Value.GetArrayLength());
    }

    [Fact]
    public void Result_Failed_ReadsError()
    {
        var message = PluginWebMessages.ReadResult(Result(false, error: new { code = "timeout", message = "slow" }, includeValue: false));
        Assert.False(message!.Ok);
        Assert.Equal(new PluginError("timeout", "slow"), message.Error);
    }

    [Fact]
    public void Result_FailedWithoutError_GetsPluginError() =>
        Assert.Equal("plugin-error", PluginWebMessages.ReadResult(Result(false, includeValue: false))!.Error!.Code);

    [Fact]
    public void Result_ErrorCodeJunk_IsReplaced_AndMessageCut()
    {
        var message = PluginWebMessages.ReadResult(Result(false, error: new { code = "<script>", message = new string('e', 700) }, includeValue: false));
        Assert.Equal("plugin-error", message!.Error!.Code);
        Assert.Equal(500, message.Error.Message.Length);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("{3f2504e0-4f89-11d3-9a0c-0305e82c3301}")]
    [InlineData("")]
    public void Result_BadCallId_IsNull(string callId) =>
        Assert.Null(PluginWebMessages.ReadResult(Result(true, 1, callId: callId)));

    [Fact]
    public void Result_UppercaseGuid_IsNormalized() =>
        Assert.Equal(CallId, PluginWebMessages.ReadResult(Result(true, 1, callId: CallId.ToUpperInvariant()))!.CallId);

    [Theory]
    [InlineData("true")]
    [InlineData(1)]
    [InlineData(null)]
    public void Result_OkNotBoolean_IsNull(object? ok) =>
        Assert.Null(PluginWebMessages.ReadResult(Result(ok, 1)));

    [Fact]
    public void Result_OversizedMessage_IsRejectedBeforeParsing()
    {
        var huge = "{\"type\":\"pluginResult\",\"value\":\"" + new string('x', PluginWebMessages.MaxLargeMessageLength) + "\"}";
        Assert.Null(PluginWebMessages.ReadResult(huge));
    }

    [Fact]
    public void Result_ValueOver16Mb_IsNull()
    {
        var value = new string('v', PluginWebMessages.MaxResultValueLength);
        Assert.Null(PluginWebMessages.ReadResult(Result(true, value)));
    }

    [Fact]
    public void Result_OkWithoutValue_HasNullValue() =>
        Assert.Null(PluginWebMessages.ReadResult(Result(true, includeValue: false))!.Value);

    // ---- host request ----

    private static string Request(string method = "ui.notify", object? parameters = null, string requestId = "r-1", object? invocationId = null, bool includeParams = true)
    {
        var fields = Msg("pluginHostRequest", ("requestId", requestId), ("pluginId", Id), ("method", method));
        if (includeParams) fields["params"] = parameters ?? new { message = "hi" };
        if (invocationId != null) fields["invocationId"] = invocationId;
        return J(fields);
    }

    [Theory]
    [MemberData(nameof(AllMethods))]
    public void HostRequest_EveryMethodIsAccepted(string method) =>
        Assert.Equal(method, PluginWebMessages.ReadHostRequest(Request(method, new { }))!.Method);

    public static IEnumerable<object[]> AllMethods() => PluginHostMethods.All.Select(m => new object[] { m });

    [Theory]
    [InlineData("fs.readFile")]
    [InlineData("eval")]
    [InlineData("")]
    public void HostRequest_UnknownMethod_IsNull(string method) =>
        Assert.Null(PluginWebMessages.ReadHostRequest(Request(method)));

    [Theory]
    [InlineData("r 1")]
    [InlineData("r/1")]
    [InlineData("")]
    public void HostRequest_BadRequestId_IsNull(string requestId) =>
        Assert.Null(PluginWebMessages.ReadHostRequest(Request(requestId: requestId)));

    [Fact]
    public void HostRequest_RequestIdOver64_IsNull() =>
        Assert.Null(PluginWebMessages.ReadHostRequest(Request(requestId: new string('r', 65))));

    [Fact]
    public void HostRequest_ParamsMissing_IsEmptyObject()
    {
        var message = PluginWebMessages.ReadHostRequest(Request("document.getActive", includeParams: false));
        Assert.Equal(JsonValueKind.Object, message!.Params.ValueKind);
        Assert.Empty(message.Params.EnumerateObject());
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("\"x\"")]
    [InlineData("5")]
    public void HostRequest_ParamsNotObject_IsNull(string paramsJson)
    {
        var json = "{\"type\":\"pluginHostRequest\",\"requestId\":\"r\",\"pluginId\":\"" + Id + "\",\"method\":\"ui.notify\",\"params\":" + paramsJson + "}";
        Assert.Null(PluginWebMessages.ReadHostRequest(json));
    }

    [Fact]
    public void HostRequest_InvocationId_IsRead()
    {
        Assert.Equal(CallId, PluginWebMessages.ReadHostRequest(Request(invocationId: CallId))!.InvocationId);
        Assert.Null(PluginWebMessages.ReadHostRequest(Request())!.InvocationId);
        Assert.Null(PluginWebMessages.ReadHostRequest(Request(invocationId: "bad id")));
        Assert.Null(PluginWebMessages.ReadHostRequest(Request(invocationId: 5)));
    }

    // ---- junk ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"type\":5}")]
    [InlineData("{\"pluginId\":\"a.b\"}")]
    [InlineData("\"plain legacy string\"")]
    public void Junk_EveryReaderReturnsNull(string? json)
    {
        Assert.Null(PluginWebMessages.ReadRuntimeReady(json));
        Assert.Null(PluginWebMessages.ReadActivated(json));
        Assert.Null(PluginWebMessages.ReadActivationFailed(json));
        Assert.Null(PluginWebMessages.ReadResult(json));
        Assert.Null(PluginWebMessages.ReadHostRequest(json));
        Assert.Null(PluginWebMessages.ReadFault(json));
        Assert.Null(PluginWebMessages.ReadLog(json));
        Assert.Null(PluginWebMessages.ReadOverlayState(json));
    }

    [Fact]
    public void NullWebMessage_EveryScalarReaderReturnsNull()
    {
        Assert.Null(PluginWebMessages.ReadRuntimeReady((WebMessage?)null));
        Assert.Null(PluginWebMessages.ReadActivationFailed((WebMessage?)null));
        Assert.Null(PluginWebMessages.ReadFault((WebMessage?)null));
        Assert.Null(PluginWebMessages.ReadLog((WebMessage?)null));
        Assert.Null(PluginWebMessages.ReadOverlayState((WebMessage?)null));
    }

    [Fact]
    public void ReadersRejectOtherPluginTypes()
    {
        var log = J(Msg("pluginLog", ("pluginId", Id), ("level", "info"), ("message", "x")));
        Assert.Null(PluginWebMessages.ReadFault(log));
        Assert.Null(PluginWebMessages.ReadResult(log));
        Assert.Null(PluginWebMessages.ReadHostRequest(log));
        Assert.Null(PluginWebMessages.ReadActivated(log));
    }

    [Theory]
    [InlineData(PluginContributionKind.Importer)]
    [InlineData(PluginContributionKind.Exporter)]
    [InlineData(PluginContributionKind.Linter)]
    [InlineData(PluginContributionKind.Theme)]
    [InlineData(PluginContributionKind.IconPack)]
    [InlineData(PluginContributionKind.Command)]
    [InlineData(PluginContributionKind.Overlay)]
    public void KindNames_RoundTrip(PluginContributionKind kind)
    {
        Assert.True(PluginWebMessages.TryParseKind(PluginWebMessages.KindName(kind), out var parsed));
        Assert.Equal(kind, parsed);
    }
}
