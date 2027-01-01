using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class PluginStorageServiceTests : IDisposable
{
    private const string Id = "acme.sample";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-v190-storage-" + Guid.NewGuid().ToString("N"));
    private readonly PluginStorageService _storage;

    public PluginStorageServiceTests()
    {
        _storage = new PluginStorageService(Path.Combine(_root, "plugin-data"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string StorageFile(string id = Id) => Path.Combine(_root, "plugin-data", id, PluginStorageService.StorageFileName);

    [Fact]
    public void Get_Missing_ReturnsJsonNull()
    {
        var result = _storage.Get(Id, "nothing");
        Assert.True(result.Ok);
        Assert.Equal("null", result.ValueJson);
        Assert.False(File.Exists(StorageFile()));
    }

    [Theory]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("true")]
    [InlineData("{\"a\":[1,2,{\"b\":null}]}")]
    [InlineData("[]")]
    [InlineData("null")]
    public void SetThenGet_RoundTripsJson(string value)
    {
        Assert.True(_storage.Set(Id, "k", value).Ok);
        Assert.Equal(value, _storage.Get(Id, "k").ValueJson);
    }

    [Fact]
    public void Set_PersistsAcrossInstances_WithSchemaVersion()
    {
        _storage.Set(Id, "k", "1");
        var again = new PluginStorageService(Path.Combine(_root, "plugin-data"));
        Assert.Equal("1", again.Get(Id, "k").ValueJson);
        using var doc = JsonDocument.Parse(File.ReadAllText(StorageFile()));
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public void Set_IsAtomic_NoTmpLeft()
    {
        _storage.Set(Id, "k", "1");
        Assert.False(File.Exists(StorageFile() + ".tmp"));
    }

    [Fact]
    public void Delete_RemovesKey()
    {
        _storage.Set(Id, "k", "1");
        Assert.True(_storage.Delete(Id, "k").Ok);
        Assert.Equal("null", _storage.Get(Id, "k").ValueJson);
        Assert.True(_storage.Delete(Id, "absent").Ok);
    }

    [Fact]
    public void Keys_AreIsolatedPerPlugin()
    {
        _storage.Set(Id, "k", "1");
        _storage.Set("acme.other", "k", "2");
        Assert.Equal("1", _storage.Get(Id, "k").ValueJson);
        Assert.Equal("2", _storage.Get("acme.other", "k").ValueJson);
        Assert.Equal(new[] { "k" }, _storage.GetKeys(Id));
    }

    [Fact]
    public void KeyOf100Chars_Ok_101_TooLarge()
    {
        Assert.True(_storage.Set(Id, new string('k', 100), "1").Ok);
        var result = _storage.Set(Id, new string('k', 101), "1");
        Assert.Equal(PluginHostErrorCodes.TooLarge, result.ErrorCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("a\nb")]
    [InlineData("a\u0000b")]
    public void InvalidKey_IsInvalidParams(string? key)
    {
        Assert.Equal(PluginHostErrorCodes.InvalidParams, _storage.Set(Id, key, "1").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, _storage.Get(Id, key).ErrorCode);
    }

    [Fact]
    public void ValueOver16Kb_IsTooLarge()
    {
        var big = JsonSerializer.Serialize(new string('x', 16 * 1024));
        Assert.Equal(PluginHostErrorCodes.TooLarge, _storage.Set(Id, "k", big).ErrorCode);
    }

    [Fact]
    public void ValueNotJson_IsInvalidParams()
    {
        Assert.Equal(PluginHostErrorCodes.InvalidParams, _storage.Set(Id, "k", "{not json").ErrorCode);
        Assert.Equal(PluginHostErrorCodes.InvalidParams, _storage.Set(Id, "k", "").ErrorCode);
    }

    [Fact]
    public void TotalOver256Kb_IsTooLarge_AndExistingValuesKept()
    {
        var value = JsonSerializer.Serialize(new string('x', 15 * 1024));
        var stored = 0;
        for (var i = 0; i < 40; i++)
        {
            var result = _storage.Set(Id, "k" + i, value);
            if (!result.Ok)
            {
                Assert.Equal(PluginHostErrorCodes.TooLarge, result.ErrorCode);
                break;
            }
            stored++;
        }
        Assert.InRange(stored, 10, 17);
        Assert.Equal(value, _storage.Get(Id, "k0").ValueJson);
        Assert.True(new FileInfo(StorageFile()).Length <= PluginStorageService.MaxTotalBytes);
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("..")]
    [InlineData("Acme.Sample")]
    [InlineData("con.x")]
    [InlineData("noDots")]
    [InlineData("")]
    public void InvalidPluginId_IsRejected_AndNoPathEscapes(string id)
    {
        Assert.False(_storage.Set(id, "k", "1").Ok);
        Assert.Null(_storage.GetPluginFolder(id));
        Assert.False(File.Exists(Path.Combine(_root, "evil", PluginStorageService.StorageFileName)));
    }

    [Fact]
    public void MalformedFile_IsResetWithWarning()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorageFile())!);
        File.WriteAllText(StorageFile(), "{ broken");
        Assert.Equal("null", _storage.Get(Id, "k").ValueJson);
        Assert.Equal(PluginStorageService.ResetWarning, _storage.LastWarning);
        Assert.True(_storage.Set(Id, "k", "1").Ok);
        Assert.Equal("1", _storage.Get(Id, "k").ValueJson);
    }

    [Fact]
    public void WrongShape_IsReset()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorageFile())!);
        File.WriteAllText(StorageFile(), "[1,2,3]");
        Assert.Empty(_storage.GetKeys(Id));
        Assert.NotNull(_storage.LastWarning);
    }

    [Fact]
    public void OversizedFile_IsReset()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorageFile())!);
        File.WriteAllText(StorageFile(), "{\"values\":{\"k\":\"" + new string('x', PluginStorageService.MaxTotalBytes) + "\"}}");
        Assert.Equal("null", _storage.Get(Id, "k").ValueJson);
        Assert.NotNull(_storage.LastWarning);
    }

    [Fact]
    public void DeleteData_RemovesFolder()
    {
        _storage.Set(Id, "k", "1");
        Directory.CreateDirectory(_storage.GetTempFolder(Id)!);
        Assert.True(_storage.DeleteData(Id));
        Assert.False(Directory.Exists(_storage.GetPluginFolder(Id)));
        Assert.True(_storage.DeleteData(Id)); // nothing left: still true
    }

    [Fact]
    public void DeleteData_LinkedFolder_RemovesLinkOnly()
    {
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "k");
        Directory.CreateDirectory(Path.Combine(_root, "plugin-data"));
        try
        {
            Directory.CreateSymbolicLink(_storage.GetPluginFolder(Id)!, outside);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            return;
        }
        Assert.True(_storage.DeleteData(Id));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
    }

    [Fact]
    public void Folders_AreUnderDataFolder()
    {
        Assert.Equal(Path.Combine(_storage.DataFolder, Id), _storage.GetPluginFolder(Id));
        Assert.Equal(Path.Combine(_storage.DataFolder, Id, "temp"), _storage.GetTempFolder(Id));
    }

    [Fact]
    public void UnicodeKeysAndValues_RoundTrip()
    {
        Assert.True(_storage.Set(Id, "ключ 🔑", "\"значение ✓\"").Ok);
        Assert.Equal("\"значение ✓\"", _storage.Get(Id, "ключ 🔑").ValueJson);
    }
}
