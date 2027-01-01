using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services
{
    /// <summary>
    /// Host mediation of sidecar requests (spec §3.7.2/§3.7.3): permission gates, workspace
    /// containment and write confirmation (T15), httpFetch SSRF vectors (T14), declared-only secrets
    /// with per-session approval, log/notify caps and redaction (T16).
    /// </summary>
    public class SidecarPermissionMediatorTests
    {
        private sealed class FakeServices : ISidecarHostServices
        {
            public string? WorkspaceFolder { get; set; } = FakeSidecar.Workspace;
            public HashSet<string> UnsavedOpen { get; } = new(StringComparer.Ordinal);
            public bool ConfirmResult { get; set; } = true;
            public List<(string Plugin, string Path, long Size)> Confirmations { get; } = new();
            public List<(string Method, JsonElement? Params)> DocumentCalls { get; } = new();
            public HashSet<string> LiveInvocations { get; } = new(StringComparer.Ordinal);
            public List<string> Copied { get; } = new();
            public List<(string Level, string Message)> Notifications { get; } = new();
            public List<(string Level, string Message)> Logs { get; } = new();
            public bool ApproveResult { get; set; } = true;
            public int ApproveCount { get; private set; }
            public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);
            public List<SidecarHttpRequest> Fetches { get; } = new();
            public Func<SidecarHttpRequest, SidecarHttpResponse> Fetch { get; set; } =
                _ => new SidecarHttpResponse(200, new Dictionary<string, string> { ["Content-Type"] = "text/plain", ["Set-Cookie"] = "s=1", ["X-Secret"] = "x" }, "body");

            public bool IsOpenWithUnsavedChanges(string fullPath) => UnsavedOpen.Contains(FakeSidecarFileSystem.Key(fullPath));

            public Task<bool> ConfirmWorkspaceWriteAsync(string pluginName, string displayPath, long sizeBytes, CancellationToken cancellationToken)
            {
                Confirmations.Add((pluginName, displayPath, sizeBytes));
                return Task.FromResult(ConfirmResult);
            }

            public Task<SidecarHostReply> HandleDocumentRequestAsync(string pluginId, string method, JsonElement? parameters, CancellationToken cancellationToken)
            {
                DocumentCalls.Add((method, parameters));
                return Task.FromResult(SidecarHostReply.Ok(new { method }));
            }

            public bool IsLiveInvocation(string pluginId, string invocationId) => LiveInvocations.Contains(invocationId);

            public Task<bool> CopyTextAsync(string text, CancellationToken cancellationToken)
            {
                Copied.Add(text);
                return Task.FromResult(true);
            }

            public void Notify(string pluginId, string pluginName, string level, string message) => Notifications.Add((level, message));
            public void Log(string pluginId, string level, string message) => Logs.Add((level, message));

            public Task<bool> ApproveSecretAsync(string pluginId, string pluginName, string secretLabel, CancellationToken cancellationToken)
            {
                ApproveCount++;
                return Task.FromResult(ApproveResult);
            }

            public string? GetSecret(string pluginId, string secretName) => Secrets.TryGetValue(pluginId + "/" + secretName, out var v) ? v : null;

            public Task<SidecarHttpResponse> FetchAsync(SidecarHttpRequest request, CancellationToken cancellationToken)
            {
                Fetches.Add(request);
                return Task.FromResult(Fetch(request));
            }
        }

        private sealed class Fixture
        {
            public Fixture(IReadOnlyCollection<string>? granted = null, PluginState state = PluginState.Enabled, PluginManifest? manifest = null)
            {
                Descriptor = FakeSidecar.Descriptor(manifest, state);
                Granted = granted ?? FakeSidecar.AllSidecarPermissions;
                Mediator = new SidecarPermissionMediator(
                    id => id == FakeSidecar.PluginId ? new SidecarPluginContext(Descriptor, Granted) : null,
                    Services, Files, () => Clock);
            }

            public PluginDescriptor Descriptor { get; }
            public IReadOnlyCollection<string> Granted { get; }
            public FakeServices Services { get; } = new();
            public FakeSidecarFileSystem Files { get; } = new FakeSidecarFileSystem().AddFolder(FakeSidecar.Workspace);
            public DateTimeOffset Clock { get; set; } = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
            public SidecarPermissionMediator Mediator { get; }

            public string WorkspaceFile(string relative) => Path.Combine(FakeSidecar.Workspace, relative.Replace('/', Path.DirectorySeparatorChar));

            public Task<SidecarHostReply> Call(string method, object? parameters, string pluginId = FakeSidecar.PluginId) =>
                Mediator.HandleRequestAsync(pluginId, new JsonRpcRequest(JsonRpcId.FromNumber(1), method, JsonRpcSerializer.ToElement(parameters)), CancellationToken.None);

            public void Log(object parameters) =>
                Mediator.HandleNotification(FakeSidecar.PluginId, new JsonRpcNotification("host/log", JsonRpcSerializer.ToElement(parameters)));
        }

        private static void AssertError(SidecarHostReply reply, int code)
        {
            Assert.NotNull(reply.Error);
            Assert.Equal(code, reply.Error!.Code);
        }

        #region Dispatch and permissions

        [Fact]
        public async Task UnknownMethods_AreMethodNotFound()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/deleteEverything", new { }), JsonRpcErrorCodes.MethodNotFound);
            AssertError(await f.Call("importer/import", new { }), JsonRpcErrorCodes.MethodNotFound);
        }

        [Fact]
        public async Task UnknownPlugins_AreNotAllowed()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/notify", new { message = "x" }, pluginId: "com.other.plugin"), JsonRpcErrorCodes.NotAllowed);
        }

        [Theory]
        [InlineData(PluginState.Disabled)]
        [InlineData(PluginState.Suspended)]
        [InlineData(PluginState.BlockedByStorePolicy)]
        public async Task PluginsThatMayNotRun_AreNotAllowed(PluginState state)
        {
            var f = new Fixture(state: state);
            AssertError(await f.Call("host/notify", new { message = "x" }), JsonRpcErrorCodes.NotAllowed);
            Assert.Empty(f.Services.Notifications);
        }

        [Theory]
        [InlineData("host/getActiveDocument", "document.read")]
        [InlineData("host/replaceDiagram", "document.write")]
        [InlineData("host/insertDiagram", "document.write")]
        [InlineData("host/openNewDocument", "document.write")]
        [InlineData("host/copyText", "clipboard.write")]
        [InlineData("host/readWorkspaceFile", "fs.workspace.read")]
        [InlineData("host/writeWorkspaceFile", "fs.workspace.write")]
        [InlineData("host/httpFetch", "network.mediated")]
        [InlineData("host/getSecret", "secrets")]
        public async Task EveryGatedMethod_NeedsItsGrantedPermission(string method, string permission)
        {
            var f = new Fixture(granted: FakeSidecar.AllSidecarPermissions.Where(p => p != permission).ToArray());
            var reply = await f.Call(method, new { relativePath = "a.txt", url = "https://example.com/", name = "api-token", invocationId = "i", text = "t" });
            AssertError(reply, JsonRpcErrorCodes.PermissionDenied);
            Assert.Contains(permission, reply.Error!.Message);
            Assert.Empty(f.Services.DocumentCalls);
            Assert.Empty(f.Services.Fetches);
            Assert.Equal(0, f.Services.ApproveCount);
        }

        [Fact]
        public async Task GrantedButNotRequested_IsStillDenied()
        {
            var manifest = FakeSidecar.Manifest(permissions: new[] { "document.read" });
            var f = new Fixture(granted: new[] { "document.read", "fs.workspace.read" }, manifest: manifest);
            AssertError(await f.Call("host/readWorkspaceFile", new { relativePath = "a.txt" }), JsonRpcErrorCodes.PermissionDenied);
            Assert.True(SidecarPermissionMediator.HasPermission(new SidecarPluginContext(f.Descriptor, f.Granted), "document.read"));
        }

        [Fact]
        public void MethodTable_MatchesTheSpec()
        {
            Assert.Equal(11, SidecarPermissionMediator.MethodPermissions.Count);
            Assert.Null(SidecarPermissionMediator.MethodPermissions["host/log"]);
            Assert.Null(SidecarPermissionMediator.MethodPermissions["host/notify"]);
            Assert.All(SidecarPermissionMediator.MethodPermissions.Values.Where(v => v != null), p => Assert.True(PluginPermissionCatalog.IsKnown(p)));
        }

        #endregion

        #region Log and notify

        [Fact]
        public void Log_IsSanitizedTruncatedAndRedacted()
        {
            var f = new Fixture();
            f.Log(new { level = "warn", message = "Authorization: Bearer ghp_abcdefghijklmnopqrstuvwxyz0123456789 " + new string('x', 900) + "\u0007" });
            var (level, message) = Assert.Single(f.Services.Logs);
            Assert.Equal("warning", level);
            Assert.DoesNotContain("ghp_abcdefghijklmnopqrstuvwxyz0123456789", message);
            Assert.True(message.Length <= SidecarPermissionMediator.MaxLogChars + 20);
            Assert.DoesNotContain('\u0007', message);
        }

        [Fact]
        public void Log_IsRateLimitedToTwentyPerSecond()
        {
            var f = new Fixture();
            for (var i = 0; i < 25; i++) f.Log(new { message = "m" + i });
            Assert.Equal(20, f.Services.Logs.Count);
            Assert.Equal(5, f.Mediator.DroppedLogLines);
            f.Clock = f.Clock.AddSeconds(1);
            f.Log(new { message = "later" });
            Assert.Equal("later", f.Services.Logs.Last().Message);
        }

        [Theory]
        [InlineData("debug", "debug")]
        [InlineData("TRACE", "debug")]
        [InlineData("error", "error")]
        [InlineData("bogus", "info")]
        [InlineData(null, "info")]
        public void Log_LevelsAreNormalized(string? input, string expected)
        {
            var f = new Fixture();
            f.Log(new { level = input, message = "m" });
            Assert.Equal(expected, f.Services.Logs.Single().Level);
        }

        [Fact]
        public async Task Log_AsARequest_IsAccepted_AndUnknownPluginsAreIgnored()
        {
            var f = new Fixture();
            Assert.Null((await f.Call("host/log", new { message = "as request" })).Error);
            f.Mediator.HandleNotification("com.other.plugin", new JsonRpcNotification("host/log", JsonRpcSerializer.ToElement(new { message = "x" })));
            Assert.Single(f.Services.Logs);
        }

        [Fact]
        public async Task Notify_IsCappedAt300Characters()
        {
            var f = new Fixture();
            Assert.Null((await f.Call("host/notify", new { message = new string('n', 1000), level = "info" })).Error);
            Assert.True(f.Services.Notifications.Single().Message.Length <= SidecarPermissionMediator.MaxNotifyChars + 3);
        }

        [Fact]
        public async Task Notify_IsLimitedToFivePerTenSeconds()
        {
            var f = new Fixture();
            for (var i = 0; i < 5; i++) Assert.Null((await f.Call("host/notify", new { message = "n" })).Error);
            AssertError(await f.Call("host/notify", new { message = "n" }), JsonRpcErrorCodes.RateLimited);
            f.Clock = f.Clock.AddSeconds(2);
            Assert.Null((await f.Call("host/notify", new { message = "n" })).Error);
        }

        [Fact]
        public async Task Notify_NeedsAMessage_AndObjectParams()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/notify", new { level = "info" }), JsonRpcErrorCodes.InvalidParams);
            AssertError(await f.Call("host/notify", new[] { 1, 2 }), JsonRpcErrorCodes.InvalidParams);
        }

        #endregion

        #region Document and clipboard

        [Fact]
        public async Task DocumentMethods_AreDelegated()
        {
            var f = new Fixture();
            var reply = await f.Call("host/getActiveDocument", new { });
            Assert.Equal("host/getActiveDocument", reply.Result!.Value.GetProperty("method").GetString());
            await f.Call("host/replaceDiagram", new { docId = "d1", index = 0, expectedSource = "a", newSource = "b" });
            Assert.Equal(new[] { "host/getActiveDocument", "host/replaceDiagram" }, f.Services.DocumentCalls.Select(c => c.Method));
        }

        [Fact]
        public async Task DocumentWrites_LargerThan2Mb_AreRefused()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/insertDiagram", new { docId = "d1", source = new string('a', SidecarPermissionMediator.MaxTextChars + 1) }), JsonRpcErrorCodes.TooLarge);
            Assert.Empty(f.Services.DocumentCalls);
        }

        [Fact]
        public async Task CopyText_NeedsALiveInvocation()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/copyText", new { invocationId = "inv-1", text = "hello" }), JsonRpcErrorCodes.NotAllowed);
            f.Services.LiveInvocations.Add("inv-1");
            Assert.Null((await f.Call("host/copyText", new { invocationId = "inv-1", text = "hello" })).Error);
            Assert.Equal(new[] { "hello" }, f.Services.Copied);
            AssertError(await f.Call("host/copyText", new { text = "hello" }), JsonRpcErrorCodes.InvalidParams);
        }

        #endregion

        #region Workspace files

        [Fact]
        public async Task Read_WithoutAWorkspace_IsNoWorkspace()
        {
            var f = new Fixture();
            f.Services.WorkspaceFolder = null;
            AssertError(await f.Call("host/readWorkspaceFile", new { relativePath = "a.txt" }), JsonRpcErrorCodes.NoWorkspace);
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath = "a.txt", text = "x" }), JsonRpcErrorCodes.NoWorkspace);
        }

        [Fact]
        public async Task Read_ReturnsUtf8Text_WithAForwardSlashPath()
        {
            var f = new Fixture();
            f.Files.AddFile(f.WorkspaceFile("docs/a.mmd"), "flowchart TD\nA-->B ✓");
            var reply = await f.Call("host/readWorkspaceFile", new { relativePath = @"docs\a.mmd" });
            Assert.Null(reply.Error);
            Assert.Equal("docs/a.mmd", reply.Result!.Value.GetProperty("relativePath").GetString());
            Assert.Equal("flowchart TD\nA-->B ✓", reply.Result.Value.GetProperty("text").GetString());
        }

        [Fact]
        public async Task Read_CanReturnBase64()
        {
            var f = new Fixture();
            f.Files.AddFile(f.WorkspaceFile("img.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 0xFF });
            var reply = await f.Call("host/readWorkspaceFile", new { relativePath = "img.png", encoding = "base64" });
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0xFF }, Convert.FromBase64String(reply.Result!.Value.GetProperty("bytesBase64").GetString()!));
        }

        [Fact]
        public async Task Read_NonUtf8AsText_AsksForBase64()
        {
            var f = new Fixture();
            f.Files.AddFile(f.WorkspaceFile("bin.dat"), new byte[] { 0xFF, 0xFE, 0x00 });
            var reply = await f.Call("host/readWorkspaceFile", new { relativePath = "bin.dat" });
            AssertError(reply, JsonRpcErrorCodes.InvalidParams);
            Assert.Contains("base64", reply.Error!.Message);
        }

        [Theory]
        [InlineData("../secrets.txt")]
        [InlineData(@"..\secrets.txt")]
        [InlineData("docs/../../secrets.txt")]
        [InlineData("/etc/passwd")]
        [InlineData(@"\Windows\win.ini")]
        [InlineData(@"C:\Windows\win.ini")]
        [InlineData(@"\\server\share\x.txt")]
        [InlineData("//server/share/x.txt")]
        [InlineData(@"\\?\C:\x.txt")]
        [InlineData("a.txt:hidden")]
        [InlineData("docs/CON")]
        [InlineData("docs/nul.txt")]
        [InlineData("docs./a.txt")]
        public async Task Workspace_Escapes_AreRefused(string relativePath)
        {
            var f = new Fixture();
            f.Files.AddFile(f.WorkspaceFile("a.txt"), "x");
            AssertError(await f.Call("host/readWorkspaceFile", new { relativePath }), JsonRpcErrorCodes.NotAllowed);
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath, text = "x" }), JsonRpcErrorCodes.NotAllowed);
            Assert.Empty(f.Files.Writes);
            Assert.Empty(f.Services.Confirmations);
        }

        [Fact]
        public async Task Workspace_PathsThroughLinks_AreRefused()
        {
            var f = new Fixture();
            f.Files.AddFile(f.WorkspaceFile("linked/a.txt"), "x").MarkLink(f.WorkspaceFile("linked"));
            AssertError(await f.Call("host/readWorkspaceFile", new { relativePath = "linked/a.txt" }), JsonRpcErrorCodes.NotAllowed);
            f.Files.AddFile(f.WorkspaceFile("file-link.txt"), "x").MarkLink(f.WorkspaceFile("file-link.txt"));
            AssertError(await f.Call("host/readWorkspaceFile", new { relativePath = "file-link.txt" }), JsonRpcErrorCodes.NotAllowed);
        }

        [Fact]
        public async Task Workspace_ThatIsALink_IsRefused()
        {
            var f = new Fixture();
            f.Files.AddFile(f.WorkspaceFile("a.txt"), "x").MarkLink(FakeSidecar.Workspace);
            AssertError(await f.Call("host/readWorkspaceFile", new { relativePath = "a.txt" }), JsonRpcErrorCodes.NotAllowed);
        }

        [Fact]
        public async Task Read_LargerThan2Mb_IsTooLarge()
        {
            var f = new Fixture();
            f.Files.AddFile(f.WorkspaceFile("big.txt"), new byte[SidecarPermissionMediator.MaxWorkspaceFileBytes + 1]);
            AssertError(await f.Call("host/readWorkspaceFile", new { relativePath = "big.txt" }), JsonRpcErrorCodes.TooLarge);
        }

        [Fact]
        public async Task Read_MissingFile_OrBadArguments_AreInvalidParams()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/readWorkspaceFile", new { relativePath = "missing.txt" }), JsonRpcErrorCodes.InvalidParams);
            AssertError(await f.Call("host/readWorkspaceFile", new { }), JsonRpcErrorCodes.InvalidParams);
            f.Files.AddFile(f.WorkspaceFile("a.txt"), "x");
            AssertError(await f.Call("host/readWorkspaceFile", new { relativePath = "a.txt", encoding = "latin1" }), JsonRpcErrorCodes.InvalidParams);
        }

        [Fact]
        public async Task Write_AsksForConfirmation_ThenWritesAtomically()
        {
            var f = new Fixture();
            var reply = await f.Call("host/writeWorkspaceFile", new { relativePath = "docs/out.svg", text = "<svg/>" });
            Assert.Null(reply.Error);
            var confirmation = Assert.Single(f.Services.Confirmations);
            Assert.Equal(("Sample Sidecar", "docs/out.svg", 6L), confirmation);
            Assert.Equal("<svg/>", Encoding.UTF8.GetString(f.Files.Get(f.WorkspaceFile("docs/out.svg"))!));
            Assert.Equal(6, reply.Result!.Value.GetProperty("bytes").GetInt64());
        }

        [Fact]
        public async Task Write_Denied_WritesNothing()
        {
            var f = new Fixture();
            f.Services.ConfirmResult = false;
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath = "out.txt", text = "x" }), JsonRpcErrorCodes.UserDenied);
            Assert.Empty(f.Files.Writes);
        }

        [Fact]
        public async Task Write_NeverTouchesAFileWithUnsavedChanges()
        {
            var f = new Fixture();
            f.Files.AddFile(f.WorkspaceFile("open.mmd"), "old");
            f.Services.UnsavedOpen.Add(FakeSidecarFileSystem.Key(f.WorkspaceFile("open.mmd")));
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath = "open.mmd", text = "new" }), JsonRpcErrorCodes.NotAllowed);
            Assert.Empty(f.Services.Confirmations);
            Assert.Equal("old", Encoding.UTF8.GetString(f.Files.Get(f.WorkspaceFile("open.mmd"))!));
        }

        [Fact]
        public async Task Write_Base64Content_IsDecoded()
        {
            var f = new Fixture();
            Assert.Null((await f.Call("host/writeWorkspaceFile", new { relativePath = "b.bin", bytesBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }) })).Error);
            Assert.Equal(new byte[] { 1, 2, 3 }, f.Files.Get(f.WorkspaceFile("b.bin")));
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath = "c.bin", bytesBase64 = "***" }), JsonRpcErrorCodes.InvalidParams);
        }

        [Fact]
        public async Task Write_NeedsExactlyOneContentField()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath = "a.txt" }), JsonRpcErrorCodes.InvalidParams);
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath = "a.txt", text = "x", bytesBase64 = "eA==" }), JsonRpcErrorCodes.InvalidParams);
        }

        [Fact]
        public async Task Write_LargerThan2Mb_OrOntoAFolder_IsRefused()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath = "big.txt", text = new string('a', (int)SidecarPermissionMediator.MaxWorkspaceFileBytes + 1) }), JsonRpcErrorCodes.TooLarge);
            f.Files.AddFolder(f.WorkspaceFile("docs"));
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath = "docs", text = "x" }), JsonRpcErrorCodes.InvalidParams);
            Assert.Empty(f.Services.Confirmations);
        }

        [Fact]
        public async Task Write_DiskFailure_IsAnInternalError()
        {
            var f = new Fixture();
            f.Files.ThrowOnWrite = true;
            AssertError(await f.Call("host/writeWorkspaceFile", new { relativePath = "a.txt", text = "x" }), JsonRpcErrorCodes.InternalError);
        }

        #endregion

        #region httpFetch

        [Theory]
        [InlineData("https://127.0.0.1/")]
        [InlineData("https://[::1]/")]
        [InlineData("https://169.254.169.254/latest/meta-data")]
        [InlineData("https://0.0.0.0/")]
        [InlineData("https://[::ffff:127.0.0.1]/")]
        [InlineData("https://2130706433/")]
        [InlineData("https://0x7f000001/")]
        [InlineData("https://localhost/")]
        [InlineData("https://10.0.0.5/")]
        [InlineData("https://192.168.1.1/")]
        [InlineData("https://172.16.0.1/")]
        [InlineData("https://metadata.google.internal/")]
        [InlineData("http://example.com/")]
        [InlineData("ftp://example.com/")]
        [InlineData("https://user:pw@example.com/")]
        [InlineData("file:///etc/passwd")]
        [InlineData("https://example.com/#frag")]
        public async Task HttpFetch_SsrfVectors_AreRefused(string url)
        {
            var f = new Fixture();
            var reply = await f.Call("host/httpFetch", new { url });
            AssertError(reply, JsonRpcErrorCodes.NotAllowed);
            Assert.Empty(f.Services.Fetches);
        }

        [Fact]
        public async Task HttpFetch_PublicHttps_IsFetched_AndResponseHeadersAreFiltered()
        {
            var f = new Fixture();
            var reply = await f.Call("host/httpFetch", new { url = "https://api.example.com/render?fmt=svg", headers = new Dictionary<string, string> { ["Accept"] = "image/svg+xml" } });
            Assert.Null(reply.Error);
            var request = Assert.Single(f.Services.Fetches);
            Assert.Equal("GET", request.Method);
            Assert.Equal("api.example.com", request.Url.Host);
            Assert.Equal("image/svg+xml", request.Headers["Accept"]);
            var result = reply.Result!.Value;
            Assert.Equal(200, result.GetProperty("status").GetInt32());
            Assert.Equal("body", result.GetProperty("bodyText").GetString());
            var headers = result.GetProperty("headers").EnumerateObject().Select(p => p.Name).ToList();
            Assert.Equal(new[] { "Content-Type" }, headers);
        }

        [Fact]
        public async Task HttpFetch_MethodAndBodyRules()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/", method = "PUT" }), JsonRpcErrorCodes.InvalidParams);
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/", body = "x" }), JsonRpcErrorCodes.InvalidParams);
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/", method = "POST", body = new string('b', SidecarPermissionMediator.MaxRequestBodyBytes + 1) }), JsonRpcErrorCodes.TooLarge);
            Assert.Null((await f.Call("host/httpFetch", new { url = "https://example.com/", method = "post", body = "{}", headers = new Dictionary<string, string> { ["content-type"] = "application/json" } })).Error);
            var request = f.Services.Fetches.Single();
            Assert.Equal("POST", request.Method);
            Assert.Equal("{}", request.Body);
            Assert.Equal("application/json", request.Headers["Content-Type"]);
        }

        [Fact]
        public async Task HttpFetch_UrlLongerThan2000_IsTooLarge()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/" + new string('a', 2000) }), JsonRpcErrorCodes.TooLarge);
        }

        [Theory]
        [InlineData("Cookie")]
        [InlineData("X-Api-Key")]
        [InlineData("Host")]
        [InlineData("Proxy-Authorization")]
        public async Task HttpFetch_OnlyAllowlistedHeaders(string header)
        {
            var f = new Fixture();
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/", headers = new Dictionary<string, string> { [header] = "v" } }), JsonRpcErrorCodes.NotAllowed);
            Assert.Empty(f.Services.Fetches);
        }

        [Fact]
        public async Task HttpFetch_HeaderInjection_IsRefused()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/", headers = new Dictionary<string, string> { ["Accept"] = "a\r\nX-Evil: 1" } }), JsonRpcErrorCodes.InvalidParams);
        }

        [Fact]
        public async Task HttpFetch_LiteralAuthorization_IsRefused()
        {
            var f = new Fixture();
            var reply = await f.Call("host/httpFetch", new { url = "https://example.com/", headers = new Dictionary<string, string> { ["Authorization"] = "Bearer abc123" } });
            AssertError(reply, JsonRpcErrorCodes.NotAllowed);
            Assert.Contains("{{secret:", reply.Error!.Message);
        }

        [Fact]
        public async Task HttpFetch_AuthorizationToken_IsResolvedByTheHost_AndRedacted()
        {
            var f = new Fixture();
            f.Services.Secrets[FakeSidecar.PluginId + "/api-token"] = "tok-very-secret-999";
            var reply = await f.Call("host/httpFetch", new { url = "https://example.com/", headers = new Dictionary<string, string> { ["Authorization"] = "Bearer {{secret:api-token}}" } });
            Assert.Null(reply.Error);
            Assert.Equal("Bearer tok-very-secret-999", f.Services.Fetches.Single().Headers["Authorization"]);
            Assert.Equal(1, f.Services.ApproveCount);
            Assert.Contains("tok-very-secret-999", f.Mediator.KnownSecrets);
            f.Log(new { message = "sent tok-very-secret-999" });
            Assert.DoesNotContain("tok-very-secret-999", f.Services.Logs.Single().Message);
        }

        [Fact]
        public async Task HttpFetch_AuthorizationToken_NeedsADeclaredSecret_AndTheSecretsPermission()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/", headers = new Dictionary<string, string> { ["Authorization"] = "{{secret:other}}" } }), JsonRpcErrorCodes.NotAllowed);
            var noSecrets = new Fixture(granted: FakeSidecar.AllSidecarPermissions.Where(p => p != "secrets").ToArray());
            AssertError(await noSecrets.Call("host/httpFetch", new { url = "https://example.com/", headers = new Dictionary<string, string> { ["Authorization"] = "{{secret:api-token}}" } }), JsonRpcErrorCodes.PermissionDenied);
            Assert.Empty(f.Services.Fetches);
            Assert.Empty(noSecrets.Services.Fetches);
        }

        [Fact]
        public async Task HttpFetch_SecretTokensOutsideAuthorization_AreRefused()
        {
            var f = new Fixture();
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/", headers = new Dictionary<string, string> { ["Accept"] = "{{secret:api-token}}" } }), JsonRpcErrorCodes.NotAllowed);
        }

        [Fact]
        public async Task HttpFetch_OversizedResponse_IsTooLarge()
        {
            var f = new Fixture();
            f.Services.Fetch = _ => new SidecarHttpResponse(200, new Dictionary<string, string>(), new string('r', SidecarPermissionMediator.MaxResponseBodyChars + 1));
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/" }), JsonRpcErrorCodes.TooLarge);
        }

        [Fact]
        public async Task HttpFetch_TransportFailures_MapToErrors()
        {
            var f = new Fixture();
            f.Services.Fetch = _ => throw new HttpRequestException("connection refused");
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/" }), JsonRpcErrorCodes.InternalError);
            f.Services.Fetch = _ => throw new TaskCanceledException("timeout");
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/" }), JsonRpcErrorCodes.Timeout);
            f.Services.Fetch = _ => throw new SidecarHttpException(JsonRpcErrorCodes.NotAllowed, "private address");
            AssertError(await f.Call("host/httpFetch", new { url = "https://example.com/" }), JsonRpcErrorCodes.NotAllowed);
        }

        [Theory]
        [InlineData("127.0.0.1", false)]
        [InlineData("10.1.2.3", false)]
        [InlineData("192.168.0.10", false)]
        [InlineData("169.254.169.254", false)]
        [InlineData("0.0.0.0", false)]
        [InlineData("::1", false)]
        [InlineData("::ffff:127.0.0.1", false)]
        [InlineData("::ffff:10.0.0.1", false)]
        [InlineData("fe80::1", false)]
        [InlineData("8.8.8.8", true)]
        [InlineData("2606:4700:4700::1111", true)]
        public void ResolvedAddresses_AreCheckedForRebinding(string address, bool allowed)
        {
            Assert.Equal(allowed, SidecarPermissionMediator.IsPublicAddress(IPAddress.Parse(address)));
        }

        [Fact]
        public async Task Fetcher_RefusesPrivateUrls_BeforeConnecting()
        {
            using var fetcher = new SidecarHttpFetcher();
            var request = new SidecarHttpRequest(new Uri("https://127.0.0.1/"), "GET", new Dictionary<string, string>(), null);
            var ex = await Assert.ThrowsAsync<SidecarHttpException>(() => fetcher.FetchAsync(request, CancellationToken.None));
            Assert.Equal(JsonRpcErrorCodes.NotAllowed, ex.Code);
        }

        [Fact]
        public void FetcherHandler_NeverFollowsRedirects()
        {
            using var handler = SidecarHttpFetcher.CreateHandler();
            Assert.False(handler.AllowAutoRedirect);
            Assert.False(handler.UseCookies);
            Assert.NotNull(handler.ConnectCallback);
            Assert.Equal(TimeSpan.FromSeconds(15), SidecarHttpFetcher.DefaultTimeout);
        }

        #endregion

        #region Secrets

        [Fact]
        public async Task GetSecret_DeclaredAndApproved_ReturnsTheValue_OncePerSessionPrompt()
        {
            var f = new Fixture();
            f.Services.Secrets[FakeSidecar.PluginId + "/api-token"] = "value-1";
            var first = await f.Call("host/getSecret", new { name = "api-token" });
            Assert.Equal("value-1", first.Result!.Value.GetProperty("value").GetString());
            await f.Call("host/getSecret", new { name = "api-token" });
            Assert.Equal(1, f.Services.ApproveCount);
            Assert.Contains("value-1", f.Mediator.KnownSecrets);
        }

        [Fact]
        public async Task GetSecret_Undeclared_IsRefused_WithoutPrompting()
        {
            var f = new Fixture();
            f.Services.Secrets[FakeSidecar.PluginId + "/github-token"] = "x";
            AssertError(await f.Call("host/getSecret", new { name = "github-token" }), JsonRpcErrorCodes.NotAllowed);
            AssertError(await f.Call("host/getSecret", new { }), JsonRpcErrorCodes.InvalidParams);
            Assert.Equal(0, f.Services.ApproveCount);
        }

        [Fact]
        public async Task GetSecret_Denied_IsRemembered_UntilTheSessionResets()
        {
            var f = new Fixture();
            f.Services.Secrets[FakeSidecar.PluginId + "/api-token"] = "v";
            f.Services.ApproveResult = false;
            AssertError(await f.Call("host/getSecret", new { name = "api-token" }), JsonRpcErrorCodes.UserDenied);
            AssertError(await f.Call("host/getSecret", new { name = "api-token" }), JsonRpcErrorCodes.UserDenied);
            Assert.Equal(1, f.Services.ApproveCount);
            f.Mediator.ResetSession(FakeSidecar.PluginId);
            f.Services.ApproveResult = true;
            Assert.Null((await f.Call("host/getSecret", new { name = "api-token" })).Error);
            Assert.Equal(2, f.Services.ApproveCount);
        }

        [Fact]
        public async Task GetSecret_NotSet_IsNotAllowed()
        {
            var f = new Fixture();
            var reply = await f.Call("host/getSecret", new { name = "api-token" });
            AssertError(reply, JsonRpcErrorCodes.NotAllowed);
            Assert.Contains("Server token", reply.Error!.Message);
            Assert.Empty(f.Mediator.KnownSecrets);
        }

        [Fact]
        public async Task Cancellation_IsReportedAsTimeout()
        {
            var f = new Fixture();
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var mediator = new SidecarPermissionMediator(_ => new SidecarPluginContext(f.Descriptor, f.Granted), new CancellingServices(), f.Files);
            var reply = await mediator.HandleRequestAsync(FakeSidecar.PluginId,
                new JsonRpcRequest(1, "host/getActiveDocument", JsonRpcSerializer.ToElement(new { })), cts.Token);
            AssertError(reply, JsonRpcErrorCodes.Timeout);
        }

        private sealed class CancellingServices : ISidecarHostServices
        {
            public string? WorkspaceFolder => null;
            public bool IsOpenWithUnsavedChanges(string fullPath) => false;
            public Task<bool> ConfirmWorkspaceWriteAsync(string p, string d, long s, CancellationToken ct) => Task.FromResult(false);
            public Task<SidecarHostReply> HandleDocumentRequestAsync(string pluginId, string method, JsonElement? parameters, CancellationToken ct) =>
                Task.FromCanceled<SidecarHostReply>(ct.IsCancellationRequested ? ct : new CancellationToken(true));
            public bool IsLiveInvocation(string pluginId, string invocationId) => false;
            public Task<bool> CopyTextAsync(string text, CancellationToken ct) => Task.FromResult(false);
            public void Notify(string pluginId, string pluginName, string level, string message) { }
            public void Log(string pluginId, string level, string message) { }
            public Task<bool> ApproveSecretAsync(string pluginId, string pluginName, string label, CancellationToken ct) => Task.FromResult(false);
            public string? GetSecret(string pluginId, string secretName) => null;
            public Task<SidecarHttpResponse> FetchAsync(SidecarHttpRequest request, CancellationToken ct) => throw new NotSupportedException();
        }

        #endregion
    }
}
