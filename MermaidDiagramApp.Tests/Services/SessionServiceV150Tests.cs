using System.Globalization;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v1.5 session.json additions (splitCompare, recentlyClosed) and the backward-compatibility
/// contract: verbatim v1.2 / v1.3 / v1.4 files load unchanged, a v1.5 file still yields its tabs
/// to the v1.4 reader, the format stays "version": 1 and damaged v1.5 blocks never lose the tabs.
/// </summary>
public sealed class SessionServiceV150Tests : IDisposable
{
    private readonly string _folder;

    public SessionServiceV150Tests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "SessionServiceV150Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch { /* best effort */ }
    }

    #region Fixtures (verbatim files written by older builds)

    // v1.2: path-only tabs (no scroll fields yet)
    private const string V12Session = """
        {
          "version": 1,
          "activeIndex": 1,
          "tabs": [
            {
              "filePath": "C:\\docs\\readme.md"
            },
            {
              "filePath": "C:\\docs\\flow.mmd"
            }
          ]
        }
        """;

    // v1.3: preview scroll positions
    private const string V13Session = """
        {
          "version": 1,
          "activeIndex": 0,
          "tabs": [
            {
              "filePath": "C:\\work\\arch.md",
              "previewScrollX": 0,
              "previewScrollY": 340.5
            },
            {
              "filePath": "D:\\notes\\ideas.markdown",
              "previewScrollX": 12,
              "previewScrollY": 0
            }
          ]
        }
        """;

    // v1.4: full tab records (editor position too)
    private const string V14Session = """
        {
          "version": 1,
          "activeIndex": 2,
          "tabs": [
            {
              "filePath": "C:\\docs\\a.md",
              "previewScrollX": 0,
              "previewScrollY": 120.5,
              "editorFirstLine": 10,
              "editorVerticalScroll": 60
            },
            {
              "filePath": "C:\\docs\\b.mmd",
              "previewScrollX": 4,
              "previewScrollY": 0,
              "editorFirstLine": 0,
              "editorVerticalScroll": 0
            },
            {
              "filePath": "C:\\docs\\c.md",
              "previewScrollX": 0,
              "previewScrollY": 9,
              "editorFirstLine": 3,
              "editorVerticalScroll": 12.25
            }
          ]
        }
        """;

    // v1.5: the same tabs plus both optional blocks
    private const string V15Session = """
        {
          "version": 1,
          "activeIndex": 1,
          "tabs": [
            { "filePath": "C:\\docs\\a.md", "previewScrollX": 0, "previewScrollY": 120.5,
              "editorFirstLine": 10, "editorVerticalScroll": 60 },
            { "filePath": "C:\\docs\\b.md", "previewScrollX": 0, "previewScrollY": 0,
              "editorFirstLine": 0, "editorVerticalScroll": 0 }
          ],
          "splitCompare": {
            "isOpen": true,
            "source": "tab",
            "filePath": "C:\\docs\\a.md",
            "view": "source",
            "ratio": 0.4
          },
          "recentlyClosed": [
            { "filePath": "C:\\docs\\old.md", "index": 2,
              "editorFirstLine": 5, "editorVerticalScroll": 20, "previewScrollX": 1, "previewScrollY": 2 }
          ]
        }
        """;

    #endregion

    #region Backward compatibility

    [Fact]
    public void V12File_LoadsTabsAndActiveIndex_WithCompareClosedAndNoHistory()
    {
        Assert.True(SessionService.TryParse(V12Session, out var state));

        Assert.Equal(new[] { @"C:\docs\readme.md", @"C:\docs\flow.mmd" }, state.Tabs.Select(t => t.FilePath));
        Assert.Equal(1, state.ActiveIndex);
        Assert.All(state.Tabs, t => Assert.Equal(new SessionTab(t.FilePath), t));
        Assert.Null(state.SplitCompare);
        Assert.Empty(state.RecentlyClosed);
    }

    [Fact]
    public void V13File_LoadsPreviewScroll_WithCompareClosedAndNoHistory()
    {
        Assert.True(SessionService.TryParse(V13Session, out var state));

        Assert.Equal(new[]
        {
            new SessionTab(@"C:\work\arch.md", 0, 340.5),
            new SessionTab(@"D:\notes\ideas.markdown", 12, 0)
        }, state.Tabs);
        Assert.Equal(0, state.ActiveIndex);
        Assert.Null(state.SplitCompare);
        Assert.Empty(state.RecentlyClosed);
    }

    [Fact]
    public void V14File_LoadsIdenticalTabs_WithCompareClosedAndNoHistory()
    {
        Assert.True(SessionService.TryParse(V14Session, out var state));

        Assert.Equal(new[]
        {
            new SessionTab(@"C:\docs\a.md", 0, 120.5, 10, 60),
            new SessionTab(@"C:\docs\b.mmd", 4, 0, 0, 0),
            new SessionTab(@"C:\docs\c.md", 0, 9, 3, 12.25)
        }, state.Tabs);
        Assert.Equal(2, state.ActiveIndex);
        Assert.Equal(1, state.Version);
        Assert.Null(state.SplitCompare);
        Assert.Empty(state.RecentlyClosed);
    }

    [Fact]
    public void V14File_ParsesToTheSameTabsAsTheV14Reader()
    {
        Assert.True(SessionService.TryParse(V14Session, out var state));
        Assert.True(V14Reader.TryParse(V14Session, out var legacyTabs, out var legacyActive));

        Assert.Equal(legacyTabs, state.Tabs);
        Assert.Equal(legacyActive, state.ActiveIndex);
    }

    [Fact]
    public void V15File_ReadByTheUnchangedV14Reader_StillYieldsItsTabs()
    {
        Assert.True(V14Reader.TryParse(V15Session, out var tabs, out var active));

        Assert.Equal(new[] { @"C:\docs\a.md", @"C:\docs\b.md" }, tabs.Select(t => t.FilePath));
        Assert.Equal(1, active);
        Assert.Equal(120.5, tabs[0].PreviewScrollY);
    }

    [Fact]
    public void V15FileWrittenByThisBuild_ReadByTheV14Reader_StillYieldsItsTabs()
    {
        var state = new SessionState(1, new[] { new SessionTab(@"C:\a.md", 1, 2, 3, 4), new SessionTab(@"C:\b.md") }, 1)
        {
            SplitCompare = new SplitCompareSession(true, CompareSourceKind.File, @"C:\ref.md", CompareViewMode.Preview, 0.5),
            RecentlyClosed = new[] { new ClosedTabEntry(@"C:\old.md", 1) }
        };

        Assert.True(V14Reader.TryParse(SessionService.Serialize(state), out var tabs, out var active));

        Assert.Equal(state.Tabs, tabs);
        Assert.Equal(1, active);
    }

    [Fact]
    public void Serialize_KeepsVersionOne_EvenWithV15Blocks()
    {
        var state = new SessionState(7, new[] { new SessionTab(@"C:\a.md") }, 0)
        {
            SplitCompare = new SplitCompareSession(true, CompareSourceKind.Tab, @"C:\b.md"),
            RecentlyClosed = new[] { new ClosedTabEntry(@"C:\old.md") }
        };

        var json = SessionService.Serialize(state);

        Assert.Contains("\"version\": 1", json);
        Assert.Equal(1, SessionState.CurrentVersion);
    }

    [Fact]
    public void Serialize_WithoutV15State_WritesNoV15Properties()
    {
        var json = SessionService.Serialize(new SessionState(1, new[] { new SessionTab(@"C:\a.md") }, 0));

        Assert.DoesNotContain("splitCompare", json);
        Assert.DoesNotContain("recentlyClosed", json);
    }

    [Fact]
    public void ExistingPositionalConstructor_StillWorks_WithDefaults()
    {
        var state = new SessionState(1, Array.Empty<SessionTab>(), -1);

        Assert.Null(state.SplitCompare);
        Assert.Empty(state.RecentlyClosed);
        Assert.Empty(SessionState.Empty.RecentlyClosed);
    }

    #endregion

    #region Parsing v1.5 blocks

    [Fact]
    public void V15File_LoadsSplitCompareAndHistory()
    {
        Assert.True(SessionService.TryParse(V15Session, out var state));

        Assert.Equal(new SplitCompareSession(true, CompareSourceKind.Tab, @"C:\docs\a.md", CompareViewMode.Source, 0.4), state.SplitCompare);
        var entry = Assert.Single(state.RecentlyClosed);
        Assert.Equal(new ClosedTabEntry(@"C:\docs\old.md", 2, 5, 20, 1, 2), entry);
    }

    [Fact]
    public void RoundTrip_PreservesV15State()
    {
        var path = Path.Combine(_folder, "session.json");
        var service = new SessionService(path);
        var state = new SessionState(1, new[] { new SessionTab(@"C:\a.md", 1.5, 2.5, 3, 4.5) }, 0)
        {
            SplitCompare = new SplitCompareSession(true, CompareSourceKind.File, @"C:\réf\b.md", CompareViewMode.Source, 0.3),
            RecentlyClosed = new[] { new ClosedTabEntry(@"C:\x.md", 3, 7, 8.5, 1, 2), new ClosedTabEntry(@"C:\y.md") }
        };

        Assert.True(service.Save(state));
        var loaded = service.Load();

        Assert.Equal(state.Tabs, loaded.Tabs);
        Assert.Equal(state.SplitCompare, loaded.SplitCompare);
        Assert.Equal(state.RecentlyClosed, loaded.RecentlyClosed);
        Assert.Contains("réf", File.ReadAllText(path)); // not \u-escaped
    }

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("\"open\"")]
    [InlineData("[]")]
    public void SplitCompare_NotAnObject_IsClosed_AndTabsSurvive(string value)
    {
        var json = $$"""{ "version": 1, "activeIndex": 0, "tabs": [ { "filePath": "C:\\a.md" } ], "splitCompare": {{value}} }""";

        Assert.True(SessionService.TryParse(json, out var state));
        Assert.Null(state.SplitCompare);
        Assert.Single(state.Tabs);
    }

    [Theory]
    [InlineData("\"sideways\"")]
    [InlineData("3")]
    [InlineData("null")]
    public void SplitCompare_UnknownSource_IsClosed(string source)
    {
        var json = $$"""{ "tabs": [], "splitCompare": { "isOpen": true, "source": {{source}}, "filePath": "C:\\b.md" } }""";

        Assert.True(SessionService.TryParse(json, out var state));
        Assert.Null(state.SplitCompare);
    }

    [Fact]
    public void SplitCompare_UnknownView_IsPreview_AndMissingRatioIsDefault()
    {
        var json = """{ "tabs": [], "splitCompare": { "isOpen": true, "source": "FILE", "filePath": "C:\\b.md", "view": "3d" } }""";

        Assert.True(SessionService.TryParse(json, out var state));
        Assert.Equal(CompareViewMode.Preview, state.SplitCompare!.View);
        Assert.Equal(CompareSourceKind.File, state.SplitCompare.Source);
        Assert.Equal(0.5, state.SplitCompare.Ratio);
    }

    [Theory]
    [InlineData("0.1", 0.25)]
    [InlineData("0.9", 0.75)]
    [InlineData("0.6", 0.6)]
    [InlineData("\"0.33\"", 0.33)]
    [InlineData("\"NaN\"", 0.5)]
    [InlineData("\"wide\"", 0.5)]
    [InlineData("true", 0.5)]
    [InlineData("1e400", 0.5)]
    public void SplitCompare_Ratio_IsClampedOrDefaulted(string ratio, double expected)
    {
        var json = $$"""{ "tabs": [], "splitCompare": { "isOpen": true, "source": "tab", "filePath": "C:\\b.md", "ratio": {{ratio}} } }""";

        Assert.True(SessionService.TryParse(json, out var state));
        Assert.Equal(expected, state.SplitCompare!.Ratio, 6);
    }

    [Theory]
    [InlineData("false", false)]
    [InlineData("\"true\"", true)]
    [InlineData("1", false)]
    public void SplitCompare_IsOpen_ReadLeniently(string isOpen, bool expected)
    {
        var json = $$"""{ "tabs": [], "splitCompare": { "isOpen": {{isOpen}}, "source": "tab", "filePath": "C:\\b.md" } }""";

        Assert.True(SessionService.TryParse(json, out var state));
        Assert.Equal(expected, state.SplitCompare!.IsOpen);
    }

    [Fact]
    public void RecentlyClosed_DropsBadEntries_DuplicatesAndCapsAtTen()
    {
        var entries = new List<string>
        {
            """{ "filePath": "C:\\a.md", "index": 1 }""",
            """{ "filePath": 5 }""",
            """{ "index": 2 }""",
            "\"C:\\\\loose.md\"",
            "null",
            """{ "filePath": "  " }""",
            """{ "filePath": "c:\\A.MD", "index": 9 }""",
            """{ "filePath": "C:\\b.md", "index": -4, "editorFirstLine": "x", "previewScrollY": "15.5" }"""
        };
        for (var i = 0; i < 12; i++) entries.Add($$"""{ "filePath": "C:\\more{{i}}.md" }""");
        var json = "{ \"tabs\": [], \"recentlyClosed\": [" + string.Join(",", entries) + "] }";

        Assert.True(SessionService.TryParse(json, out var state));

        Assert.Equal(10, state.RecentlyClosed.Count);
        Assert.Equal(@"C:\a.md", state.RecentlyClosed[0].FilePath);
        Assert.Equal(1, state.RecentlyClosed[0].Index);
        Assert.Equal(new ClosedTabEntry(@"C:\b.md", 0, 0, 0, 0, 15.5), state.RecentlyClosed[1]);
        Assert.Equal(@"C:\more0.md", state.RecentlyClosed[2].FilePath);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("\"list\"")]
    [InlineData("null")]
    public void RecentlyClosed_NotAnArray_IsEmpty_AndTabsSurvive(string value)
    {
        var json = $$"""{ "activeIndex": 0, "tabs": [ { "filePath": "C:\\a.md" } ], "recentlyClosed": {{value}} }""";

        Assert.True(SessionService.TryParse(json, out var state));
        Assert.Empty(state.RecentlyClosed);
        Assert.Single(state.Tabs);
    }

    [Fact]
    public void Serialize_CapsRecentlyClosedAtTen_AndSkipsBlankPaths()
    {
        var history = Enumerable.Range(0, 15).Select(i => new ClosedTabEntry($@"C:\f{i}.md")).Prepend(new ClosedTabEntry(" ")).ToList();
        var json = SessionService.Serialize(new SessionState(1, Array.Empty<SessionTab>(), -1) { RecentlyClosed = history });

        Assert.True(SessionService.TryParse(json, out var state));
        Assert.Equal(10, state.RecentlyClosed.Count);
        Assert.Equal(@"C:\f0.md", state.RecentlyClosed[0].FilePath);
    }

    [Fact]
    public void Serialize_UsesInvariantNumbersForV15Blocks()
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
            var json = SessionService.Serialize(new SessionState(1, Array.Empty<SessionTab>(), -1)
            {
                SplitCompare = new SplitCompareSession(true, CompareSourceKind.Tab, @"C:\b.md", CompareViewMode.Preview, 0.35),
                RecentlyClosed = new[] { new ClosedTabEntry(@"C:\x.md", 0, 0, 1.25) }
            });

            Assert.Contains("0.35", json);
            Assert.Contains("1.25", json);
            Assert.DoesNotContain("0,35", json);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Load_V15FileWithDamagedBlocks_KeepsTabsAndDoesNotBackUpAsCorrupt()
    {
        var path = Path.Combine(_folder, "session.json");
        File.WriteAllText(path, """{ "version": 1, "activeIndex": 0, "tabs": [ { "filePath": "C:\\a.md" } ], "splitCompare": 7, "recentlyClosed": { "x": 1 } }""");

        var state = new SessionService(path).Load();

        Assert.Single(state.Tabs);
        Assert.False(File.Exists(path + ".corrupt"));
    }

    #endregion

    #region Capture

    [Fact]
    public void Capture_Overload_SetsCompareAndHistory_AndKeepsTabs()
    {
        var a = new TabState { FilePath = @"C:\a.md" };
        var b = new TabState { FilePath = @"C:\b.md" };
        var compare = new SplitCompareSession(true, CompareSourceKind.Tab, @"C:\a.md");
        var history = new[] { new ClosedTabEntry(@"C:\old.md", 1), new ClosedTabEntry(@"C:\OLD.md", 2), new ClosedTabEntry("") };

        var state = SessionService.Capture(new[] { a, b }, b.Id, compare, history);

        Assert.Equal(SessionService.Capture(new[] { a, b }, b.Id).Tabs, state.Tabs);
        Assert.Equal(1, state.ActiveIndex);
        Assert.Equal(compare, state.SplitCompare);
        Assert.Equal(new[] { new ClosedTabEntry(@"C:\old.md", 1) }, state.RecentlyClosed);
    }

    [Fact]
    public void Capture_Overload_NullsGiveDefaults()
    {
        var state = SessionService.Capture(new[] { new TabState { FilePath = @"C:\a.md" } }, null, null, null);

        Assert.Null(state.SplitCompare);
        Assert.Empty(state.RecentlyClosed);
    }

    [Fact]
    public void Capture_OriginalOverload_HasNoV15State()
    {
        var state = SessionService.Capture(new[] { new TabState { FilePath = @"C:\a.md" } }, null);

        Assert.Null(state.SplitCompare);
        Assert.Empty(state.RecentlyClosed);
    }

    #endregion

    #region PlanSplitCompare

    private static SessionState WithCompare(SplitCompareSession? compare) =>
        new(1, new[] { new SessionTab(@"C:\a.md"), new SessionTab(@"C:\b.md") }, 0) { SplitCompare = compare };

    [Fact]
    public void Plan_TabSource_RestoredAndNotActive_ComparesThatTab()
    {
        var state = WithCompare(new SplitCompareSession(true, CompareSourceKind.Tab, @"c:\B.md", CompareViewMode.Source, 0.9));

        var plan = SessionService.PlanSplitCompare(state, new[] { @"C:\a.md", @"C:\b.md" }, @"C:\a.md", _ => true);

        Assert.NotNull(plan);
        Assert.Equal(@"C:\b.md", plan!.FilePath); // the restored tab's spelling
        Assert.Equal(CompareViewMode.Source, plan.View);
        Assert.Equal(0.75, plan.Ratio);
    }

    [Fact]
    public void Plan_TabSource_NotRestored_IsClosed()
    {
        var state = WithCompare(new SplitCompareSession(true, CompareSourceKind.Tab, @"C:\gone.md"));
        Assert.Null(SessionService.PlanSplitCompare(state, new[] { @"C:\a.md" }, @"C:\a.md", _ => true));
    }

    [Fact]
    public void Plan_TabSource_IsTheActiveTab_IsClosed()
    {
        var state = WithCompare(new SplitCompareSession(true, CompareSourceKind.Tab, @"C:\a.md"));
        Assert.Null(SessionService.PlanSplitCompare(state, new[] { @"C:\a.md", @"C:\b.md" }, @"C:\A.md", _ => true));
    }

    [Fact]
    public void Plan_FileSource_ReadableOrMissing()
    {
        var state = WithCompare(new SplitCompareSession(true, CompareSourceKind.File, @"C:\ref.md"));

        Assert.NotNull(SessionService.PlanSplitCompare(state, Array.Empty<string>(), null, p => p == @"C:\ref.md"));
        Assert.Null(SessionService.PlanSplitCompare(state, Array.Empty<string>(), null, _ => false));
        Assert.Null(SessionService.PlanSplitCompare(state, Array.Empty<string>(), null, _ => throw new IOException()));
    }

    [Fact]
    public void Plan_ClosedMissingOrPathless_IsClosed()
    {
        var restored = new[] { @"C:\a.md", @"C:\b.md" };

        Assert.Null(SessionService.PlanSplitCompare(null, restored, null, _ => true));
        Assert.Null(SessionService.PlanSplitCompare(WithCompare(null), restored, null, _ => true));
        Assert.Null(SessionService.PlanSplitCompare(WithCompare(new SplitCompareSession(false, CompareSourceKind.Tab, @"C:\b.md")), restored, null, _ => true));
        Assert.Null(SessionService.PlanSplitCompare(WithCompare(new SplitCompareSession(true, CompareSourceKind.File, null)), restored, null, _ => true));
    }

    #endregion

    /// <summary>
    /// A frozen copy of the v1.4 <c>SessionService.TryParse</c> tab reading (version, activeIndex,
    /// tabs only), standing in for an older build opening a v1.5 file.
    /// </summary>
    private static class V14Reader
    {
        public static bool TryParse(string json, out List<SessionTab> tabs, out int activeIndex)
        {
            tabs = new List<SessionTab>();
            activeIndex = 0;
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!TryGet(root, "tabs", out var tabsElement) || tabsElement.ValueKind != JsonValueKind.Array) return false;
            activeIndex = TryGet(root, "activeIndex", out var a) && a.ValueKind == JsonValueKind.Number && a.TryGetInt32(out var active) ? active : 0;

            foreach (var item in tabsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!TryGet(item, "filePath", out var p) || p.ValueKind != JsonValueKind.String) continue;
                var path = p.GetString();
                if (string.IsNullOrWhiteSpace(path)) continue;
                tabs.Add(new SessionTab(path, Read(item, "previewScrollX"), Read(item, "previewScrollY"),
                    (int)System.Math.Clamp(Read(item, "editorFirstLine"), 0, int.MaxValue), Read(item, "editorVerticalScroll")));
            }
            return true;
        }

        private static bool TryGet(JsonElement element, string name, out JsonElement value)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static double Read(JsonElement element, string name)
        {
            if (!TryGet(element, name, out var value)) return 0;
            double result = 0;
            if (value.ValueKind == JsonValueKind.Number) value.TryGetDouble(out result);
            else if (value.ValueKind == JsonValueKind.String) double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
            return System.Math.Max(0, double.IsFinite(result) ? result : 0);
        }
    }
}
