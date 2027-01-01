using System.Text;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// In-memory <see cref="IIconPackFileSource"/>: files by relative path (<c>/</c> or <c>\</c>), reachable
/// through the raw root or its <see cref="Path.GetFullPath(string)"/> form (Windows turns <c>/packs</c>
/// into <c>C:\packs</c>).
/// </summary>
internal sealed class FakeIconPackFileSource : IIconPackFileSource
{
    private readonly string[] _roots;
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    public FakeIconPackFileSource(string root)
    {
        _roots = new[] { root.TrimEnd('/', '\\'), Path.GetFullPath(root).TrimEnd('/', '\\') }.Distinct().ToArray();
    }

    /// <summary>Relative path → link target (absolute, any form).</summary>
    public Dictionary<string, string> Links { get; } = new(StringComparer.Ordinal);

    /// <summary>Relative paths whose reads throw.</summary>
    public HashSet<string> Throwing { get; } = new(StringComparer.Ordinal);

    /// <summary>Extra absolute paths returned by the enumeration (e.g. outside the root).</summary>
    public List<string> ExtraEnumerated { get; } = new();

    public bool ThrowOnEnumerate { get; set; }

    public bool RootExists { get; set; } = true;

    public FakeIconPackFileSource Add(string relative, string content) => AddBytes(relative, Encoding.UTF8.GetBytes(content));

    public FakeIconPackFileSource AddBytes(string relative, byte[] bytes)
    {
        _files[Normalize(relative)] = bytes;
        return this;
    }

    private static string Normalize(string relative) => relative.Replace('\\', '/').Trim('/');

    private string? Relative(string path)
    {
        var full = path.Replace('\\', '/');
        foreach (var root in _roots)
        {
            var r = root.Replace('\\', '/');
            if (string.Equals(full.TrimEnd('/'), r, StringComparison.OrdinalIgnoreCase)) return string.Empty;
            if (full.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase)) return full.Substring(r.Length + 1);
        }
        return null;
    }

    public bool DirectoryExists(string path)
    {
        var rel = Relative(path);
        if (rel == null) return false;
        if (rel.Length == 0) return RootExists;
        return _files.Keys.Any(k => k.StartsWith(rel + "/", StringComparison.Ordinal));
    }

    public IEnumerable<string> EnumerateFiles(string root, int maxDepth)
    {
        if (ThrowOnEnumerate) throw new IOException("disk on fire");
        if (Relative(root) != "") yield break;
        foreach (var rel in _files.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            yield return Path.Combine(new[] { root }.Concat(rel.Split('/')).ToArray());
        }
        foreach (var extra in ExtraEnumerated) yield return extra;
    }

    public long GetLength(string path) => Relative(path) is { } rel && _files.TryGetValue(rel, out var b) ? b.Length : -1;

    public byte[]? ReadAllBytes(string path, long maxBytes)
    {
        var rel = Relative(path) ?? throw new FileNotFoundException(path);
        if (Throwing.Contains(rel)) throw new UnauthorizedAccessException("denied");
        if (!_files.TryGetValue(rel, out var bytes)) throw new FileNotFoundException(path);
        return bytes.Length > maxBytes ? null : bytes;
    }

    public string? ResolveLinkTarget(string path)
    {
        var rel = Relative(path);
        return rel != null && Links.TryGetValue(rel, out var target) ? target : null;
    }
}

public class LocalIconPackLoaderServiceTests : IDisposable
{
    private const string Root = "/packs/acme";
    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M1 1h22\"/></svg>";
    private const string FlowMacro = "flowchart LR\n    a[\"${label}\"] --> b[\"${target}\"]\n";

    private readonly List<string> _tempFolders = new();

    public void Dispose()
    {
        foreach (var folder in _tempFolders)
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static FakeIconPackFileSource Fake() => new(Root);

    private static IconPackLoadResult Load(FakeIconPackFileSource fake, string? folder = Root) => new LocalIconPackLoaderService(fake).LoadFolder(folder);

    private static IconPack Ok(IconPackLoadResult result)
    {
        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Pack);
        return result.Pack!;
    }

