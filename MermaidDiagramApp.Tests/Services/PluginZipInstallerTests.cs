using System.IO.Compression;
using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Builds plugin zips in memory, with raw entry names, Unix modes and header patches for hostile cases.</summary>
internal static class PluginZipBuilder
{
    public const string Manifest = "{\"manifestVersion\":1}";

    public sealed record Entry(string Name, byte[]? Content, int? UnixMode = null, CompressionLevel Level = CompressionLevel.Optimal);

    public static Entry File(string name, string text = "x") => new(name, Encoding.UTF8.GetBytes(text));

    public static Entry Bytes(string name, byte[] content, CompressionLevel level = CompressionLevel.Optimal) => new(name, content, null, level);

    public static Entry Dir(string name) => new(name, null);

    public static byte[] Build(params Entry[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                var zipEntry = archive.CreateEntry(entry.Name, entry.Level);
                if (entry.UnixMode is int mode) zipEntry.ExternalAttributes = mode << 16;
                if (entry.Content != null)
                {
                    using var output = zipEntry.Open();
                    output.Write(entry.Content, 0, entry.Content.Length);
                }
            }
        }
        return stream.ToArray();
    }

    /// <summary>Sets general purpose bit 0 (encrypted) in every local and central header.</summary>
    public static byte[] MarkEncrypted(byte[] zip)
    {
        var bytes = (byte[])zip.Clone();
        for (var i = 0; i + 4 <= bytes.Length; i++)
        {
            var sig = BitConverter.ToUInt32(bytes, i);
            if (sig == 0x04034b50 && i + 8 <= bytes.Length) bytes[i + 6] |= 1;
            else if (sig == 0x02014b50 && i + 10 <= bytes.Length) bytes[i + 8] |= 1;
        }
        return bytes;
    }

    /// <summary>Rewrites the uncompressed size of every entry (local + central headers) to <paramref name="size"/>.</summary>
    public static byte[] PatchUncompressedSize(byte[] zip, uint size)
    {
        var bytes = (byte[])zip.Clone();
        for (var i = 0; i + 4 <= bytes.Length; i++)
        {
            var sig = BitConverter.ToUInt32(bytes, i);
            if (sig == 0x04034b50 && i + 26 <= bytes.Length) BitConverter.GetBytes(size).CopyTo(bytes, i + 22);
            else if (sig == 0x02014b50 && i + 28 <= bytes.Length) BitConverter.GetBytes(size).CopyTo(bytes, i + 24);
        }
        return bytes;
    }
}

