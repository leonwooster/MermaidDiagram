using System.Linq;
using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public sealed class WalkthroughControllerTests
{
    private const string Source =
        "flowchart LR\n" +
        "    Client --> API --> DB\n" +
        "    %% @note Intro </script> here\n" +
        "    %% @step title=\"Request arrives\" show=Client,Client>API focus=API zoom=1.6\n" +
        "    %% @note The client calls the API.\n" +
        "    %% @step show=API>DB,DB focus=DB\n" +
        "    %% @step title=\"Whole picture\" show=* focus=none zoom=fit";

    private static WalkthroughDocument ThreeSteps(int diagramIndex = 0) => WalkthroughDirectiveParser.Parse(Source, diagramIndex);

    private static WalkthroughDocument Empty() => new(0, "D", null, System.Array.Empty<WalkthroughStep>(), System.Array.Empty<string>());

    [Fact]
    public void Initially_Inactive()
    {
        var c = new WalkthroughController();
        Assert.False(c.IsActive);
        Assert.Equal(0, c.Index);
        Assert.Equal(0, c.Total);
        Assert.Null(c.Document);
        Assert.False(c.EnteredFocusMode);
    }

    [Fact]
    public void Start_EmptyDocument_ReturnsFalse()
    {
        var c = new WalkthroughController();
        var raised = 0;
        c.StateChanged += (_, _) => raised++;
        Assert.False(c.Start(Empty(), 0, false));
        Assert.False(c.Start(null!, 0, false));
        Assert.False(c.IsActive);
        Assert.Equal(0, raised);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 2)]
    [InlineData(-5, 0)]
    [InlineData(99, 2)]
    public void Start_ClampsIndex(int start, int expected)
    {
        var c = new WalkthroughController();
        Assert.True(c.Start(ThreeSteps(), start, false));
        Assert.Equal(expected, c.Index);
        Assert.Equal(3, c.Total);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Start_RecordsFocusMode(bool focusAlreadyActive, bool entered)
    {
        var c = new WalkthroughController();
        c.Start(ThreeSteps(), 0, focusAlreadyActive);
        Assert.Equal(entered, c.EnteredFocusMode);
    }

    [Fact]
    public void Start_RaisesStateChanged()
    {
        var c = new WalkthroughController();
        var raised = 0;
        c.StateChanged += (_, _) => raised++;
        c.Start(ThreeSteps(), 0, false);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Step_MovesAndClamps()
    {
        var c = new WalkthroughController();
        c.Start(ThreeSteps(), 0, true);
        Assert.Equal(1, c.Step(1));
        Assert.Equal(2, c.Step(5));
        Assert.Equal(0, c.Step(-9));
    }

    [Fact]
    public void Step_WhenInactive_NoChange()
    {
        var c = new WalkthroughController();
        Assert.Equal(0, c.Step(1));
        Assert.False(c.GoTo(2));
    }

    [Fact]
    public void GoTo_ReturnsWhetherChanged_AndRaises()
    {
        var c = new WalkthroughController();
        c.Start(ThreeSteps(), 0, true);
        var raised = 0;
        c.StateChanged += (_, _) => raised++;
        Assert.True(c.GoTo(2));
        Assert.False(c.GoTo(2));
        Assert.False(c.GoTo(7));
        Assert.Equal(1, raised);
    }

    [Fact]
    public void OnStateMessage_UpdatesIndexAndMissing()
    {
        var c = new WalkthroughController();
        c.Start(ThreeSteps(), 0, true);
        var raised = 0;
        c.StateChanged += (_, _) => raised++;
        c.OnStateMessage(1, 3, 2);
        Assert.Equal(1, c.Index);
        Assert.Equal(2, c.Missing);
        Assert.Equal(1, raised);
        c.OnStateMessage(1, 3, 0);
        Assert.Equal(1, raised);
        Assert.Equal(0, c.Missing);
    }

    [Fact]
    public void OnStateMessage_ClampsAndIgnoresNegativeMissing()
    {
        var c = new WalkthroughController();
        c.Start(ThreeSteps(), 0, true);
        c.OnStateMessage(50, 3, -4);
        Assert.Equal(2, c.Index);
        Assert.Equal(0, c.Missing);
    }

    [Fact]
    public void OnStateMessage_IgnoredWhenInactive()
    {
        var c = new WalkthroughController();
        c.OnStateMessage(2, 3, 1);
        Assert.Equal(0, c.Index);
    }

    [Fact]
    public void OnStateMessage_Typed_FiltersInactiveAndOtherDiagram()
    {
        var c = new WalkthroughController();
        c.Start(ThreeSteps(diagramIndex: 1), 0, true);
        c.OnStateMessage(new WalkthroughStateMessage(true, 2, 3, 0, 0));
        Assert.Equal(0, c.Index);
        c.OnStateMessage(new WalkthroughStateMessage(false, 0, 0, 0, 0));
        Assert.Equal(0, c.Index);
        c.OnStateMessage((WalkthroughStateMessage?)null);
        c.OnStateMessage(new WalkthroughStateMessage(true, 2, 3, 1, 1));
        Assert.Equal(2, c.Index);
        Assert.Equal(1, c.Missing);
    }

    [Fact]
    public void Stop_ReturnsFocusFlagAndStepLine()
    {
        var c = new WalkthroughController();
        c.Start(ThreeSteps(), 1, false);
        var (exitFocus, line) = c.Stop();
        Assert.True(exitFocus);
        Assert.Equal(6, line);
        Assert.False(c.IsActive);
        Assert.Null(c.Document);
        Assert.Equal(0, c.Index);
    }

    [Fact]
    public void Stop_AddsDiagramLineOffset()
    {
        var c = new WalkthroughController();
        c.Start(ThreeSteps(), 0, true, diagramFirstLine: 11);
        Assert.Equal((false, (int?)14), c.Stop());
    }

    [Fact]
    public void Stop_GeneratedStep_NoJumpLine()
    {
        var c = new WalkthroughController();
        c.Start(WalkthroughAutoStepper.Generate("flowchart LR\n A --> B", 0), 0, true);
        Assert.Equal((false, (int?)null), c.Stop());
    }

    [Fact]
    public void Stop_WhenInactive()
    {
        var c = new WalkthroughController();
        var raised = 0;
        c.StateChanged += (_, _) => raised++;
        Assert.Equal((false, (int?)null), c.Stop());
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Restart_AfterStop()
    {
        var c = new WalkthroughController();
        c.Start(ThreeSteps(), 2, false);
        c.Stop();
        Assert.True(c.Start(ThreeSteps(), 0, true));
        Assert.Equal(0, c.Index);
        Assert.False(c.EnteredFocusMode);
    }

    [Fact]
    public void NotesVisible_IsSettable()
    {
        var c = new WalkthroughController { NotesVisible = true };
        Assert.True(c.NotesVisible);
    }

    // ---- payload ----

    private static JsonElement Payload(string theme = "dark", MermaidThemeConfig? preset = null, bool notes = true, int start = 0)
    {
        var json = WalkthroughController.BuildEnterPayloadJson(ThreeSteps(4), "flowchart LR\n A </script>", theme, preset, notes, start);
        Assert.DoesNotContain("</script>", json);
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public void Payload_TopLevelFields()
    {
        var root = Payload();
        Assert.Equal(new[] { "diagramIndex", "source", "theme", "preset", "title", "introNotes", "steps", "startIndex", "notesVisible" },
            root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(4, root.GetProperty("diagramIndex").GetInt32());
        Assert.Equal("flowchart LR\n A </script>", root.GetProperty("source").GetString());
        Assert.Equal("Diagram 5", root.GetProperty("title").GetString());
        Assert.Equal("Intro </script> here", root.GetProperty("introNotes").GetString());
        Assert.True(root.GetProperty("notesVisible").GetBoolean());
    }

    [Theory]
    [InlineData("dark", "dark")]
    [InlineData("DARK", "dark")]
    [InlineData("light", "light")]
    [InlineData("anything", "light")]
    public void Payload_ThemeLikePresentation(string theme, string expected) =>
        Assert.Equal(expected, Payload(theme).GetProperty("theme").GetString());

    [Fact]
    public void Payload_PresetSerializedLikePresentation()
    {
        var preset = MermaidThemeConfigBuilder.ForPreview(ThemePresetService.BuiltIns[1], appIsDark: true);
        var root = Payload(preset: preset);
        Assert.Equal("base", root.GetProperty("preset").GetProperty("theme").GetString());
        Assert.Equal(preset.Signature, root.GetProperty("preset").GetProperty("signature").GetString());

        var deck = SlideSplitter.Split("# One", ContentType.Markdown);
        using var presentation = JsonDocument.Parse(PresentationModeController.BuildEnterPayloadJson(deck, 0, "dark", null, preset));
        Assert.Equal(presentation.RootElement.GetProperty("preset").GetRawText(), root.GetProperty("preset").GetRawText());
    }

    [Fact]
    public void Payload_NullPreset()
    {
        Assert.Equal(JsonValueKind.Null, Payload().GetProperty("preset").ValueKind);
    }

    [Fact]
    public void Payload_Steps()
    {
        var steps = Payload().GetProperty("steps");
        Assert.Equal(3, steps.GetArrayLength());
        var first = steps[0];
        Assert.Equal(new[] { "title", "notes", "visible", "focus", "zoom" }, first.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("Request arrives", first.GetProperty("title").GetString());
        Assert.Equal("The client calls the API.", first.GetProperty("notes").GetString());
        Assert.Equal("1.6", first.GetProperty("zoom").GetString());
        Assert.Equal(JsonValueKind.Null, steps[1].GetProperty("notes").ValueKind);
        Assert.Equal("fit", steps[2].GetProperty("zoom").GetString());
        Assert.Equal(0, steps[2].GetProperty("focus").GetArrayLength());
    }

    [Fact]
    public void Payload_Targets()
    {
        var visible = Payload().GetProperty("steps")[0].GetProperty("visible");
        Assert.Equal("node", visible[0].GetProperty("kind").GetString());
        Assert.Equal("Client", visible[0].GetProperty("id").GetString());
        Assert.False(visible[0].TryGetProperty("from", out _));
        var edge = visible[1];
        Assert.Equal("edge", edge.GetProperty("kind").GetString());
        Assert.Equal("Client>API", edge.GetProperty("id").GetString());
        Assert.Equal("Client", edge.GetProperty("from").GetString());
        Assert.Equal("API", edge.GetProperty("to").GetString());
        Assert.Equal(1, edge.GetProperty("occurrence").GetInt32());
        var all = Payload().GetProperty("steps")[2].GetProperty("visible")[0];
        Assert.Equal("all", all.GetProperty("kind").GetString());
        Assert.Equal("*", all.GetProperty("id").GetString());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 2)]
    [InlineData(9, 2)]
    [InlineData(-1, 0)]
    public void Payload_StartIndexClamped(int start, int expected) =>
        Assert.Equal(expected, Payload(start: start).GetProperty("startIndex").GetInt32());

    [Fact]
    public void Payload_FiveArgOverload_StartsAtZero()
    {
        using var doc = JsonDocument.Parse(WalkthroughController.BuildEnterPayloadJson(ThreeSteps(), "x", "light", null, false));
        Assert.Equal(0, doc.RootElement.GetProperty("startIndex").GetInt32());
        Assert.False(doc.RootElement.GetProperty("notesVisible").GetBoolean());
    }

    [Fact]
    public void Payload_NullDocument_Throws() =>
        Assert.Throws<System.ArgumentNullException>(() => WalkthroughController.BuildEnterPayloadJson(null!, "", "light", null, false));

    [Fact]
    public void Payload_IsDeterministic() =>
        Assert.Equal(WalkthroughController.BuildEnterPayloadJson(ThreeSteps(), "s", "light", null, true),
                     WalkthroughController.BuildEnterPayloadJson(ThreeSteps(), "s", "light", null, true));
}
