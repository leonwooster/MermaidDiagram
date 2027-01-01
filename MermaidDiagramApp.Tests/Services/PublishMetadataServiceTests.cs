using System.Text;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using static MermaidDiagramApp.Tests.Services.PublishTestData;

namespace MermaidDiagramApp.Tests.Services;

public class PublishMetadataServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v180-pubmeta-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;
    private DateTimeOffset _now = Now;

    public PublishMetadataServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, PublishMetadataService.DefaultFileName);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private PublishMetadataService NewService() => new(_path, () => _now);

    private string FileKey(string name) => PublishMetadataService.GetFileKey(Path.Combine(_dir, name))!;

    private static PublishResult Ok(string? objectId = "att1", int? version = 15) =>
        new(true, PublishErrorKind.None, "ok", "https://acme.atlassian.net/wiki/x", objectId, version, true, null);

    private string Hash(string text = Source) => PublishContentHasher.Hash(text);

    [Fact]
    public void MissingFile_LoadsEmpty_WithoutWarning()
    {
        var service = NewService();
        Assert.Empty(service.Profiles);
        Assert.Empty(service.FileStates);
        Assert.Null(service.LastLoadWarning);
        Assert.False(service.IsReadOnly);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void SaveProfile_PersistsNormalizedProfile()
    {
        var service = NewService();
        var profile = ConfluenceCloud() with { BaseUrl = "https://acme.atlassian.net/wiki/", PageId = "https://acme.atlassian.net/wiki/spaces/E/pages/999/T" };
        Assert.True(service.SaveProfile(profile, out var error), error);
        var loaded = NewService().GetProfile("p-conf01")!;
        Assert.Equal("https://acme.atlassian.net/wiki", loaded.BaseUrl);
        Assert.Equal("999", loaded.PageId);
        Assert.Equal("dev@acme.com", loaded.Email);
        Assert.Equal(PublishProviderKind.ConfluenceCloud, loaded.Provider);
    }

    [Fact]
    public void AllProviders_RoundTrip_WithAllFields()
    {
        var service = NewService();
        var gh = GitHub() with { ImageUrlTemplate = "https://cdn.acme.com/{file}.svg" };
        var conf = ConfluenceServer() with { AttachmentFormat = PublishAttachmentFormat.Png, IncludeSource = false };
        var notion = Notion() with { IncludeMetadata = false };
        Assert.True(service.SaveProfile(gh, out _));
        Assert.True(service.SaveProfile(conf, out _));
        Assert.True(service.SaveProfile(notion, out _));
        var reloaded = NewService();
        Assert.Equal(new[] { "p-gith01", "p-serv01", "p-noti01" }, reloaded.Profiles.Select(p => p.Id));
        Assert.Equal(42, reloaded.GetProfile("p-gith01")!.PullRequestNumber);
        Assert.Equal("https://cdn.acme.com/{file}.svg", reloaded.GetProfile("p-gith01")!.ImageUrlTemplate);
        Assert.Equal(PublishAttachmentFormat.Png, reloaded.GetProfile("p-serv01")!.AttachmentFormat);
        Assert.False(reloaded.GetProfile("p-serv01")!.IncludeSource);
        Assert.False(reloaded.GetProfile("p-noti01")!.IncludeMetadata);
        Assert.Equal(NotionCanonical, reloaded.GetProfile("p-noti01")!.PageId);
    }

    [Fact]
    public void SaveProfile_Invalid_IsRejected_AndNotWritten()
    {
        var service = NewService();
        Assert.False(service.SaveProfile(GitHub() with { Repository = "bad" }, out var error));
        Assert.NotNull(error);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void SaveProfile_DuplicateName_IsRejected_ButSameIdUpdates()
    {
        var service = NewService();
        Assert.True(service.SaveProfile(GitHub(), out _));
        Assert.False(service.SaveProfile(Notion() with { Name = "api pr" }, out _));
        Assert.True(service.SaveProfile(GitHub() with { PullRequestNumber = 7 }, out _));
        Assert.Single(service.Profiles);
        Assert.Equal(7, service.GetProfile("p-gith01")!.PullRequestNumber);
    }

    [Fact]
    public void ProfileCap_Is50()
    {
        var service = NewService();
        for (var i = 0; i < 50; i++)
            Assert.True(service.SaveProfile(GitHub($"p-cap{i:000}") with { Name = "PR " + i }, out var error), error);
        Assert.False(service.SaveProfile(GitHub("p-cap999") with { Name = "one more" }, out var capError));
        Assert.Contains("50", capError);
        Assert.Equal(50, NewService().Profiles.Count);
    }

    [Fact]
    public void DeleteProfile_RemovesItsStates()
    {
        var service = NewService();
        service.SaveProfile(GitHub(), out _);
        service.SaveProfile(Notion(), out _);
        var key = FileKey("a.md");
        service.GetOrCreateMarkerId("p-gith01", key, 0);
        service.GetOrCreateMarkerId("p-noti01", key, 0);
        Assert.True(service.DeleteProfile("p-gith01"));
        var reloaded = NewService();
        Assert.Null(reloaded.GetProfile("p-gith01"));
        Assert.All(reloaded.FileStates, s => Assert.Equal("p-noti01", s.ProfileId));
        Assert.False(reloaded.DeleteProfile("p-gith01"));
    }

    [Fact]
    public void MarkerId_IsStable_AndPersisted()
    {
        var key = FileKey("a.md");
        var marker = NewService().GetOrCreateMarkerId("p-gith01", key, 0);
        Assert.Matches("^[a-z0-9]{12}$", marker);
        Assert.Equal(marker, NewService().GetOrCreateMarkerId("p-gith01", key, 0));
    }

    [Fact]
    public void MarkerId_IsSharedAcrossProviders_ButDiffersPerDiagram()
    {
        var service = NewService();
        var key = FileKey("a.md");
        var first = service.GetOrCreateMarkerId("p-gith01", key, 0);
        Assert.Equal(first, service.GetOrCreateMarkerId("p-noti01", key, 0));
        Assert.NotEqual(first, service.GetOrCreateMarkerId("p-gith01", key, 1));
    }

    [Fact]
    public void SyncState_NeverPublished_ThenUpToDate_ThenOutOfSync()
    {
        var service = NewService();
        var key = FileKey("a.md");
        Assert.Equal(PublishSyncState.NeverPublished, service.GetSyncState("p-gith01", key, 0, Hash()));
        var marker = service.GetOrCreateMarkerId("p-gith01", key, 0);
        Assert.Equal(PublishSyncState.NeverPublished, service.GetSyncState("p-gith01", key, 0, Hash()));
        Assert.True(service.RecordSuccess("p-gith01", key, 0, marker, Hash(), Ok(), _now));
        Assert.Equal(PublishSyncState.UpToDate, service.GetSyncState("p-gith01", key, 0, Hash()));
        Assert.Equal(PublishSyncState.OutOfSync, service.GetSyncState("p-gith01", key, 0, Hash("graph TD\n X")));
    }

    [Fact]
    public void RecordFailure_KeepsHash_AndMarksFailed_UntilNextSuccess()
    {
        var service = NewService();
        var key = FileKey("a.md");
        var marker = service.GetOrCreateMarkerId("p-gith01", key, 0);
        service.RecordSuccess("p-gith01", key, 0, marker, Hash(), Ok(), _now);
        _now = _now.AddMinutes(5);
        Assert.True(service.RecordFailure("p-gith01", key, 0, marker, "GitHub rejected the token (401).", _now));
        var state = NewService().GetState("p-gith01", key, 0)!;
        Assert.Equal(Hash(), state.LastPublishedHash);
        Assert.Equal("GitHub rejected the token (401).", state.LastError);
        Assert.Equal(_now, state.LastAttemptUtc);
        Assert.Equal(PublishSyncState.Failed, service.GetSyncState("p-gith01", key, 0, Hash()));
        service.RecordSuccess("p-gith01", key, 0, marker, Hash(), Ok(), _now);
        Assert.Equal(PublishSyncState.UpToDate, service.GetSyncState("p-gith01", key, 0, Hash()));
    }

    [Fact]
    public void RecordSuccess_StoresRemoteData_AndTimes()
    {
        var service = NewService();
        var key = FileKey("a.md");
        var marker = service.GetOrCreateMarkerId("p-conf01", key, 2);
        service.RecordSuccess("p-conf01", key, 2, marker, Hash(), Ok("att77", 16), _now);
        var state = NewService().GetState("p-conf01", key, 2)!;
        Assert.Equal("att77", state.RemoteObjectId);
        Assert.Equal(16, state.RemoteVersion);
        Assert.Equal("https://acme.atlassian.net/wiki/x", state.RemoteUrl);
        Assert.Equal(_now, state.LastPublishedUtc);
        Assert.Null(state.LastError);
    }

    [Fact]
    public void Json_HasDocumentedShape()
    {
        var service = NewService();
        service.SaveProfile(ConfluenceCloud(), out _);
        var key = FileKey("a.md");
        var marker = service.GetOrCreateMarkerId("p-conf01", key, 0);
        service.RecordSuccess("p-conf01", key, 0, marker, Hash(), Ok(), _now);

        using var doc = JsonDocument.Parse(File.ReadAllText(_path));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        var profile = root.GetProperty("profiles")[0];
        Assert.Equal("ConfluenceCloud", profile.GetProperty("provider").GetString());
        Assert.Equal("Svg", profile.GetProperty("attachmentFormat").GetString());
        var file = root.GetProperty("files")[0];
        Assert.Equal(marker, file.GetProperty("markerId").GetString());
        Assert.Equal("2027-01-01T10:45:12Z", file.GetProperty("lastPublishedUtc").GetString());
        Assert.Equal(JsonValueKind.Null, file.GetProperty("lastError").ValueKind);
        Assert.DoesNotContain('\\', file.GetProperty("fileKey").GetString()!);
    }

    [Fact]
    public void Json_IsUtf8WithoutBom_AndIndented()
    {
        NewService().SaveProfile(GitHub(), out _);
        var bytes = File.ReadAllBytes(_path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Contains("\n  \"profiles\"", Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n"));
    }

    [Fact]
    public void Writes_LeaveNoTmpFile()
    {
        var service = NewService();
        service.SaveProfile(GitHub(), out _);
        service.GetOrCreateMarkerId("p-gith01", FileKey("a.md"), 0);
        Assert.False(File.Exists(_path + ".tmp"));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Json_ContainsNoSecretLikeKeys()
    {
        var service = NewService();
        service.SaveProfile(ConfluenceCloud(), out _);
        var key = FileKey("a.md");
        var marker = service.GetOrCreateMarkerId("p-conf01", key, 0);
        service.RecordFailure("p-conf01", key, 0, marker, "Authorization: Bearer " + GitHubToken, _now);
        var text = File.ReadAllText(_path);
        Assert.DoesNotMatch("(?i)\"[a-z]*(token|secret|password|authorization)[a-z]*\"\\s*:", text);
        Assert.DoesNotContain(GitHubToken, text, StringComparison.Ordinal);
    }

    [Fact]
    public void MalformedFile_IsSetAside_WithTimestamp()
    {
        File.WriteAllText(_path, "{ this is not json");
        var service = NewService();
        Assert.Empty(service.Profiles);
        Assert.Equal(PublishMetadataService.MalformedWarning, service.LastLoadWarning);
        Assert.True(File.Exists(_path + ".bad-20270101104512"));
        Assert.False(File.Exists(_path));
        Assert.False(service.IsReadOnly);
        Assert.True(service.SaveProfile(GitHub(), out _));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"profiles\":[]}")]
    [InlineData("{\"schemaVersion\":\"1\"}")]
    [InlineData("{\"schemaVersion\":0}")]
    public void MissingOrBadSchemaVersion_IsMalformed(string json)
    {
        File.WriteAllText(_path, json);
        var service = NewService();
        Assert.Equal(PublishMetadataService.MalformedWarning, service.LastLoadWarning);
        Assert.True(File.Exists(_path + ".bad-20270101104512"));
    }

    [Fact]
    public void NewerSchema_IsReadOnly_AndNeverOverwritten()
    {
        var json = "{\"schemaVersion\":2,\"profiles\":[{\"id\":\"p-gith01\",\"name\":\"API PR\",\"provider\":\"GitHubPullRequest\",\"repository\":\"acme/api\",\"pullRequestNumber\":42}],\"files\":[],\"newThing\":true}";
        File.WriteAllText(_path, json);
        var service = NewService();
        Assert.True(service.IsReadOnly);
        Assert.Equal(PublishMetadataService.NewerVersionWarning, service.LastLoadWarning);
        Assert.Single(service.Profiles);
        Assert.False(service.SaveProfile(Notion(), out var error));
        Assert.Equal(PublishMetadataService.ReadOnlyError, error);
        Assert.False(service.DeleteProfile("p-gith01"));
        var marker = service.GetOrCreateMarkerId("p-gith01", FileKey("a.md"), 0);
        Assert.Matches("^[a-z0-9]{12}$", marker);
        Assert.False(service.RecordSuccess("p-gith01", FileKey("a.md"), 0, marker, Hash(), Ok(), _now));
        Assert.Equal(json, File.ReadAllText(_path));
    }

    [Fact]
    public void InvalidEntries_AreSkippedLeniently()
    {
        var json = "{\"schemaVersion\":1,\"profiles\":[" +
                   "{\"id\":\"p-gith01\",\"name\":\"API PR\",\"provider\":\"GitHubPullRequest\",\"repository\":\"acme/api\",\"pullRequestNumber\":42,\"includeSource\":\"yes\"}," +
                   "{\"id\":\"BAD\",\"name\":\"x\",\"provider\":\"Notion\"}," +
                   "{\"id\":\"p-zzzzzz\",\"name\":\"x\",\"provider\":\"Jira\"}," +
                   "{\"id\":\"p-yyyyyy\",\"name\":\"x\",\"provider\":\"7\"}]," +
                   "\"files\":[{\"profileId\":\"p-gith01\",\"fileKey\":\"/ws/a.md\",\"diagramIndex\":0,\"markerId\":\"NOT-VALID\"}," +
                   "{\"profileId\":\"p-gith01\",\"fileKey\":\"/ws/a.md\",\"diagramIndex\":1,\"markerId\":\"a1b2c3d4e5f6\",\"remoteUrl\":\"javascript:alert(1)\",\"lastPublishedHash\":\"zz\"}]}";
        File.WriteAllText(_path, json);
        var service = NewService();
        Assert.Null(service.LastLoadWarning);
        var profile = Assert.Single(service.Profiles);
        Assert.True(profile.IncludeSource);
        var state = Assert.Single(service.FileStates);
        Assert.Null(state.RemoteUrl);
        Assert.Null(state.LastPublishedHash);
    }

    [Fact]
    public void FileStateCap_PrunesOldestAttempts()
    {
        var key = FileKey("a.md");
        var files = Enumerable.Range(0, PublishMetadataService.MaxFileStates + 3).Select(i => new Dictionary<string, object?>
        {
            ["profileId"] = "p-gith01",
            ["fileKey"] = key,
            ["diagramIndex"] = i,
            ["markerId"] = "a1b2c3d4e5f6",
            ["lastAttemptUtc"] = Now.AddSeconds(i).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
        });
        File.WriteAllText(_path, JsonSerializer.Serialize(new Dictionary<string, object> { ["schemaVersion"] = 1, ["profiles"] = Array.Empty<object>(), ["files"] = files }));

        var service = NewService();
        Assert.Equal(PublishMetadataService.MaxFileStates, service.FileStates.Count);
        Assert.DoesNotContain(service.FileStates, s => s.DiagramIndex < 3);

        // One more recorded attempt prunes the next-oldest and is persisted.
        Assert.True(service.RecordFailure("p-gith01", key, 999_999, "a1b2c3d4e5f6", "x", Now.AddDays(1)));
        var reloaded = NewService().FileStates;
        Assert.Equal(PublishMetadataService.MaxFileStates, reloaded.Count);
        Assert.DoesNotContain(reloaded, s => s.DiagramIndex == 3);
        Assert.Contains(reloaded, s => s.DiagramIndex == 999_999);
    }

    [Fact]
    public void RenameFile_MovesStates()
    {
        var service = NewService();
        var oldKey = FileKey("old.md");
        var newKey = FileKey("new.md");
        var marker = service.GetOrCreateMarkerId("p-gith01", oldKey, 0);
        service.GetOrCreateMarkerId("p-noti01", oldKey, 1);
        Assert.Equal(2, service.RenameFile(oldKey, newKey));
        var reloaded = NewService();
        Assert.Null(reloaded.GetState("p-gith01", oldKey, 0));
        Assert.Equal(marker, reloaded.GetState("p-gith01", newKey, 0)!.MarkerId);
        Assert.Equal(0, service.RenameFile(oldKey, newKey));
    }

    [Fact]
    public void PruneMissingFiles_RemovesOnlyMissing()
    {
        var service = NewService();
        var keep = FileKey("keep.md");
        var gone = FileKey("gone.md");
        service.GetOrCreateMarkerId("p-gith01", keep, 0);
        service.GetOrCreateMarkerId("p-gith01", gone, 0);
        Assert.Equal(1, service.PruneMissingFiles(k => k == keep));
        Assert.NotNull(NewService().GetState("p-gith01", keep, 0));
        Assert.Null(NewService().GetState("p-gith01", gone, 0));
    }

    [Fact]
    public void PruneMissingFiles_ThrowingPredicate_KeepsState()
    {
        var service = NewService();
        service.GetOrCreateMarkerId("p-gith01", FileKey("a.md"), 0);
        Assert.Equal(0, service.PruneMissingFiles(_ => throw new IOException("offline share")));
        Assert.Single(service.FileStates);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FileKey_Untitled_IsNull(string? path) => Assert.Null(PublishMetadataService.GetFileKey(path));

    [Fact]
    public void FileKey_IsFullPath_WithForwardSlashes()
    {
        var path = Path.Combine(_dir, "docs", "..", "docs", "Arch.md");
        var key = PublishMetadataService.GetFileKey(path)!;
        var expected = Path.GetFullPath(path).Replace('\\', '/');
        if (OperatingSystem.IsWindows()) expected = expected.ToLowerInvariant();
        Assert.Equal(expected, key);
        Assert.DoesNotContain('\\', key);
        Assert.DoesNotContain("..", key);
    }

    [Fact]
    public void FileKey_CaseRules_PerOs()
    {
        var upper = PublishMetadataService.GetFileKey(Path.Combine(_dir, "ARCH.md"))!;
        var lower = PublishMetadataService.GetFileKey(Path.Combine(_dir, "arch.md"))!;
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(lower, upper);
            Assert.Equal(upper.ToLowerInvariant(), upper);
        }
        else
        {
            Assert.NotEqual(lower, upper);
        }
    }

    [Fact]
    public void FileKey_WindowsBackslashInput_OnWindowsOnly()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal("c:/ws/a/b.mmd", PublishMetadataService.GetFileKey(@"C:\ws\a\b.mmd"));
    }

    [Fact]
    public void StatesWithDifferentFileKeyCase_MatchOnlyOnWindows()
    {
        var service = NewService();
        var key = FileKey("a.md");
        service.GetOrCreateMarkerId("p-gith01", key, 0);
        var found = service.GetState("p-gith01", key.ToUpperInvariant(), 0);
        if (OperatingSystem.IsWindows()) Assert.NotNull(found);
        else if (key != key.ToUpperInvariant()) Assert.Null(found);
    }

    [Fact]
    public void UnwritableFolder_FailsGracefully()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "file, not folder");
        var service = new PublishMetadataService(Path.Combine(blocker, "sub", PublishMetadataService.DefaultFileName), () => _now);
        Assert.False(service.SaveProfile(GitHub(), out var error));
        Assert.Equal(PublishMetadataService.SaveFailedError, error);
        Assert.Empty(service.Profiles);
    }

    [Fact]
    public void BomPrefixedFile_Loads()
    {
        var json = "{\"schemaVersion\":1,\"profiles\":[{\"id\":\"p-gith01\",\"name\":\"API PR\",\"provider\":\"GitHubPullRequest\",\"repository\":\"acme/api\",\"pullRequestNumber\":42}],\"files\":[]}";
        File.WriteAllText(_path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var service = NewService();
        Assert.Null(service.LastLoadWarning);
        Assert.Single(service.Profiles);
    }
}