public sealed class PluginZipInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mdd-v190-zip-" + Guid.NewGuid().ToString("N"));
    private readonly string _staging;

    public PluginZipInstallerTests()
    {
        Directory.CreateDirectory(_root);
        _staging = Path.Combine(_root, "staging");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private PluginZipExtractionResult Extract(byte[] zip, PluginZipLimits? limits = null)
    {
        using var stream = new MemoryStream(zip);
        return new PluginZipInstaller(limits).Extract(stream, _staging);
    }

    private static PluginZipBuilder.Entry M(string prefix = "") => PluginZipBuilder.File(prefix + "plugin.json", PluginZipBuilder.Manifest);

    private bool StagingIsEmpty() => !Directory.Exists(_staging) || !Directory.EnumerateFileSystemEntries(_staging).Any();

    // ---- T1: zip-slip / unsafe names ----

    public static IEnumerable<object[]> ZipSlipNames() => new[]
    {
        "../evil.txt", @"..\evil.txt", "a/../../evil.txt", @"a\..\..\evil.txt", "a/b/../../../evil.txt",
        "/etc/passwd", @"\windows\evil.txt", "//server/share/evil.txt", @"\\server\share\evil.txt", @"\\?\C:\evil.txt",
        "C:/evil.txt", @"C:\evil.txt", "c:evil.txt", "a/b:stream", "main.js:ads", "con", "CON.txt", "a/nul.js",
        "lpt1/x.js", "com9.json", @"a\Aux\b.js", "a/b./c.js", "a/b /c.js", "trail.", "trail ", " lead.js", "./a.js", "a/./b.js",
        "a//b.js", @"a\\b.js", "..", ".", "a\tb.js", "a\u007Fb.js", "a<b.js", "a>b.js", "a|b.js", "a?b.js", "a*b.js", "a\"b.js",
    }.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(ZipSlipNames))]
    public void ZipSlip_UnsafeEntryName_RejectsArchive(string name)
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File(name)));
        Assert.False(result.Success);
        Assert.Equal(PluginInstallCodes.ZipEntryName, result.FirstError!.Code);
        Assert.True(StagingIsEmpty());
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
    }

    [Fact]
    public void ZipSlip_NameWithControlCharacter_Rejected()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File("a\u0001b.js")));
        Assert.Equal(PluginInstallCodes.ZipEntryName, result.FirstError!.Code);
    }

    [Fact]
    public void ZipSlip_NameLongerThan260_Rejected()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File(new string('a', 261) + ".js")));
        Assert.Equal(PluginInstallCodes.ZipEntryName, result.FirstError!.Code);
    }

    [Fact]
    public void ZipSlip_DepthOver16_Rejected()
    {
        var deep = string.Join("/", Enumerable.Repeat("d", 17)) + ".js";
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File(deep)));
        Assert.Equal(PluginInstallCodes.ZipEntryName, result.FirstError!.Code);
    }

    [Fact]
    public void Depth16_Accepted()
    {
        var deep = string.Join("/", Enumerable.Repeat("d", 15)) + "/f.js";
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File(deep)));
        Assert.True(result.Success, result.FirstError?.Message);
    }

    [Fact]
    public void BackslashNames_AreNormalizedIntoSubfolders()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File(@"lib\util\helpers.js", "h")));
        Assert.True(result.Success, result.FirstError?.Message);
        Assert.Equal("h", File.ReadAllText(Path.Combine(_staging, "lib", "util", "helpers.js")));
    }

    [Theory]
    [InlineData("assets/icons/ok.svg")]
    [InlineData("README.md")]
    [InlineData("lib/v1.2.3/x.js")]
    [InlineData("ünïcödé/файл.js")]
    [InlineData("name with spaces/a b.js")]
    [InlineData(".hidden/config.json")]
    public void SafeNames_AreExtracted(string name)
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File(name, "ok")));
        Assert.True(result.Success, result.FirstError?.Message);
        Assert.Equal("ok", File.ReadAllText(Path.Combine(new[] { _staging }.Concat(name.Split('/')).ToArray())));
    }

    [Theory]
    [InlineData("a/b/c.js", new[] { "a", "b", "c.js" }, false)]
    [InlineData(@"a\b\", new[] { "a", "b" }, true)]
    [InlineData("dir/", new[] { "dir" }, true)]
    public void PathSafety_ValidatesAndSplits(string name, string[] expected, bool isDirectory)
    {
        Assert.True(PluginPathSafety.TryValidateRelativeName(name, 260, 16, out var segments, out var dir, out _));
        Assert.Equal(expected, segments);
        Assert.Equal(isDirectory, dir);
    }

    [Theory]
    [InlineData("con", true)]
    [InlineData("CON.txt", true)]
    [InlineData("com1.x.y", true)]
    [InlineData("lpt9", true)]
    [InlineData("console", false)]
    [InlineData("com10", false)]
    [InlineData("nul ", true)]
    public void PathSafety_DeviceNames(string segment, bool expected) =>
        Assert.Equal(expected, PluginPathSafety.IsDeviceName(segment));

    [Fact]
    public void PathSafety_ResolveInside_RejectsEscape()
    {
        Assert.Null(PluginPathSafety.ResolveInside(_staging, new[] { "..", "x" }));
        Assert.NotNull(PluginPathSafety.ResolveInside(_staging, new[] { "a", "x" }));
        Assert.Null(PluginPathSafety.ResolveInside(_staging, Array.Empty<string>()));
    }

    [Fact]
    public void PathSafety_SiblingWithCommonPrefix_IsNotInside()
    {
        var root = Path.Combine(_root, "plugins");
        Assert.False(PluginPathSafety.IsStrictlyInside(root, Path.Combine(_root, "plugins-evil", "x")));
        Assert.True(PluginPathSafety.IsStrictlyInside(root + Path.DirectorySeparatorChar, Path.Combine(root, "x")));
    }

    [Theory]
    [InlineData(@"\\server\share", true)]
    [InlineData("//server/share", true)]
    [InlineData(@"\\?\C:\x", true)]
    [InlineData(@"C:\data\plugins\x", false)]
    [InlineData("/data/plugins/x", false)]
    public void PathSafety_DeviceOrUnc(string path, bool expected) =>
        Assert.Equal(expected, PluginPathSafety.IsDeviceOrUncPath(path));

    // ---- T3: symlinks ----

    [Fact]
    public void SymlinkEntry_RejectsArchive()
    {
        var zip = PluginZipBuilder.Build(M(), new PluginZipBuilder.Entry("link.js", Encoding.UTF8.GetBytes("/etc/passwd"), 0xA1FF));
        var result = Extract(zip);
        Assert.Equal(PluginInstallCodes.ZipSymlink, result.FirstError!.Code);
        Assert.True(StagingIsEmpty());
    }

    [Fact]
    public void SymlinkEntry_DirectoryMode_RejectsArchive()
    {
        var zip = PluginZipBuilder.Build(M(), new PluginZipBuilder.Entry("lib/", null, 0xA1ED));
        Assert.Equal(PluginInstallCodes.ZipSymlink, Extract(zip).FirstError!.Code);
    }

    [Theory]
    [InlineData(0x81A4)] // regular file 0644
    [InlineData(0x81ED)] // regular file 0755
    [InlineData(0)]
    public void RegularUnixModes_AreAccepted(int mode)
    {
        var zip = PluginZipBuilder.Build(M(), new PluginZipBuilder.Entry("main.js", Encoding.UTF8.GetBytes("x"), mode));
        Assert.True(Extract(zip).Success);
    }

    // ---- encryption / duplicates ----

    [Fact]
    public void EncryptedEntries_RejectArchive()
    {
        var zip = PluginZipBuilder.MarkEncrypted(PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js")));
        var result = Extract(zip);
        Assert.False(result.Success);
        Assert.Equal(PluginInstallCodes.ZipEncrypted, result.FirstError!.Code);
        Assert.Contains("Password-protected", result.FirstError.Message);
    }

    [Fact]
    public void DuplicateNames_RejectArchive()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js", "a"), PluginZipBuilder.File("main.js", "b")));
        Assert.Equal(PluginInstallCodes.ZipDuplicate, result.FirstError!.Code);
    }

    [Theory]
    [InlineData("Main.js", "main.js")]
    [InlineData("LIB/x.js", "lib/x.js")]
    [InlineData(@"lib\x.js", "lib/x.js")]
    [InlineData("PLUGIN.JSON", "plugin.json")]
    public void CaseOrSeparatorDuplicateNames_RejectArchive(string first, string second)
    {
        var entries = new List<PluginZipBuilder.Entry> { PluginZipBuilder.File(first), PluginZipBuilder.File(second) };
        if (first != "PLUGIN.JSON") entries.Insert(0, M());
        var result = Extract(PluginZipBuilder.Build(entries.ToArray()));
        Assert.Equal(PluginInstallCodes.ZipDuplicate, result.FirstError!.Code);
    }

    [Fact]
    public void FileUsedAsFolder_RejectsArchive()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File("lib"), PluginZipBuilder.File("lib/x.js")));
        Assert.Equal(PluginInstallCodes.ZipDuplicate, result.FirstError!.Code);
    }

    [Fact]
    public void FileAndFolderWithSameName_RejectArchive()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.Dir("lib/"), PluginZipBuilder.File("lib")));
        Assert.Equal(PluginInstallCodes.ZipDuplicate, result.FirstError!.Code);
    }

    [Fact]
    public void RepeatedDirectoryEntries_AreAccepted()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.Dir("lib/"), PluginZipBuilder.Dir("lib/"), PluginZipBuilder.File("lib/x.js")));
        Assert.True(result.Success, result.FirstError?.Message);
    }

    // ---- directory entries / root detection ----

    [Fact]
    public void DirectoryEntries_CreateEmptyFolders()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.Dir("assets/"), PluginZipBuilder.Dir("assets/empty/")));
        Assert.True(result.Success);
        Assert.True(Directory.Exists(Path.Combine(_staging, "assets", "empty")));
        Assert.Equal(1, result.FileCount);
    }

    [Fact]
    public void Root_ManifestAtArchiveRoot()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js", "code")));
        Assert.True(result.Success);
        Assert.Null(result.RootPrefix);
        Assert.Equal(_staging, result.PluginRoot);
        Assert.True(File.Exists(Path.Combine(_staging, "plugin.json")));
        Assert.Equal("code", File.ReadAllText(Path.Combine(_staging, "main.js")));
    }

    [Fact]
    public void Root_SingleTopLevelFolder_GitHubLayout_IsStripped()
    {
        var result = Extract(PluginZipBuilder.Build(PluginZipBuilder.Dir("my-plugin-main/"), M("my-plugin-main/"),
            PluginZipBuilder.File("my-plugin-main/lib/a.js", "a")));
        Assert.True(result.Success, result.FirstError?.Message);
        Assert.Equal("my-plugin-main", result.RootPrefix);
        Assert.True(File.Exists(Path.Combine(_staging, "plugin.json")));
        Assert.Equal("a", File.ReadAllText(Path.Combine(_staging, "lib", "a.js")));
        Assert.False(Directory.Exists(Path.Combine(_staging, "my-plugin-main")));
    }

    [Fact]
    public void Root_SingleTopLevelFolder_WithoutExplicitDirectoryEntry()
    {
        var result = Extract(PluginZipBuilder.Build(M("p/"), PluginZipBuilder.File("p/main.js")));
        Assert.True(result.Success);
        Assert.Equal("p", result.RootPrefix);
    }

    [Fact]
    public void Root_MacOsMetadataFolder_IsIgnored()
    {
        var result = Extract(PluginZipBuilder.Build(M("p/"), PluginZipBuilder.File("p/main.js"), PluginZipBuilder.File("__MACOSX/p/._main.js")));
        Assert.True(result.Success, result.FirstError?.Message);
        Assert.False(Directory.Exists(Path.Combine(_staging, "__MACOSX")));
    }

    [Theory]
    [InlineData("a/plugin.json", "b/main.js")]          // two top-level folders
    [InlineData("a/b/plugin.json", "a/b/main.js")]      // manifest two levels deep
    [InlineData("a/main.js", "a/lib/x.js")]             // no manifest at all
    [InlineData("readme.txt", "a/plugin.json")]         // a root file next to the folder
    [InlineData("a/Plugin.Json", "a/main.js")]          // manifest name is case-sensitive
    public void Root_AnythingElse_IsNoManifest(string first, string second)
    {
        var result = Extract(PluginZipBuilder.Build(PluginZipBuilder.File(first, "{}"), PluginZipBuilder.File(second)));
        Assert.False(result.Success);
        Assert.Equal(PluginInstallCodes.NoManifest, result.FirstError!.Code);
    }

    [Fact]
    public void EmptyArchive_IsNoManifest()
    {
        Assert.Equal(PluginInstallCodes.NoManifest, Extract(PluginZipBuilder.Build()).FirstError!.Code);
    }

    // ---- T2: bombs / caps / lying headers ----

    [Fact]
    public void Bomb_HighRatioEntryOver1Mb_Rejected()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.Bytes("zeros.bin", new byte[2 * 1024 * 1024])));
        Assert.Equal(PluginInstallCodes.ZipBomb, result.FirstError!.Code);
        Assert.True(StagingIsEmpty());
    }

    [Fact]
    public void Bomb_HighRatioEntryUnder1Mb_IsAllowed()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.Bytes("zeros.bin", new byte[512 * 1024])));
        Assert.True(result.Success, result.FirstError?.Message);
        Assert.Equal(512 * 1024, new FileInfo(Path.Combine(_staging, "zeros.bin")).Length);
    }

    [Fact]
    public void Bomb_StoredLargeEntry_RatioOne_IsAllowed()
    {
        var data = new byte[1536 * 1024];
        new Random(7).NextBytes(data);
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.Bytes("big.bin", data, CompressionLevel.NoCompression)));
        Assert.True(result.Success, result.FirstError?.Message);
    }

    [Fact]
    public void Bomb_EntryOverPerEntryCap_Rejected()
    {
        var limits = new PluginZipLimits(MaxEntryBytes: 100);
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js", new string('x', 101))), limits);
        Assert.Equal(PluginInstallCodes.ZipBomb, result.FirstError!.Code);
    }

    [Fact]
    public void Bomb_TotalOverCap_Rejected()
    {
        var limits = new PluginZipLimits(MaxTotalBytes: 150);
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File("a.js", new string('x', 80)), PluginZipBuilder.File("b.js", new string('x', 80))), limits);
        Assert.Equal(PluginInstallCodes.ZipBomb, result.FirstError!.Code);
    }

    [Fact]
    public void Bomb_TooManyEntries_Rejected()
    {
        var limits = new PluginZipLimits(MaxEntries: 5);
        var entries = new[] { M() }.Concat(Enumerable.Range(0, 5).Select(i => PluginZipBuilder.File($"f{i}.js"))).ToArray();
        Assert.Equal(PluginInstallCodes.ZipEntryCount, Extract(PluginZipBuilder.Build(entries), limits).FirstError!.Code);
    }

    [Fact]
    public void EntryCountAtCap_IsAccepted()
    {
        var limits = new PluginZipLimits(MaxEntries: 5);
        var entries = new[] { M() }.Concat(Enumerable.Range(0, 4).Select(i => PluginZipBuilder.File($"f{i}.js"))).ToArray();
        Assert.True(Extract(PluginZipBuilder.Build(entries), limits).Success);
    }

    [Fact]
    public void Bomb_ArchiveOverSizeCap_Rejected()
    {
        var limits = new PluginZipLimits(MaxArchiveBytes: 64);
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js")), limits);
        Assert.Equal(PluginInstallCodes.ZipTooLarge, result.FirstError!.Code);
    }

    [Fact]
    public void Bomb_ArchiveFileOverSizeCap_Rejected()
    {
        var path = Path.Combine(_root, "p.zip");
        File.WriteAllBytes(path, PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js")));
        var result = new PluginZipInstaller(new PluginZipLimits(MaxArchiveBytes: 64)).Extract(path, _staging);
        Assert.Equal(PluginInstallCodes.ZipTooLarge, result.FirstError!.Code);
    }

    [Fact]
    public void LyingLength_DeclaredSmallerThanContent_NeverWritesMoreThanDeclared()
    {
        var zip = PluginZipBuilder.Build(PluginZipBuilder.File("plugin.json", new string(' ', 4000) + "{}"));
        var lying = PluginZipBuilder.PatchUncompressedSize(zip, 10);
        var result = Extract(lying);
        if (result.Success)
        {
            Assert.True(new FileInfo(Path.Combine(_staging, "plugin.json")).Length <= 10);
            Assert.True(result.TotalBytes <= 10);
        }
        else
        {
            Assert.True(StagingIsEmpty());
        }
    }

    [Fact]
    public void LyingLength_HugeDeclaredLength_IsCaughtByCapsBeforeWriting()
    {
        var zip = PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js", "tiny"));
        var lying = PluginZipBuilder.PatchUncompressedSize(zip, 60u * 1024 * 1024);
        var result = Extract(lying);
        Assert.False(result.Success);
        Assert.Equal(PluginInstallCodes.ZipBomb, result.FirstError!.Code);
        Assert.True(StagingIsEmpty());
    }

    [Fact]
    public void LyingLength_OnlyDeclaredBytesOrFailure_NeverMore()
    {
        var zip = PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js", new string('a', 50_000)));
        var lying = PluginZipBuilder.PatchUncompressedSize(zip, 100);
        var result = Extract(lying);
        if (result.Success)
        {
            Assert.True(new FileInfo(Path.Combine(_staging, "main.js")).Length <= 100);
        }
        else
        {
            Assert.True(StagingIsEmpty());
        }
    }

    // ---- misc ----

    [Fact]
    public void NotAZip_IsInvalid()
    {
        var result = Extract(Encoding.UTF8.GetBytes("this is not a zip file at all"));
        Assert.Equal(PluginInstallCodes.ZipInvalid, result.FirstError!.Code);
    }

    [Fact]
    public void MissingFile_IsInvalid()
    {
        var result = new PluginZipInstaller().Extract(Path.Combine(_root, "nope.zip"), _staging);
        Assert.Equal(PluginInstallCodes.ZipInvalid, result.FirstError!.Code);
    }

    [Fact]
    public void ExtractFromFile_Works()
    {
        var path = Path.Combine(_root, "p.zip");
        File.WriteAllBytes(path, PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js", "code")));
        var result = new PluginZipInstaller().Extract(path, _staging);
        Assert.True(result.Success);
        Assert.Equal(2, result.FileCount);
    }

    [Fact]
    public void NonEmptyStaging_IsRefused_AndLeftAlone()
    {
        Directory.CreateDirectory(_staging);
        File.WriteAllText(Path.Combine(_staging, "keep.txt"), "k");
        var result = Extract(PluginZipBuilder.Build(M()));
        Assert.False(result.Success);
        Assert.True(File.Exists(Path.Combine(_staging, "keep.txt")));
    }

    [Fact]
    public void Success_ReportsCountsAndBytes()
    {
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.File("a.js", "12345"), PluginZipBuilder.Dir("d/")));
        Assert.True(result.Success);
        Assert.Equal(2, result.FileCount);
        Assert.Equal(PluginZipBuilder.Manifest.Length + 5, result.TotalBytes);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void BinaryContent_IsPreservedExactly()
    {
        var data = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        var result = Extract(PluginZipBuilder.Build(M(), PluginZipBuilder.Bytes("icon.png", data)));
        Assert.True(result.Success);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_staging, "icon.png")));
    }

    [Fact]
    public void Cancellation_ReturnsCancelled_AndCleansStaging()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var stream = new MemoryStream(PluginZipBuilder.Build(M(), PluginZipBuilder.File("main.js")));
        var result = new PluginZipInstaller().Extract(stream, _staging, cts.Token);
        Assert.Equal(PluginInstallCodes.Cancelled, result.FirstError!.Code);
        Assert.True(StagingIsEmpty());
    }

    [Fact]
    public void CorruptDataAfterPartialWrite_LeavesStagingEmpty()
    {
        var zip = PluginZipBuilder.Build(M(), PluginZipBuilder.File("a.js", new string('a', 3000)), PluginZipBuilder.File("b.js", new string('b', 3000)));
        var corrupt = CorruptEntryData(zip, "b.js");
        var result = Extract(corrupt);
        Assert.False(result.Success);
        Assert.True(StagingIsEmpty());
    }

    /// <summary>Overwrites the compressed bytes of <paramref name="name"/> (after its local header) with 0xFF.</summary>
    private static byte[] CorruptEntryData(byte[] zip, string name)
    {
        var bytes = (byte[])zip.Clone();
        var nameBytes = Encoding.UTF8.GetBytes(name);
        for (var i = 0; i + 30 <= bytes.Length; i++)
        {
            if (BitConverter.ToUInt32(bytes, i) != 0x04034b50) continue;
            var nameLength = BitConverter.ToUInt16(bytes, i + 26);
            var extraLength = BitConverter.ToUInt16(bytes, i + 28);
            if (nameLength != nameBytes.Length || !bytes.AsSpan(i + 30, nameLength).SequenceEqual(nameBytes)) continue;
            var compressed = BitConverter.ToInt32(bytes, i + 18);
            var start = i + 30 + nameLength + extraLength;
            for (var j = 0; j < compressed; j++) bytes[start + j] = 0xFF;
            return bytes;
        }
        throw new InvalidOperationException("entry not found");
    }

    [Fact]
    public void SourceFile_NeverUsesExtractToDirectory()
    {
        var source = File.ReadAllText(FindRepoFile("MermaidDiagramApp/Services/PluginZipInstaller.cs"));
        Assert.DoesNotContain("ExtractToDirectory", source);
        Assert.DoesNotContain("ExtractToFile", source);
        Assert.Contains("Path.GetFullPath", source);
        Assert.Contains("0xA000", source);
        Assert.Contains("MaxCompressionRatio", source);
    }

    internal static string FindRepoFile(string relative)
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, relative);
            if (File.Exists(candidate)) return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new FileNotFoundException($"Could not find {relative}");
    }
}
