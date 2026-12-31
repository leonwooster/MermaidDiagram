using System.Text;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Session restore (Data\session.json): capture from open tabs, JSON round trip, corrupt-file
/// handling, and the restore plan (missing files, duplicates, active index).
/// </summary>
public sealed class SessionServiceTests : IDisposable
{
    private readonly string _folder;

    public SessionServiceTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "mdapp-session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    private string SessionPath => Path.Combine(_folder, "session.json");

    private static TabState Tab(string path, double scrollTop = 0, double scrollLeft = 0, int firstLine = 0, double editorScroll = 0) => new()
    {
        FilePath = path,
        ScrollTop = scrollTop,
        ScrollLeft = scrollLeft,
        EditorFirstLine = firstLine,
        EditorVerticalScroll = editorScroll
    };

    #region Capture

    [Fact]
    public void Capture_SkipsUntitledTabs_KeepsOrder_MapsActiveIndex()
    {
        var a = Tab(@"C:\docs\a.md");
        var untitled = Tab(string.Empty);
        var b = Tab(@"C:\docs\b.mmd", scrollTop: 120, scrollLeft: 4, firstLine: 7, editorScroll: 88.5);

        var state = SessionService.Capture(new[] { a, untitled, b }, b.Id);

        Assert.Equal(new[] { @"C:\docs\a.md", @"C:\docs\b.mmd" }, state.Tabs.Select(t => t.FilePath));
        Assert.Equal(1, state.ActiveIndex);
        Assert.Equal(120, state.Tabs[1].PreviewScrollY);
        Assert.Equal(4, state.Tabs[1].PreviewScrollX);
        Assert.Equal(7, state.Tabs[1].EditorFirstLine);
        Assert.Equal(88.5, state.Tabs[1].EditorVerticalScroll);
    }

    [Fact]
    public void Capture_ActiveUntitled_PicksNearestFileTabBefore()
    {
        var a = Tab(@"C:\a.md");
        var b = Tab(@"C:\b.md");
        var untitled = Tab(string.Empty);
        var c = Tab(@"C:\c.md");

        var state = SessionService.Capture(new[] { a, b, untitled, c }, untitled.Id);

        Assert.Equal(1, state.ActiveIndex); // b
    }

    [Fact]
    public void Capture_ActiveUntitledFirst_PicksFirstFileTabAfter()
    {
        var untitled = Tab(string.Empty);
        var a = Tab(@"C:\a.md");

        var state = SessionService.Capture(new[] { untitled, a }, untitled.Id);

        Assert.Equal(0, state.ActiveIndex);
    }

    [Fact]
    public void Capture_OnlyUntitled_IsEmpty()
    {
        var state = SessionService.Capture(new[] { Tab(string.Empty) }, null);

        Assert.True(state.IsEmpty);
        Assert.Equal(-1, state.ActiveIndex);
    }

    [Fact]
    public void Capture_DuplicatePaths_KeptOnce()
    {
        var a = Tab(@"C:\Docs\A.md");
        var dup = Tab(@"c:\docs\a.md");

        var state = SessionService.Capture(new[] { a, dup }, dup.Id);

        Assert.Single(state.Tabs);
        Assert.Equal(0, state.ActiveIndex);
    }

    [Fact]
    public void Capture_NonFiniteScroll_BecomesZero()
    {
        var a = Tab(@"C:\a.md", scrollTop: double.NaN, scrollLeft: double.PositiveInfinity, editorScroll: double.NegativeInfinity);

        var state = SessionService.Capture(new[] { a }, a.Id);

        Assert.Equal(0, state.Tabs[0].PreviewScrollY);
        Assert.Equal(0, state.Tabs[0].PreviewScrollX);
        Assert.Equal(0, state.Tabs[0].EditorVerticalScroll);
    }

    #endregion

    #region JSON / disk

    [Fact]
    public void SaveThenLoad_RoundTripsEverything()
    {
        var service = new SessionService(SessionPath);
        var state = new SessionState(SessionState.CurrentVersion, new[]
        {
            new SessionTab(@"C:\docs\notes.md", 12.5, 300.25, 42, 777.75),
            new SessionTab(@"D:\ünïcödé\diagram.mmd")
        }, 1);

        Assert.True(service.Save(state));
        var loaded = service.Load();

        Assert.Equal(1, loaded.ActiveIndex);
        Assert.Equal(state.Tabs, loaded.Tabs);
        Assert.False(File.Exists(SessionPath + ".tmp"));
    }