    private string TempFolder(string name)
    {
        var folder = Path.Combine(Path.GetTempPath(), "mdd-iconpack-" + Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(folder);
        _tempFolders.Add(Path.GetDirectoryName(folder)!);
        return folder;
    }

    // ------------------------------------------------------------ manifest

    private const string Manifest = """
    {"schema":1,"id":"acme","name":"Acme Platform","extra":{"ignored":true},
     "icons":[{"file":"icons/api.svg","name":"api","title":"API Gateway","keywords":["Gateway","edge"],"category":"Networking","architecture":"internet"},
              {"file":"icons/db.svg","title":"Main DB","category":"database","architecture":"database"}],
     "macros":[{"name":"edge","title":"Edge stack","description":"LB + API","kind":"flowchart","file":"macros/edge.mmd","placeholders":["label"]}]}
    """;

    [Fact]
    public void Manifest_DefinesPackIconsAndMacros()
    {
        var fake = Fake().Add("pack.json", Manifest).Add("icons/api.svg", Svg).Add("icons/db.svg", Svg).Add("icons/unlisted.svg", Svg).Add("macros/edge.mmd", FlowMacro);
        var pack = Ok(Load(fake));
        Assert.Equal("local-acme", pack.Id);
        Assert.Equal("Acme Platform", pack.DisplayName);
        Assert.Equal(IconPackKind.LocalFolder, pack.Kind);
        Assert.Equal(new[] { "api", "db" }, pack.Icons.Select(i => i.Name));
        var api = pack.Icons[0];
        Assert.Equal(("API Gateway", IconCategory.Networking, "internet"), (api.Title, api.Category, api.ArchitectureFallback));
        Assert.Equal(new[] { "gateway", "edge" }, api.Keywords);
        Assert.Equal(("Main DB", IconCategory.Database, "database"), (pack.Icons[1].Title, pack.Icons[1].Category, pack.Icons[1].ArchitectureFallback));
        var macro = Assert.Single(pack.Macros);
        Assert.Equal(("edge", "Edge stack", "LB + API", "flowchart"), (macro.Name, macro.Title, macro.Description, macro.DiagramKind));
        Assert.Equal(new[] { "label", "target" }, macro.Placeholders);
    }

    [Fact]
    public void Manifest_FilePathsMayUseBackslashes()
    {
        var fake = Fake().Add("pack.json", "{\"icons\":[{\"file\":\"icons\\\\deep\\\\api.svg\"}]}").Add("icons\\deep\\api.svg", Svg);
        var pack = Ok(Load(fake));
        Assert.Equal("api", Assert.Single(pack.Icons).Name);
    }

    [Theory]
    [InlineData("../outside.svg")]
    [InlineData("icons/../../outside.svg")]
    [InlineData("/etc/passwd.svg")]
    [InlineData("C:\\\\Windows\\\\x.svg")]
    [InlineData("\\\\\\\\server\\\\share\\\\x.svg")]
    public void Manifest_PathTraversal_IsSkipped(string file)
    {
        var fake = Fake().Add("pack.json", "{\"icons\":[{\"file\":\"" + file + "\"},{\"file\":\"ok.svg\"}]}").Add("ok.svg", Svg);
        var result = Load(fake);
        Assert.Equal("ok", Assert.Single(Ok(result).Icons).Name);
        Assert.Contains(result.Warnings, w => w.Message.Contains(LocalIconPackLoaderService.OutsideFolderMessage));
    }

    [Fact]
    public void Manifest_MissingFile_Warns()
    {
        var fake = Fake().Add("pack.json", "{\"icons\":[{\"file\":\"nope.svg\"},{\"file\":\"ok.svg\"}]}").Add("ok.svg", Svg);
        var result = Load(fake);
        Assert.Single(Ok(result).Icons);
        Assert.Contains(result.Warnings, w => w.RelativePath == "nope.svg" && w.Message.Contains("not found"));
    }

    [Fact]
    public void Manifest_InvalidJson_FallsBackToDiscovery()
    {
        var fake = Fake().Add("pack.json", "{ not json").Add("a.svg", Svg);
        var result = Load(fake);
        Assert.Equal("local-acme", Ok(result).Id);
        Assert.Single(result.Pack!.Icons);
        Assert.Contains(result.Warnings, w => w.RelativePath == "pack.json" && w.Message.Contains("not valid JSON"));
    }

    [Fact]
    public void Manifest_TooDeep_IsRejectedAsInvalid()
    {
        var deep = new string('[', 40) + new string(']', 40);
        var fake = Fake().Add("pack.json", "{\"x\":" + deep + "}").Add("a.svg", Svg);
        var result = Load(fake);
        Assert.Single(Ok(result).Icons);
        Assert.Contains(result.Warnings, w => w.Message.Contains("not valid JSON"));
    }

    [Fact]
    public void Manifest_NewerSchema_WarnsButLoads()
    {
        var fake = Fake().Add("pack.json", "{\"schema\":7,\"id\":\"acme\",\"icons\":[{\"file\":\"a.svg\"}]}").Add("a.svg", Svg);
        var result = Load(fake);
        Assert.Single(Ok(result).Icons);
        Assert.Contains(result.Warnings, w => w.Message.Contains("newer"));
    }

    [Fact]
    public void Manifest_BadCategoryAndArchitecture_UseDefaults()
    {
        var fake = Fake().Add("pack.json", "{\"icons\":[{\"file\":\"a.svg\",\"category\":\"Spaceship\",\"architecture\":\"rocket\",\"keywords\":\"notalist\"}]}").Add("a.svg", Svg);
        var icon = Assert.Single(Ok(Load(fake)).Icons);
        Assert.Equal((IconCategory.Generic, "server"), (icon.Category, icon.ArchitectureFallback));
        Assert.Empty(icon.Keywords);
    }

    [Fact]
    public void Manifest_Oversized_IsSkipped()
    {
        var fake = Fake().Add("pack.json", "{\"pad\":\"" + new string('x', 300 * 1024) + "\"}").Add("a.svg", Svg);
        var result = Load(fake);
        Assert.Single(Ok(result).Icons);
        Assert.Contains(result.Warnings, w => w.RelativePath == "pack.json" && w.Message.Contains("larger than 256 KB"));
    }

    [Fact]
    public void Manifest_NestedPackJson_IsIgnored()
    {
        var fake = Fake().Add("sub/pack.json", "{\"id\":\"evil\",\"icons\":[]}").Add("a.svg", Svg);
        var pack = Ok(Load(fake));
        Assert.Equal("local-acme", pack.Id);
        Assert.Single(pack.Icons);
    }

    // ------------------------------------------------------------ discovery

    [Fact]
    public void Discovery_EverySvgBecomesAGenericIcon()
    {
        var fake = Fake().Add("Load Balancer.svg", Svg).Add("icons/api.svg", Svg);
        var pack = Ok(Load(fake));
        Assert.Equal(new[] { "load-balancer", "api" }, pack.Icons.Select(i => i.Name));
        Assert.Equal("Load Balancer", pack.Icons[0].Title);
        Assert.All(pack.Icons, i => Assert.Equal((IconCategory.Generic, "server", "local-acme"), (i.Category, i.ArchitectureFallback, i.PackId)));
    }

    [Fact]
    public void Discovery_DuplicateNames_GetSuffixes()
    {
        var fake = Fake().Add("a/api.svg", Svg).Add("b/api.svg", Svg).Add("c/API.svg", Svg);
        var names = Ok(Load(fake)).Icons.Select(i => i.Name).ToList();
        Assert.Equal(new[] { "api", "api-2", "api-3" }, names);
    }

    [Fact]
    public void Discovery_MacrosFromMmdFiles()
    {
        var fake = Fake().Add("macros/Web Stack.mmd", FlowMacro).Add("macros/seq.mmd", "sequenceDiagram\n  A->>B: ${msg}\n");
        var macros = Ok(Load(fake)).Macros;
        // Ordinal file order: "Web Stack.mmd" sorts before "seq.mmd".
        Assert.Equal(new[] { "web-stack", "seq" }, macros.Select(m => m.Name));
        Assert.Equal(("flowchart", "sequence"), (macros[0].DiagramKind, macros[1].DiagramKind));
        Assert.Equal(new[] { "label", "target" }, macros[0].Placeholders);
        Assert.Equal(new[] { "msg" }, macros[1].Placeholders);
    }

    [Fact]
    public void Discovery_MmdWithoutHeader_IsSkipped()
    {
        var fake = Fake().Add("x.mmd", "%% just a comment\n\n").Add("a.svg", Svg);
        var result = Load(fake);
        Assert.Empty(Ok(result).Macros);
        Assert.Contains(result.Warnings, w => w.RelativePath == "x.mmd");
    }

    [Fact]
    public void OtherFiles_AndHiddenFiles_AreIgnored()
    {
        var fake = Fake().Add("readme.md", "hi").Add("logo.png", "x").Add(".secret.svg", Svg).Add("a.svg", Svg);
        Assert.Equal(new[] { "a" }, Ok(Load(fake)).Icons.Select(i => i.Name));
    }

    // ------------------------------------------------------------ walk rules and limits

    [Fact]
    public void Depth_UpToThreeFolderLevels()
    {
        var fake = Fake().Add("l1/l2/l3/ok.svg", Svg).Add("l1/l2/l3/l4/deep.svg", Svg);
        Assert.Equal(new[] { "ok" }, Ok(Load(fake)).Icons.Select(i => i.Name));
    }

    [Theory]
    [InlineData(".git")]
    [InlineData("node_modules")]
    [InlineData("bin")]
    [InlineData("obj")]
    [InlineData(".hidden")]
    [InlineData("Node_Modules")]
    public void SkippedFolders_AreNotRead(string folder)
    {
        var fake = Fake().Add(folder + "/x.svg", Svg).Add("sub/" + folder + "/y.svg", Svg).Add("a.svg", Svg);
        Assert.Equal(new[] { "a" }, Ok(Load(fake)).Icons.Select(i => i.Name));
        Assert.True(LocalIconPackLoaderService.IsSkippedFolderName(folder));
    }

    [Fact]
    public void MoreThan500Svgs_StopsWithWarning()
    {
        var fake = Fake();
        for (var i = 0; i < 510; i++) fake.Add($"i{i:D3}.svg", Svg);
        var result = Load(fake);
        Assert.Equal(LocalIconPackLoaderService.MaxIcons, Ok(result).Icons.Count);
        Assert.Contains(result.Warnings, w => w.Message.Contains("more than 500"));
    }

    [Fact]
    public void MoreThan100Macros_StopsWithWarning()
    {
        var fake = Fake();
        for (var i = 0; i < 105; i++) fake.Add($"m{i:D3}.mmd", FlowMacro);
        var result = Load(fake);
        Assert.Equal(LocalIconPackLoaderService.MaxMacros, Ok(result).Macros.Count);
        Assert.Contains(result.Warnings, w => w.Message.Contains("more than 100"));
    }

    [Fact]
    public void OversizedSvg_IsSkipped()
    {
        var huge = Svg.Replace("</svg>", "<text>" + new string('x', 260 * 1024) + "</text></svg>");
        var fake = Fake().Add("huge.svg", huge).Add("a.svg", Svg);
        var result = Load(fake);
        Assert.Single(Ok(result).Icons);
        Assert.Contains(result.Warnings, w => w.RelativePath == "huge.svg" && w.Message == "larger than 256 KB, skipped");
    }

    [Fact]
    public void OversizedMacro_IsSkipped()
    {
        var fake = Fake().Add("big.mmd", FlowMacro + "%% " + new string('x', 70 * 1024)).Add("a.svg", Svg);
        var result = Load(fake);
        Assert.Empty(Ok(result).Macros);
        Assert.Contains(result.Warnings, w => w.RelativePath == "big.mmd" && w.Message.Contains("64 KB"));
    }

    [Fact]
    public void TotalReadCap_StopsReading()
    {
        var padded = Svg.Replace("</svg>", "<text>" + new string('x', 250 * 1024) + "</text></svg>");
        var fake = Fake();
        for (var i = 0; i < 70; i++) fake.Add($"p{i:D2}.svg", padded);
        var result = Load(fake);
        Assert.InRange(Ok(result).Icons.Count, 60, 66);
        Assert.Contains(result.Warnings, w => w.Message.Contains("16 MB"));
    }

    // ------------------------------------------------------------ sanitization

    [Fact]
    public void MaliciousSvg_IsCleanedAndKeptWithWarning()
    {
        var evil = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" onload=\"alert(1)\"><script>alert(2)</script><path d=\"M0 0h4\"/></svg>";
        var result = Load(Fake().Add("logo.svg", evil));
        var icon = Assert.Single(Ok(result).Icons);
        Assert.DoesNotContain("script", icon.SvgBody);
        Assert.DoesNotContain("alert", icon.SvgBody);
        var warning = Assert.Single(result.Warnings, w => w.RelativePath == "logo.svg");
        Assert.StartsWith("cleaned: removed ", warning.Message);
        Assert.Contains("<script> element", warning.Message);
    }

    [Theory]
    [InlineData("<!DOCTYPE svg [<!ENTITY x \"y\">]><svg xmlns=\"http://www.w3.org/2000/svg\"/>", "DOCTYPE")]
    [InlineData("<html/>", "not <svg>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><path>", "well-formed")]
    public void RejectedSvg_IsSkippedWithReason(string content, string reason)
    {
        var result = Load(Fake().Add("bad.svg", content).Add("a.svg", Svg));
        Assert.Single(Ok(result).Icons);
        var warning = Assert.Single(result.Warnings, w => w.RelativePath == "bad.svg");
        Assert.StartsWith("skipped: ", warning.Message);
        Assert.Contains(reason, warning.Message);
    }

    [Fact]
    public void SvgWithoutDrawableContent_IsSkipped()
    {
        var result = Load(Fake().Add("empty.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>x</script></svg>").Add("a.svg", Svg));
        Assert.Single(Ok(result).Icons);
        Assert.Contains(result.Warnings, w => w.RelativePath == "empty.svg" && w.Message.Contains("no drawable content"));
    }

    [Fact]
    public void ViewBoxAndBody_ComeFromTheSanitizedFile()
    {
        var content = "\uFEFF<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"48\" height=\"48\"><circle cx=\"24\" cy=\"24\" r=\"20\"/></svg>";
        var icon = Assert.Single(Ok(Load(Fake().Add("c.svg", content))).Icons);
        Assert.Equal("0 0 48 48", icon.ViewBox);
        Assert.Equal("<circle cx=\"24\" cy=\"24\" r=\"20\" />", icon.SvgBody);
    }

    // ------------------------------------------------------------ containment

    [Fact]
    public void SymlinkedFile_PointingOutside_IsSkipped()
    {
        var fake = Fake().Add("link.svg", Svg).Add("a.svg", Svg);
        fake.Links["link.svg"] = "/etc/secret.svg";
        var result = Load(fake);
        Assert.Equal(new[] { "a" }, Ok(result).Icons.Select(i => i.Name));
        Assert.Contains(result.Warnings, w => w.RelativePath == "link.svg" && w.Message.Contains(LocalIconPackLoaderService.OutsideFolderMessage));
    }

    [Fact]
    public void SymlinkedFolder_PointingOutside_SkipsItsFiles()
    {
        var fake = Fake().Add("linked/x.svg", Svg).Add("a.svg", Svg);
        fake.Links["linked"] = "/home/someone/private";
        var result = Load(fake);
        Assert.Equal(new[] { "a" }, Ok(result).Icons.Select(i => i.Name));
        Assert.Contains(result.Warnings, w => w.RelativePath == "linked/x.svg");
    }

    [Fact]
    public void Symlink_PointingInside_IsKept()
    {
        var fake = Fake().Add("alias.svg", Svg).Add("real/a.svg", Svg);
        fake.Links["alias.svg"] = Path.Combine(Path.GetFullPath(Root), "real", "a.svg");
        Assert.Equal(2, Ok(Load(fake)).Icons.Count);
    }

    [Fact]
    public void EnumeratedPathOutsideRoot_IsSkipped()
    {
        var fake = Fake().Add("a.svg", Svg);
        fake.ExtraEnumerated.Add(Path.GetFullPath("/packs/acme-evil/x.svg"));
        var result = Load(fake);
        Assert.Single(Ok(result).Icons);
        Assert.Contains(result.Warnings, w => w.Message.Contains(LocalIconPackLoaderService.OutsideFolderMessage));
    }

    [Fact]
    public void RootThatIsALinkElsewhere_IsRefused()
    {
        var fake = Fake().Add("a.svg", Svg);
        fake.Links[""] = "/somewhere/else";
        var result = Load(fake);
        Assert.False(result.Success);
        Assert.Contains("link", result.Error);
    }

    // ------------------------------------------------------------ folder checks and robustness

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoFolder_Fails(string? folder)
    {
        var result = new LocalIconPackLoaderService(Fake()).LoadFolder(folder);
        Assert.False(result.Success);
        Assert.Null(result.Pack);
        Assert.Equal("Choose a folder.", result.Error);
    }

    [Fact]
    public void MissingFolder_Fails()
    {
        var fake = Fake();
        fake.RootExists = false;
        var result = Load(fake);
        Assert.False(result.Success);
        Assert.Contains("not found", result.Error);
    }

    [Fact]
    public void DriveRoot_IsTooBroad()
    {
        var root = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()))!;
        var result = new LocalIconPackLoaderService(new FakeIconPackFileSource(root)).LoadFolder(root);
        Assert.False(result.Success);
        Assert.Contains("too broad", result.Error);
    }

    [Fact]
    public void UserProfile_IsTooBroad()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(profile)) return;
        var result = new LocalIconPackLoaderService(new FakeIconPackFileSource(profile)).LoadFolder(profile);
        Assert.False(result.Success);
        Assert.Contains("too broad", result.Error);
    }

    [Fact]
    public void EmptyFolder_Fails()
    {
        var result = Load(Fake().Add("readme.txt", "x"));
        Assert.False(result.Success);
        Assert.Contains("No SVG icons", result.Error);
    }

    [Theory]
    [InlineData(Root)]
    [InlineData(Root + "/")]
    [InlineData("\\packs\\acme")]
    public void RootForms_AllWork(string folder)
    {
        if (folder.Contains('\\') && !OperatingSystem.IsWindows()) return; // '\' is not a separator on Linux
        var fake = Fake().Add("x\\y.svg", Svg);
        var pack = Ok(Load(fake, folder));
        Assert.Equal("y", Assert.Single(pack.Icons).Name);
        Assert.Equal(Path.GetFullPath(Root), pack.SourceFolder);
    }

    [Fact]
    public void FullPathRoot_Works()
    {
        var pack = Ok(Load(Fake().Add("a.svg", Svg), Path.GetFullPath(Root)));
        Assert.Single(pack.Icons);
    }

    [Fact]
    public void ReadErrors_BecomeWarnings()
    {
        var fake = Fake().Add("locked.svg", Svg).Add("a.svg", Svg);
        fake.Throwing.Add("locked.svg");
        var result = Load(fake);
        Assert.Single(Ok(result).Icons);
        Assert.Contains(result.Warnings, w => w.RelativePath == "locked.svg" && w.Message.Contains("could not be read"));
    }

    [Fact]
    public void EnumerationErrors_NeverThrow()
    {
        var fake = Fake().Add("a.svg", Svg);
        fake.ThrowOnEnumerate = true;
        var result = Load(fake);
        Assert.False(result.Success);
        Assert.Contains(result.Warnings, w => w.Message.Contains("could not be listed"));
    }

    [Fact]
    public void PackId_IsSlugOfFolderName_AndFitsIconIdPattern()
    {
        var root = "/packs/My Company Icons (2027) — Extended Edition";
        var fake = new FakeIconPackFileSource(root).Add("Some Icon.svg", Svg);
        var pack = Ok(new LocalIconPackLoaderService(fake).LoadFolder(root));
        Assert.StartsWith("local-my-company-icons-", pack.Id);
        Assert.True(pack.Id.Length <= 28);
        Assert.Equal("My Company Icons (2027) — Extended Edition", pack.DisplayName);
        Assert.All(pack.Icons, i => Assert.Matches(IconPackCatalogService.IconIdPattern, i.Id));
        Assert.True(new IconPackCatalogService().AddOrReplaceLocalPack(pack));
    }

    [Theory]
    [InlineData("API Gateway", "api-gateway")]
    [InlineData("  --Hello__World--  ", "hello-world")]
    [InlineData("Ünïcødé", "n-c-d")]
    [InlineData("***", null)]
    [InlineData(null, null)]
    public void Slugify_Rules(string? input, string? expected)
    {
        Assert.Equal(expected, LocalIconPackLoaderService.Slugify(input));
    }

    // ------------------------------------------------------------ real folders

    [Fact]
    public void RealFolder_ManifestIconsAndMacros()
    {
        var folder = TempFolder("acme");
        Directory.CreateDirectory(Path.Combine(folder, "icons"));
        Directory.CreateDirectory(Path.Combine(folder, "macros"));
        File.WriteAllText(Path.Combine(folder, "pack.json"), Manifest);
        File.WriteAllText(Path.Combine(folder, "icons", "api.svg"), Svg);
        File.WriteAllText(Path.Combine(folder, "icons", "db.svg"), Svg);
        File.WriteAllText(Path.Combine(folder, "macros", "edge.mmd"), FlowMacro);

        var result = new LocalIconPackLoaderService().LoadFolder(folder);
        var pack = Ok(result);
        Assert.Equal("local-acme", pack.Id);
        Assert.Equal(2, pack.Icons.Count);
        Assert.Single(pack.Macros);
        Assert.Equal(Path.GetFullPath(folder), pack.SourceFolder);
    }

    [Fact]
    public void RealFolder_DiscoverySkipsNodeModulesAndDeepFolders()
    {
        var folder = TempFolder("discover");
        Directory.CreateDirectory(Path.Combine(folder, "node_modules"));
        Directory.CreateDirectory(Path.Combine(folder, "a", "b", "c", "d"));
        File.WriteAllText(Path.Combine(folder, "node_modules", "x.svg"), Svg);
        File.WriteAllText(Path.Combine(folder, "a", "b", "c", "ok.svg"), Svg);
        File.WriteAllText(Path.Combine(folder, "a", "b", "c", "d", "deep.svg"), Svg);
        File.WriteAllText(Path.Combine(folder, "top.svg"), Svg);

        var pack = Ok(new LocalIconPackLoaderService().LoadFolder(folder));
        Assert.Equal(new[] { "ok", "top" }, pack.Icons.Select(i => i.Name));
        Assert.Equal("local-discover", pack.Id);
    }

    [Fact]
    public void RealFolder_SymlinkEscape_IsSkipped()
    {
        var outside = TempFolder("outside");
        var secret = Path.Combine(outside, "secret.svg");
        File.WriteAllText(secret, Svg);
        var folder = TempFolder("linked");
        File.WriteAllText(Path.Combine(folder, "ok.svg"), Svg);
        try
        {
            File.CreateSymbolicLink(Path.Combine(folder, "escape.svg"), secret);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return; // symlinks need privileges on some Windows machines
        }

        var result = new LocalIconPackLoaderService().LoadFolder(folder);
        Assert.Equal(new[] { "ok" }, Ok(result).Icons.Select(i => i.Name));
        Assert.Contains(result.Warnings, w => w.RelativePath == "escape.svg" && w.Message.Contains(LocalIconPackLoaderService.OutsideFolderMessage));
    }

    [Fact]
    public void RealFolder_MissingFolder_Fails()
    {
        var result = new LocalIconPackLoaderService().LoadFolder(Path.Combine(Path.GetTempPath(), "mdd-nope-" + Guid.NewGuid().ToString("N")));
        Assert.False(result.Success);
        Assert.Contains("not found", result.Error);
    }
}
