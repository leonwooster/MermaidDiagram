using System.Text.Json;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for PresentationModeController: start / navigation clamping, Focus Mode composition,
/// page state messages, stop results and the enterPresentation payload.
/// </summary>
public sealed class PresentationModeControllerTests
{
    // Slides start at lines 1, 5 and 9
    private static SlideDeck ThreeSlides() =>
        SlideSplitter.Split("# One\n\n---\n\n# Two\n\n---\n\n# Three", ContentType.Markdown);

    [Fact]
    public void NewController_IsInactive()
    {
        var controller = new PresentationModeController();

        Assert.False(controller.IsActive);
        Assert.Equal(0, controller.Total);
        Assert.Null(controller.Deck);
        Assert.Equal((false, (int?)null), controller.Stop());
    }

    [Fact]
    public void Start_ClampsIndex_AndRemembersWhetherFocusModeWasEntered()
    {
        var controller = new PresentationModeController();
        var raised = 0;
        controller.StateChanged += (_, _) => raised++;

        Assert.True(controller.Start(ThreeSlides(), 10, focusModeAlreadyActive: false));

        Assert.True(controller.IsActive);
        Assert.True(controller.EnteredFocusMode);
        Assert.Equal(2, controller.Index);
        Assert.Equal(3, controller.Total);
        Assert.Equal(1, raised);

        controller.Start(ThreeSlides(), -4, focusModeAlreadyActive: true);
        Assert.False(controller.EnteredFocusMode);
        Assert.Equal(0, controller.Index);
    }

    [Fact]
    public void Start_EmptyDeck_DoesNotStart()
    {
        var controller = new PresentationModeController();

        Assert.False(controller.Start(SlideSplitter.Split("", ContentType.Markdown), 0, false));
        Assert.False(controller.IsActive);
    }

    [Fact]
    public void StepAndGoTo_AreClamped()
    {
        var controller = new PresentationModeController();
        controller.Start(ThreeSlides(), 0, false);

        Assert.Equal(1, controller.Step(1));
        Assert.Equal(2, controller.Step(5));
        Assert.Equal(2, controller.Step(1));
        Assert.Equal(0, controller.Step(-9));
        Assert.True(controller.GoTo(2));
        Assert.False(controller.GoTo(2));
        Assert.False(controller.GoTo(99));
        Assert.True(controller.GoTo(-1));
        Assert.Equal(0, controller.Index);
    }

    [Fact]
    public void Navigation_WhenInactive_DoesNothing()
    {
        var controller = new PresentationModeController();

        Assert.Equal(0, controller.Step(1));
        Assert.False(controller.GoTo(1));
        controller.OnStateMessage(2, 3, 9);
        Assert.False(controller.IsActive);
        Assert.Null(controller.LastStartLine);
    }

    [Fact]
    public void Stop_ReturnsFocusExitAndCurrentSlideStartLine()
    {
        var controller = new PresentationModeController();
        controller.Start(ThreeSlides(), 1, focusModeAlreadyActive: false);

        var (exitFocus, line) = controller.Stop();

        Assert.True(exitFocus);
        Assert.Equal(5, line);
        Assert.False(controller.IsActive);
        Assert.False(controller.EnteredFocusMode);
        Assert.Null(controller.Deck);
    }

    [Fact]
    public void Stop_PrefersTheStartLineReportedByThePage()
    {
        var controller = new PresentationModeController();
        controller.Start(ThreeSlides(), 0, focusModeAlreadyActive: true);
        var raised = 0;
        controller.StateChanged += (_, _) => raised++;

        controller.OnStateMessage(2, 3, 42);

        Assert.Equal(2, controller.Index);
        Assert.Equal(42, controller.LastStartLine);
        Assert.Equal(1, raised);
        Assert.Equal((false, (int?)42), controller.Stop());
    }

    [Fact]
    public void OnStateMessage_ClampsIndex_AndIgnoresNonPositiveLines()
    {
        var controller = new PresentationModeController();
        controller.Start(ThreeSlides(), 0, false);

        controller.OnStateMessage(17, 3, 0);

        Assert.Equal(2, controller.Index);
        Assert.Null(controller.LastStartLine);
        Assert.Equal(9, controller.Stop().JumpLine);
    }

    [Fact]
    public void BuildEnterPayloadJson_HasSlidesThemeAndPreset()
    {
        var deck = SlideSplitter.Split("---\ntitle: T</script>\n---\n# One\n\n---\n\n# Two", ContentType.Markdown);
        var preset = MermaidThemeConfigBuilder.ForPreview(ThemePresetService.BuiltIns[1], appIsDark: true);

        var json = PresentationModeController.BuildEnterPayloadJson(deck, 7, "DARK", @"C:\docs\a.md", preset);

        Assert.DoesNotContain("</script>", json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(2, root.GetProperty("slides").GetArrayLength());
        Assert.Equal("# Two", root.GetProperty("slides")[1].GetProperty("markdown").GetString());
        Assert.Equal(8, root.GetProperty("slides")[1].GetProperty("startLine").GetInt32());
        Assert.Equal("Two", root.GetProperty("slides")[1].GetProperty("title").GetString());
        Assert.Equal(1, root.GetProperty("startIndex").GetInt32());
        Assert.Equal("T</script>", root.GetProperty("title").GetString());
        Assert.Equal("dark", root.GetProperty("theme").GetString());
        Assert.Equal(@"C:\docs\a.md", root.GetProperty("baseFilePath").GetString());
        Assert.Equal("base", root.GetProperty("preset").GetProperty("theme").GetString());
        Assert.Equal(preset.Signature, root.GetProperty("preset").GetProperty("signature").GetString());
    }

    [Fact]
    public void BuildEnterPayloadJson_NullPresetAndLightTheme()
    {
        var json = PresentationModeController.BuildEnterPayloadJson(ThreeSlides(), 0, "anything", null, null);

        using var document = JsonDocument.Parse(json);
        Assert.Equal("light", document.RootElement.GetProperty("theme").GetString());
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("preset").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("baseFilePath").ValueKind);
    }
}