    [Fact]
    public void Load_MissingFile_IsEmpty()
    {
        var loaded = new SessionService(SessionPath).Load();

        Assert.True(loaded.IsEmpty);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1,2,3]")]
    [InlineData("\"just a string\"")]
    [InlineData("{\"tabs\": 5}")]
    [InlineData("{\"version\": 1}")]
    public void Load_CorruptFile_ReturnsEmpty_AndBacksUpAsCorrupt(string json)
    {
        File.WriteAllText(SessionPath, json);

        var loaded = new SessionService(SessionPath).Load();

        Assert.True(loaded.IsEmpty);
        Assert.False(File.Exists(SessionPath));
        Assert.Equal(json, File.ReadAllText(SessionPath + ".corrupt"));
    }

    [Fact]
    public void Load_CorruptFile_ReplacesOlderCorruptBackup()
    {
        File.WriteAllText(SessionPath + ".corrupt", "old");
        File.WriteAllText(SessionPath, "{{{");

        new SessionService(SessionPath).Load();

        Assert.Equal("{{{", File.ReadAllText(SessionPath + ".corrupt"));
    }

    [Fact]
    public void Load_EmptyFile_IsTreatedAsCorrupt()
    {
        File.WriteAllText(SessionPath, "   ");

        var loaded = new SessionService(SessionPath).Load();

        Assert.True(loaded.IsEmpty);
        Assert.True(File.Exists(SessionPath + ".corrupt"));
    }

    [Fact]
    public void TryParse_ToleratesNewerVersion_UnknownFields_AndBadValues()
    {
        const string json = """
        {
          "version": 7,
          "futureField": { "x": 1 },
          "activeIndex": 1,
          "tabs": [
            { "filePath": "C:\\a.md", "previewScrollY": "15.5", "previewScrollX": -3, "editorFirstLine": 2.9, "extra": true },
            { "filePath": "" },
            { "noPath": 1 },
            42,
            { "FILEPATH": "C:\\b.md", "previewScrollY": "nonsense" },
          ]
        }
        """;

        Assert.True(SessionService.TryParse(json, out var state));

        Assert.Equal(7, state.Version);
        Assert.Equal(1, state.ActiveIndex);
        Assert.Equal(new[] { @"C:\a.md", @"C:\b.md" }, state.Tabs.Select(t => t.FilePath));
        Assert.Equal(15.5, state.Tabs[0].PreviewScrollY);
        Assert.Equal(0, state.Tabs[0].PreviewScrollX);   // negative clamped
        Assert.Equal(2, state.Tabs[0].EditorFirstLine);  // truncated
        Assert.Equal(0, state.Tabs[1].PreviewScrollY);   // unparseable
    }

    [Fact]
    public void TryParse_MissingVersionAndActiveIndex_UsesDefaults()
    {
        Assert.True(SessionService.TryParse("{\"tabs\":[{\"filePath\":\"C:\\\\x.md\"}]}", out var state));

        Assert.Equal(SessionState.CurrentVersion, state.Version);
        Assert.Equal(0, state.ActiveIndex);
    }

    [Fact]
    public void Serialize_WritesVersionAndInvariantNumbers()
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var json = SessionService.Serialize(new SessionState(1, new[] { new SessionTab(@"C:\a.md", 1.5, 2.5) }, 0));

