using System.Security.Cryptography;
using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>Content hash bound to consent (spec §3.5).</summary>
public class PluginContentHasherTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mdd-v190-hash-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static InMemoryPluginFileSystem Sample(string root) => new InMemoryPluginFileSystem()
        .AddFile(root + "/plugin.json", "{}")
        .AddFile(root + "/main.js", "console.log(1)")
        .AddFile(root + "/lib/util.js", "export {}");

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    [Fact]
    public void Hash_MatchesSpecDefinition()
    {
        var fs = Sample("/p/x");
        var expected = new StringBuilder();
        foreach (var (path, content) in new[] { ("lib/util.js", "export {}"), ("main.js", "console.log(1)"), ("plugin.json", "{}") })
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            expected.Append(path).Append('\0').Append(bytes.Length).Append('\0').Append(Hex(SHA256.HashData(bytes))).Append('\n');
        }
        Assert.Equal(Hex(SHA256.HashData(Encoding.UTF8.GetBytes(expected.ToString()))), PluginContentHasher.Compute(fs, "/p/x"));
    }

    [Fact]
    public void Hash_IsLowercaseHex64()
    {
        var hash = PluginContentHasher.Compute(Sample("/p/x"), "/p/x");
        Assert.True(PluginContentHasher.IsValidHash(hash));
    }

    [Fact]
    public void Hash_IsIndependentOfEnumerationOrder()
    {
        var a = new InMemoryPluginFileSystem().AddFile("/p/x/b.js", "b").AddFile("/p/x/a.js", "a").AddFile("/p/x/z/c.js", "c");
        var b = new InMemoryPluginFileSystem().AddFile("/p/x/z/c.js", "c").AddFile("/p/x/a.js", "a").AddFile("/p/x/b.js", "b");
        Assert.Equal(PluginContentHasher.Compute(a, "/p/x"), PluginContentHasher.Compute(b, "/p/x"));
    }

    [Fact]
    public void Hash_IsIndependentOfRootAndSeparatorStyle()
    {
        var linux = PluginContentHasher.Compute(Sample("/data/plugins/x"), "/data/plugins/x");
        var windows = PluginContentHasher.Compute(Sample(@"C:\data\plugins\x"), @"C:\data\plugins\x");
        Assert.Equal(linux, windows);
        Assert.All(PluginContentHasher.Inventory(Sample(@"C:\data\plugins\x"), @"C:\data\plugins\x").Files, f => Assert.DoesNotContain('\\', f.RelativePath));
    }

    [Fact]
    public void Hash_ChangesWhenContentChanges()
    {
        var fs = Sample("/p/x");
        var before = PluginContentHasher.Compute(fs, "/p/x");
        fs.AddFile("/p/x/main.js", "console.log(2)");
        Assert.NotEqual(before, PluginContentHasher.Compute(fs, "/p/x"));
    }

    [Fact]
    public void Hash_ChangesWhenAFileIsRenamedOrAdded()
    {
        var fs = Sample("/p/x");
        var before = PluginContentHasher.Compute(fs, "/p/x");
        fs.AddFile("/p/x/extra.txt", "");
        var added = PluginContentHasher.Compute(fs, "/p/x");
        Assert.NotEqual(before, added);
        fs.Remove("/p/x/extra.txt");
        fs.AddFile("/p/x/Extra.txt", "");
        Assert.NotEqual(added, PluginContentHasher.Compute(fs, "/p/x"));
    }

    [Fact]
    public void DotFolders_AndReparsePoints_AreSkipped()
    {
        var fs = Sample("/p/x");
        var before = PluginContentHasher.Compute(fs, "/p/x");
        fs.AddFile("/p/x/.git/HEAD", "ref");
        fs.AddFile("/p/x/linked/evil.js", "x").MarkReparsePoint("/p/x/linked");
        fs.AddFile("/p/x/link.js", "x").MarkReparsePoint("/p/x/link.js");
        Assert.Equal(before, PluginContentHasher.Compute(fs, "/p/x"));
    }

    [Fact]
    public void DotFiles_AreIncluded()
    {
        var fs = Sample("/p/x");
        var before = PluginContentHasher.Compute(fs, "/p/x");
        fs.AddFile("/p/x/.env", "x");
        Assert.NotEqual(before, PluginContentHasher.Compute(fs, "/p/x"));
    }

    [Fact]
    public void TooManyFiles_ReturnsNull()
    {
        var fs = new InMemoryPluginFileSystem();
        for (var i = 0; i <= PluginContentHasher.MaxFiles; i++) fs.AddFile($"/p/x/f{i}.txt", Array.Empty<byte>());
        Assert.Null(PluginContentHasher.Compute(fs, "/p/x"));
        Assert.False(PluginContentHasher.TryCompute(fs, "/p/x", out _, out var error));
        Assert.Contains("5,000", error);
    }

    [Fact]
    public void TooDeep_ReturnsNull()
    {
        var path = "/p/x/" + string.Join("/", Enumerable.Repeat("d", 18)) + "/f.txt";
        var fs = new InMemoryPluginFileSystem().AddFile(path, "x");
        var inventory = PluginContentHasher.Inventory(fs, "/p/x");
        Assert.True(inventory.ExceedsLimits);
        Assert.Null(PluginContentHasher.Compute(fs, "/p/x"));
    }

    [Fact]
    public void Inventory_SumsBytes_AndSortsOrdinal()
    {
        var fs = new InMemoryPluginFileSystem().AddFile("/p/x/b.txt", "12").AddFile("/p/x/B.txt", "123").AddFile("/p/x/a/z.txt", "1");
        var inventory = PluginContentHasher.Inventory(fs, "/p/x");
        Assert.Equal(6, inventory.TotalBytes);
        Assert.Equal(new[] { "B.txt", "a/z.txt", "b.txt" }, inventory.Files.Select(f => f.RelativePath));
    }

    [Fact]
    public void EmptyFolder_HasAStableHash() =>
        Assert.Equal(Hex(SHA256.HashData(Array.Empty<byte>())), PluginContentHasher.Compute(new InMemoryPluginFileSystem().AddFolder("/p/x"), "/p/x"));

    [Fact]
    public void PhysicalFileSystem_MatchesInMemory()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "lib"));
        File.WriteAllText(Path.Combine(_dir, "plugin.json"), "{}");
        File.WriteAllText(Path.Combine(_dir, "main.js"), "console.log(1)");
        File.WriteAllText(Path.Combine(_dir, "lib", "util.js"), "export {}");
        Assert.Equal(PluginContentHasher.Compute(Sample("/p/x"), "/p/x"), PluginContentHasher.Compute(PhysicalPluginFileSystem.Instance, _dir));
    }

    [Fact]
    public void PhysicalFileSystem_SkipsSymlinks()
    {
        if (OperatingSystem.IsWindows()) return; // creating symlinks needs Developer Mode on Windows
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "main.js"), "x");
        var outside = Path.Combine(Path.GetTempPath(), "mdd-v190-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "s");
            var before = PluginContentHasher.Compute(PhysicalPluginFileSystem.Instance, _dir);
            Directory.CreateSymbolicLink(Path.Combine(_dir, "linked"), outside);
            File.CreateSymbolicLink(Path.Combine(_dir, "link.txt"), Path.Combine(outside, "secret.txt"));
            Assert.True(PhysicalPluginFileSystem.Instance.IsReparsePoint(Path.Combine(_dir, "linked")));
            Assert.True(PhysicalPluginFileSystem.Instance.IsReparsePoint(Path.Combine(_dir, "link.txt")));
            Assert.Equal(before, PluginContentHasher.Compute(PhysicalPluginFileSystem.Instance, _dir));
        }
        finally
        {
            try { Directory.Delete(outside, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MissingFolder_HashesAsEmpty_NeverThrows() =>
        Assert.NotNull(PluginContentHasher.Compute(PhysicalPluginFileSystem.Instance, Path.Combine(_dir, "missing")));

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef0123456789", false)]
    [InlineData("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", true)]
    [InlineData("abcdef", false)]
    public void IsValidHash(string? hash, bool expected) => Assert.Equal(expected, PluginContentHasher.IsValidHash(hash));
}
