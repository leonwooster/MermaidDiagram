using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services
{
    /// <summary>JSON-RPC 2.0 message parsing and serialization (spec §3.7.2, T13).</summary>
    public class JsonRpcMessageTests
    {
        private static JsonRpcMessage Parse(string line)
        {
            Assert.True(JsonRpcSerializer.TryParse(line, out var message, out var error), error?.Message);
            return message!;
        }

        private static JsonRpcError ParseFails(string line, out JsonRpcId? id)
        {
            Assert.False(JsonRpcSerializer.TryParse(line, out var message, out var error, out id));
            Assert.Null(message);
            return error!;
        }

        private static JsonRpcError ParseFails(string line) => ParseFails(line, out _);

        [Fact]
        public void Request_WithIntegerId_Parses()
        {
            var request = Assert.IsType<JsonRpcRequest>(Parse("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"host/notify\",\"params\":{\"message\":\"hi\"}}"));
            Assert.Equal(JsonRpcId.FromNumber(7), request.Id);
            Assert.Equal("host/notify", request.Method);
            Assert.Equal("hi", request.Params!.Value.GetProperty("message").GetString());
        }

        [Fact]
        public void Request_WithStringId_Parses()
        {
            var request = Assert.IsType<JsonRpcRequest>(Parse("{\"jsonrpc\":\"2.0\",\"id\":\"abc-1\",\"method\":\"m\"}"));
            Assert.True(request.Id.IsString);
            Assert.Equal("abc-1", request.Id.Text);
            Assert.Null(request.Params);
        }

        [Fact]
        public void Request_WithArrayParams_Parses()
        {
            var request = Assert.IsType<JsonRpcRequest>(Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[1,2]}"));
            Assert.Equal(JsonValueKind.Array, request.Params!.Value.ValueKind);
        }

        [Fact]
        public void Notification_HasNoId()
        {
            var notification = Assert.IsType<JsonRpcNotification>(Parse("{\"jsonrpc\":\"2.0\",\"method\":\"host/log\",\"params\":{\"level\":\"info\",\"message\":\"x\"}}"));
            Assert.Equal("host/log", notification.Method);
        }

        [Fact]
        public void SuccessResponse_Parses()
        {
            var response = Assert.IsType<JsonRpcResponse>(Parse("{\"jsonrpc\":\"2.0\",\"id\":3,\"result\":{\"ok\":true}}"));
            Assert.False(response.IsError);
            Assert.True(response.Result!.Value.GetProperty("ok").GetBoolean());
            Assert.Equal(JsonRpcId.FromNumber(3), response.Id);
        }

        [Fact]
        public void NullResult_IsASuccess()
        {
            var response = Assert.IsType<JsonRpcResponse>(Parse("{\"jsonrpc\":\"2.0\",\"id\":3,\"result\":null}"));
            Assert.False(response.IsError);
            Assert.Equal(JsonValueKind.Null, response.Result!.Value.ValueKind);
        }

        [Fact]
        public void ErrorResponse_Parses_WithData()
        {
            var response = Assert.IsType<JsonRpcResponse>(Parse("{\"jsonrpc\":\"2.0\",\"id\":4,\"error\":{\"code\":-32001,\"message\":\"no\",\"data\":{\"why\":\"x\"}}}"));
            Assert.True(response.IsError);
            Assert.Equal(JsonRpcErrorCodes.PermissionDenied, response.Error!.Code);
            Assert.Equal("permission-denied", response.Error.Name);
            Assert.Equal("x", response.Error.Data!.Value.GetProperty("why").GetString());
        }

        [Fact]
        public void ErrorResponse_WithNullId_IsAllowed()
        {
            var response = Assert.IsType<JsonRpcResponse>(Parse("{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32700,\"message\":\"Parse error\"}}"));
            Assert.Null(response.Id);
        }

        [Fact]
        public void ParsedElements_OutliveTheDocument()
        {
            var request = (JsonRpcRequest)Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":{\"a\":[1,2,3]}}");
            System.GC.Collect();
            Assert.Equal(3, request.Params!.Value.GetProperty("a").GetArrayLength());
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("{\"jsonrpc\":\"2.0\",")]
        [InlineData("{'jsonrpc':'2.0'}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"method\":\"m\",}")]
        [InlineData("")]
        [InlineData("   ")]
        public void NotJson_IsParseError(string line)
        {
            Assert.Equal(JsonRpcErrorCodes.ParseError, ParseFails(line).Code);
        }

        [Fact]
        public void Comments_AreNotAllowed()
        {
            Assert.Equal(JsonRpcErrorCodes.ParseError, ParseFails("{\"jsonrpc\":\"2.0\",/*x*/\"method\":\"m\"}").Code);
        }

        [Fact]
        public void Batch_IsRejected_AsInvalidRequest()
        {
            var error = ParseFails("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"},{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"n\"}]");
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, error.Code);
            Assert.Contains("Batch", error.Message);
        }

        [Theory]
        [InlineData("42")]
        [InlineData("\"text\"")]
        [InlineData("null")]
        [InlineData("true")]
        public void NonObject_IsInvalidRequest(string line)
        {
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ParseFails(line).Code);
        }

        [Theory]
        [InlineData("{\"id\":1,\"method\":\"m\"}")]
        [InlineData("{\"jsonrpc\":\"1.0\",\"id\":1,\"method\":\"m\"}")]
        [InlineData("{\"jsonrpc\":2.0,\"id\":1,\"method\":\"m\"}")]
        public void MissingOrWrongVersion_IsInvalidRequest(string line)
        {
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ParseFails(line).Code);
        }

        [Fact]
        public void InvalidRequest_StillReportsTheReadableId()
        {
            var error = ParseFails("{\"jsonrpc\":\"1.0\",\"id\":9,\"method\":\"m\"}", out var id);
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, error.Code);
            Assert.Equal(JsonRpcId.FromNumber(9), id);
        }

        [Theory]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1.5,\"method\":\"m\"}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":{},\"method\":\"m\"}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":[1],\"method\":\"m\"}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":true,\"method\":\"m\"}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1e40,\"method\":\"m\"}")]
        public void BadIdKinds_AreInvalidRequest(string line)
        {
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ParseFails(line).Code);
        }

        [Fact]
        public void NullId_OnARequest_IsInvalid()
        {
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ParseFails("{\"jsonrpc\":\"2.0\",\"id\":null,\"method\":\"m\"}").Code);
        }

        [Theory]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":5}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"\"}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"a\\nb\"}")]
        public void BadMethod_IsInvalidRequest(string line)
        {
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ParseFails(line).Code);
        }

        [Theory]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":5}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":\"x\"}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":null}")]
        public void ScalarParams_AreInvalid(string line)
        {
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ParseFails(line).Code);
        }

        [Theory]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":1,\"error\":{\"code\":1,\"message\":\"x\"}}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"result\":1}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":null,\"result\":1}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":1,\"params\":{}}")]
        public void MalformedResponses_AreInvalid(string line)
        {
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ParseFails(line).Code);
        }

        [Theory]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":\"boom\"}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"message\":\"x\"}}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":\"x\",\"message\":\"x\"}}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":1.5,\"message\":\"x\"}}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":1,\"message\":2}}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":1,\"code\":2,\"message\":\"x\"}}")]
        public void MalformedErrorObjects_AreInvalid(string line)
        {
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ParseFails(line).Code);
        }

        [Fact]
        public void Request_CarryingResult_IsInvalid()
        {
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, ParseFails("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"result\":1}").Code);
        }

        [Fact]
        public void DuplicateProperties_AreInvalid()
        {
            var error = ParseFails("{\"jsonrpc\":\"2.0\",\"id\":1,\"id\":2,\"method\":\"m\"}");
            Assert.Equal(JsonRpcErrorCodes.InvalidRequest, error.Code);
            Assert.Contains("twice", error.Message);
        }

        [Fact]
        public void UnknownMembers_AreIgnored()
        {
            Assert.IsType<JsonRpcNotification>(Parse("{\"jsonrpc\":\"2.0\",\"method\":\"m\",\"x-extra\":1}"));
        }

        [Fact]
        public void DeepNesting_IsRejected()
        {
            var deep = new string('[', 100) + new string(']', 100);
            var error = ParseFails("{\"jsonrpc\":\"2.0\",\"method\":\"m\",\"params\":" + deep + "}");
            Assert.Equal(JsonRpcErrorCodes.ParseError, error.Code);
        }

        [Fact]
        public void LongErrorMessages_AreTruncated()
        {
            var message = new string('e', 5000);
            var response = (JsonRpcResponse)Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-1,\"message\":\"" + message + "\"}}");
            Assert.Equal(JsonRpcSerializer.MaxErrorMessageLength, response.Error!.Message.Length);
        }

        [Fact]
        public void SerializeRequest_IsSingleLine_AndRoundTrips()
        {
            var line = JsonRpcSerializer.SerializeRequest(12, "exporter/export", new { id = "exp", diagram = new { index = 0, type = "flowchart", source = "graph TD\nA-->B" } });
            Assert.DoesNotContain("\n", line);
            var request = Assert.IsType<JsonRpcRequest>(Parse(line));
            Assert.Equal(JsonRpcId.FromNumber(12), request.Id);
            Assert.Equal("graph TD\nA-->B", request.Params!.Value.GetProperty("diagram").GetProperty("source").GetString());
        }

        [Fact]
        public void SerializeRequest_WithoutParams_OmitsThem()
        {
            var line = JsonRpcSerializer.SerializeRequest(1, "shutdown", (JsonElement?)null);
            Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"shutdown\"}", line);
        }

        [Fact]
        public void SerializeNotification_HasNoId()
        {
            var line = JsonRpcSerializer.SerializeNotification("$/cancelRequest", new { id = 5 });
            Assert.Equal("{\"jsonrpc\":\"2.0\",\"method\":\"$/cancelRequest\",\"params\":{\"id\":5}}", line);
        }

        [Fact]
        public void SerializeResult_EchoesStringIds()
        {
            var line = JsonRpcSerializer.SerializeResult(JsonRpcId.FromString("req-9"), new { value = 1 });
            var response = Assert.IsType<JsonRpcResponse>(Parse(line));
            Assert.Equal(JsonRpcId.FromString("req-9"), response.Id);
        }

        [Fact]
        public void SerializeResult_Null_WritesJsonNull()
        {
            Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":null}", JsonRpcSerializer.SerializeResult(2, (JsonElement?)null));
        }

        [Fact]
        public void SerializeError_WithNullId_WritesNull()
        {
            var line = JsonRpcSerializer.SerializeError(null, JsonRpcErrorCodes.ParseError, "Parse error");
            Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32700,\"message\":\"Parse error\"}}", line);
        }

        [Fact]
        public void Serialize_EscapesMarkupAndControlCharacters()
        {
            var line = JsonRpcSerializer.SerializeNotification("host/log", new { message = "<script>\u0001\u2028" });
            Assert.DoesNotContain("<script>", line);
            Assert.False(line.Contains((char)1));
            var notification = (JsonRpcNotification)Parse(line);
            Assert.Equal("<script>\u0001\u2028", notification.Params!.Value.GetProperty("message").GetString());
        }

        [Fact]
        public void Serialize_RoundTripsEveryShape()
        {
            var lines = new[]
            {
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":{\"a\":1}}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"n\"}",
                "{\"jsonrpc\":\"2.0\",\"id\":\"s\",\"result\":[1,2]}",
                "{\"jsonrpc\":\"2.0\",\"id\":3,\"error\":{\"code\":-32601,\"message\":\"nope\"}}"
            };
            foreach (var line in lines)
            {
                Assert.Equal(line, JsonRpcSerializer.Serialize(Parse(line)));
            }
        }

        [Theory]
        [InlineData(JsonRpcErrorCodes.ParseError, "parse-error")]
        [InlineData(JsonRpcErrorCodes.InvalidRequest, "invalid-request")]
        [InlineData(JsonRpcErrorCodes.MethodNotFound, "method-not-found")]
        [InlineData(JsonRpcErrorCodes.InvalidParams, "invalid-params")]
        [InlineData(JsonRpcErrorCodes.InternalError, "internal-error")]
        [InlineData(JsonRpcErrorCodes.PermissionDenied, "permission-denied")]
        [InlineData(JsonRpcErrorCodes.TooLarge, "too-large")]
        [InlineData(JsonRpcErrorCodes.Stale, "stale")]
        [InlineData(JsonRpcErrorCodes.NotAllowed, "not-allowed")]
        [InlineData(JsonRpcErrorCodes.RateLimited, "rate-limited")]
        [InlineData(JsonRpcErrorCodes.NoWorkspace, "no-workspace")]
        [InlineData(JsonRpcErrorCodes.UserDenied, "user-denied")]
        [InlineData(JsonRpcErrorCodes.Timeout, "timeout")]
        public void ErrorCodes_HaveStableNames(int code, string name)
        {
            Assert.Equal(name, JsonRpcErrorCodes.Name(code));
            Assert.True(JsonRpcErrorCodes.IsKnown(code));
        }

        [Fact]
        public void ErrorCodes_MatchTheSpecValues()
        {
            Assert.Equal(-32700, JsonRpcErrorCodes.ParseError);
            Assert.Equal(-32600, JsonRpcErrorCodes.InvalidRequest);
            Assert.Equal(-32601, JsonRpcErrorCodes.MethodNotFound);
            Assert.Equal(-32602, JsonRpcErrorCodes.InvalidParams);
            Assert.Equal(-32603, JsonRpcErrorCodes.InternalError);
            Assert.Equal(-32001, JsonRpcErrorCodes.PermissionDenied);
            Assert.Equal(-32008, JsonRpcErrorCodes.Timeout);
            Assert.Equal("error", JsonRpcErrorCodes.Name(12345));
            Assert.False(JsonRpcErrorCodes.IsKnown(12345));
        }

        [Fact]
        public void Ids_CompareByKindAndValue()
        {
            Assert.Equal(JsonRpcId.FromNumber(1), (JsonRpcId)1L);
            Assert.NotEqual(JsonRpcId.FromNumber(1), JsonRpcId.FromString("1"));
            Assert.Equal(JsonRpcId.FromString("a"), (JsonRpcId)"a");
            Assert.Equal("1", JsonRpcId.FromNumber(1).ToString());
            Assert.Equal("\"a\"", JsonRpcId.FromString("a").ToString());
            Assert.Equal(JsonRpcId.FromNumber(long.MaxValue), ((JsonRpcRequest)Parse("{\"jsonrpc\":\"2.0\",\"id\":9223372036854775807,\"method\":\"m\"}")).Id);
        }
    }
}