            Assert.Contains("\"version\": 1", json);
            Assert.Contains("1.5", json);
            Assert.DoesNotContain("1,5", json);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Save_CreatesMissingFolder()
    {
        var nested = Path.Combine(_folder, "deep", "er", "session.json");

        Assert.True(new SessionService(nested).Save(SessionState.Empty));
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Save_IsUtf8WithoutBom()
    {
        new SessionService(SessionPath).Save(new SessionState(1, new[] { new SessionTab(@"C:\é.md") }, 0));

        var bytes = File.ReadAllBytes(SessionPath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Contains("é.md", Encoding.UTF8.GetString(bytes));
    }

    #endregion

    #region Plan

    private static SessionState State(int active, params string[] paths) =>
        new(SessionState.CurrentVersion, paths.Select(p => new SessionTab(p)).ToList(), active);

    [Fact]
    public void Plan_AllPresent_KeepsOrderAndActive()
    {
        var plan = SessionService.Plan(State(1, "a", "b", "c"), _ => true);

        Assert.Equal(new[] { "a", "b", "c" }, plan.Tabs.Select(t => t.FilePath));
        Assert.Equal(1, plan.ActiveIndex);
        Assert.Empty(plan.MissingPaths);
    }

    [Fact]
    public void Plan_SkipsMissingFiles_AndReportsThem()
    {
        var plan = SessionService.Plan(State(0, "a", "gone1", "b", "gone2"), p => !p.StartsWith("gone"));

        Assert.Equal(new[] { "a", "b" }, plan.Tabs.Select(t => t.FilePath));
        Assert.Equal(new[] { "gone1", "gone2" }, plan.MissingPaths);
    }

    [Fact]
    public void Plan_ActiveMissing_MovesToNextSurvivor()
    {
        var plan = SessionService.Plan(State(1, "a", "gone", "b"), p => p != "gone");

        Assert.Equal("b", plan.Tabs[plan.ActiveIndex].FilePath);
    }

    [Fact]
    public void Plan_ActiveMissingAtEnd_MovesToPreviousSurvivor()
    {
        var plan = SessionService.Plan(State(2, "a", "b", "gone"), p => p != "gone");

        Assert.Equal("b", plan.Tabs[plan.ActiveIndex].FilePath);
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(99)]
    public void Plan_OutOfRangeActiveIndex_IsClamped(int active)
    {
        var plan = SessionService.Plan(State(active, "a", "b"), _ => true);

        Assert.InRange(plan.ActiveIndex, 0, 1);
    }

    [Fact]
    public void Plan_DedupesCaseInsensitively_FirstWins()
    {
        var plan = SessionService.Plan(State(2, @"C:\Docs\A.md", @"C:\b.md", @"c:\docs\a.MD"), _ => true);

        Assert.Equal(2, plan.Tabs.Count);
        Assert.Equal(@"C:\Docs\A.md", plan.Tabs[0].FilePath);
        Assert.InRange(plan.ActiveIndex, 0, 1);
    }

    [Fact]
    public void Plan_NothingSurvives_EmptyWithMissingList()
    {
        var plan = SessionService.Plan(State(0, "x", "y"), _ => false);

        Assert.Empty(plan.Tabs);
        Assert.Equal(-1, plan.ActiveIndex);
        Assert.Equal(2, plan.MissingPaths.Count);
    }

    [Fact]
    public void Plan_CheckerThrows_TreatedAsMissing()
    {
        var plan = SessionService.Plan(State(0, "ok", "boom"), p => p == "boom" ? throw new IOException("denied") : true);

        Assert.Equal(new[] { "ok" }, plan.Tabs.Select(t => t.FilePath));
        Assert.Equal(new[] { "boom" }, plan.MissingPaths);
    }

    [Fact]
    public void Plan_EmptyOrNullState_IsEmpty()
    {
        Assert.Same(SessionRestorePlan.Empty, SessionService.Plan(null, _ => true));
        Assert.Same(SessionRestorePlan.Empty, SessionService.Plan(SessionState.Empty, _ => true));
    }

    [Fact]
    public void Plan_CapsTabCount()
    {
        var paths = Enumerable.Range(0, SessionService.MaxTabs + 25).Select(i => $"f{i}.md").ToArray();

        var plan = SessionService.Plan(State(0, paths), _ => true);

        Assert.Equal(SessionService.MaxTabs, plan.Tabs.Count);
    }

    [Fact]
    public void Plan_UsesRealFileChecks_ForDeletedAndUnreadableFiles()
    {
        var present = Path.Combine(_folder, "present.md");
        File.WriteAllText(present, "# hi");
        var deleted = Path.Combine(_folder, "deleted.md");

        var plan = SessionService.Plan(State(1, present, deleted), SessionService.IsReadableFile);

        Assert.Equal(new[] { present }, plan.Tabs.Select(t => t.FilePath));
        Assert.Equal(0, plan.ActiveIndex);
        Assert.Equal(new[] { deleted }, plan.MissingPaths);
    }

    [Fact]
    public void IsReadableFile_FalseForDirectoriesAndGarbage()
    {
        Assert.False(SessionService.IsReadableFile(_folder));
        Assert.False(SessionService.IsReadableFile(string.Empty));
        Assert.False(SessionService.IsReadableFile("\0bad"));
    }

    private static readonly string[] PropertyNames = { "a", "b", "c", "d", "A", "missing1", "missing2" };

    [Property(MaxTest = 200)]
    public bool Plan_Property_NeverReturnsMissingFile_ActiveAlwaysInRange(int[] picks, int active)
    {
        var paths = (picks ?? Array.Empty<int>()).Select(i => PropertyNames[System.Math.Abs(i % PropertyNames.Length)]).ToArray();
        var plan = SessionService.Plan(State(active, paths), p => !p.StartsWith("missing"));

        var noMissing = plan.Tabs.All(t => !t.FilePath.StartsWith("missing"));
        var activeOk = plan.Tabs.Count == 0 ? plan.ActiveIndex == -1 : plan.ActiveIndex >= 0 && plan.ActiveIndex < plan.Tabs.Count;
        var distinct = plan.Tabs.Select(t => t.FilePath.ToLowerInvariant()).Distinct().Count() == plan.Tabs.Count;
        return noMissing && activeOk && distinct;
    }

    [Fact]
    public void DescribeMissing_SingularAndPlural()
    {
        Assert.Null(SessionService.DescribeMissing(Array.Empty<string>()));
        Assert.Contains("notes.md", SessionService.DescribeMissing(new[] { Path.Combine("x", "notes.md") }));
        Assert.StartsWith("2 files", SessionService.DescribeMissing(new[] { "a", "b" }));
    }

    #endregion
}
