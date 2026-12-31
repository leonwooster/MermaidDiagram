using Xunit;
using MermaidDiagramApp.Services;
using System;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Unit tests for PanelLayoutState, which backs the editor/preview panel layout toggle
/// (Split View → Editor Only → Preview Only) in MainWindow.
/// </summary>
public class PanelLayoutStateTests
{
    private static readonly PanelWidth Editor = PanelWidth.Star(3);
    private static readonly PanelWidth Preview = PanelWidth.Star(7);

    #region Cycle order

    [Fact]
    public void NewState_StartsInSplitView()
    {
        var state = new PanelLayoutState();

        Assert.Equal(PanelLayoutMode.Split, state.Mode);
    }

    [Theory]
    [InlineData(PanelLayoutMode.Split, PanelLayoutMode.EditorOnly)]
    [InlineData(PanelLayoutMode.EditorOnly, PanelLayoutMode.PreviewOnly)]
    [InlineData(PanelLayoutMode.PreviewOnly, PanelLayoutMode.Split)]
    public void GetNextMode_FollowsSplitEditorPreviewOrder(PanelLayoutMode current, PanelLayoutMode expected)
    {
        Assert.Equal(expected, PanelLayoutState.GetNextMode(current));
    }

    [Fact]
    public void Cycle_VisitsAllModesAndReturnsToSplit()
    {
        var state = new PanelLayoutState();

        Assert.Equal(PanelLayoutMode.EditorOnly, state.Cycle(Editor, Preview));
        Assert.Equal(PanelLayoutMode.PreviewOnly, state.Cycle(PanelWidth.Star(1), PanelWidth.Pixel(0)));
        Assert.Equal(PanelLayoutMode.Split, state.Cycle(PanelWidth.Pixel(0), PanelWidth.Star(1)));
        Assert.Equal(PanelLayoutMode.Split, state.Mode);
    }

    [Fact]
    public void SetMode_SameMode_ReturnsFalse()
    {
        var state = new PanelLayoutState();

        Assert.False(state.SetMode(PanelLayoutMode.Split, Editor, Preview));
        Assert.True(state.SetMode(PanelLayoutMode.PreviewOnly, Editor, Preview));
        Assert.False(state.SetMode(PanelLayoutMode.PreviewOnly, PanelWidth.Pixel(0), PanelWidth.Star(1)));
    }

    [Fact]
    public void SetMode_UndefinedMode_Throws()
    {
        var state = new PanelLayoutState();

        Assert.Throws<ArgumentOutOfRangeException>(() => state.SetMode((PanelLayoutMode)42, Editor, Preview));
    }

    #endregion

    #region Panel visibility

    [Theory]
    [InlineData(PanelLayoutMode.Split, true, true, true)]
    [InlineData(PanelLayoutMode.EditorOnly, true, false, false)]
    [InlineData(PanelLayoutMode.PreviewOnly, false, true, false)]
    public void Visibility_MatchesMode(PanelLayoutMode mode, bool editorVisible, bool previewVisible, bool splitterVisible)
    {
        var state = new PanelLayoutState();
        state.SetMode(mode, Editor, Preview);

        Assert.Equal(editorVisible, state.IsEditorVisible);
        Assert.Equal(previewVisible, state.IsPreviewVisible);
        Assert.Equal(splitterVisible, state.IsSplitterVisible);
        Assert.Equal(editorVisible, PanelLayoutState.IsEditorVisibleIn(mode));
        Assert.Equal(previewVisible, PanelLayoutState.IsPreviewVisibleIn(mode));
    }

    [Fact]
    public void EditorOnly_EditorTakesAllSpace_PreviewCollapsed()
    {
        var state = new PanelLayoutState();
        state.SetMode(PanelLayoutMode.EditorOnly, Editor, Preview);

        Assert.Equal(PanelWidth.Star(1), state.EditorWidth);
        Assert.True(state.PreviewWidth.IsCollapsed);
    }

    [Fact]
    public void PreviewOnly_PreviewTakesAllSpace_EditorCollapsed()
    {
        var state = new PanelLayoutState();
        state.SetMode(PanelLayoutMode.PreviewOnly, Editor, Preview);

        Assert.True(state.EditorWidth.IsCollapsed);
        Assert.Equal(PanelWidth.Star(1), state.PreviewWidth);
    }

    [Fact]
    public void AnyMode_AtLeastOnePanelVisible()
    {
        foreach (var mode in Enum.GetValues<PanelLayoutMode>())
        {
            Assert.True(PanelLayoutState.IsEditorVisibleIn(mode) || PanelLayoutState.IsPreviewVisibleIn(mode));
        }
    }

    #endregion

    #region Labels, glyphs and tooltips

    [Theory]
    [InlineData(PanelLayoutMode.Split, "Split", "Split View")]
    [InlineData(PanelLayoutMode.EditorOnly, "Editor", "Editor Only")]
    [InlineData(PanelLayoutMode.PreviewOnly, "Preview", "Preview Only")]
    public void LabelAndDisplayName_MatchMode(PanelLayoutMode mode, string label, string displayName)
    {
        var state = new PanelLayoutState();
        state.SetMode(mode, Editor, Preview);

        Assert.Equal(label, state.Label);
        Assert.Equal(displayName, state.DisplayName);
        Assert.Equal(label, PanelLayoutState.GetLabel(mode));
        Assert.Equal(displayName, PanelLayoutState.GetDisplayName(mode));
    }

    [Fact]
    public void Glyphs_AreDistinctSingleCharacters()
    {
        var split = PanelLayoutState.GetGlyph(PanelLayoutMode.Split);
        var editor = PanelLayoutState.GetGlyph(PanelLayoutMode.EditorOnly);
        var preview = PanelLayoutState.GetGlyph(PanelLayoutMode.PreviewOnly);

        Assert.Single(split);
        Assert.Single(editor);
        Assert.Single(preview);
        Assert.Equal(3, new[] { split, editor, preview }.Distinct().Count());
    }

    [Theory]
    [InlineData(PanelLayoutMode.Split, "Layout: Split View\nClick to switch to Editor Only (F8)")]
    [InlineData(PanelLayoutMode.EditorOnly, "Layout: Editor Only\nClick to switch to Preview Only (F8)")]
    [InlineData(PanelLayoutMode.PreviewOnly, "Layout: Preview Only\nClick to switch to Split View (F8)")]
    public void ToolTip_StatesCurrentModeNextModeAndShortcut(PanelLayoutMode mode, string expected)
    {
        var state = new PanelLayoutState();
        state.SetMode(mode, Editor, Preview);

        Assert.Equal(expected, state.ToolTip);
        Assert.Contains(PanelLayoutState.ShortcutText, state.ToolTip);
    }

    #endregion

    #region Split width preservation

    [Fact]
    public void NewState_UsesDefault30To70SplitWidths()
    {
        var state = new PanelLayoutState();

        Assert.Equal(PanelWidth.Star(3), state.SplitEditorWidth);
        Assert.Equal(PanelWidth.Star(7), state.SplitPreviewWidth);
        Assert.Equal(PanelWidth.Star(3), state.EditorWidth);
        Assert.Equal(PanelWidth.Star(7), state.PreviewWidth);
    }

    [Fact]
    public void LeavingSplit_RemembersSplitterWidths_AndRestoresThemOnReturn()
    {
        var state = new PanelLayoutState();
        var draggedEditor = PanelWidth.Star(412.5);
        var draggedPreview = PanelWidth.Star(987.25);

        state.SetMode(PanelLayoutMode.EditorOnly, draggedEditor, draggedPreview);
        state.SetMode(PanelLayoutMode.PreviewOnly, state.EditorWidth, state.PreviewWidth);
        state.SetMode(PanelLayoutMode.Split, state.EditorWidth, state.PreviewWidth);

        Assert.Equal(draggedEditor, state.EditorWidth);
        Assert.Equal(draggedPreview, state.PreviewWidth);
    }

    [Fact]
    public void FullCycle_PreservesPixelSplitWidths()
    {
        var state = new PanelLayoutState();
        var editor = PanelWidth.Pixel(320);
        var preview = PanelWidth.Star(1);

        state.Cycle(editor, preview);
        state.Cycle(state.EditorWidth, state.PreviewWidth);
        state.Cycle(state.EditorWidth, state.PreviewWidth);

        Assert.Equal(PanelLayoutMode.Split, state.Mode);
        Assert.Equal(editor, state.EditorWidth);
        Assert.Equal(preview, state.PreviewWidth);
    }

    [Fact]
    public void SwitchingBetweenSingleModes_DoesNotOverwriteSplitWidths()
    {
        var state = new PanelLayoutState();
        state.SetMode(PanelLayoutMode.PreviewOnly, PanelWidth.Star(2), PanelWidth.Star(5));

        // Hidden-panel widths must never be captured as split widths
        state.SetMode(PanelLayoutMode.EditorOnly, PanelWidth.Pixel(0), PanelWidth.Star(1));

        Assert.Equal(PanelWidth.Star(2), state.SplitEditorWidth);
        Assert.Equal(PanelWidth.Star(5), state.SplitPreviewWidth);
    }

    [Fact]
    public void CaptureSplitWidths_OutsideSplitView_IsIgnored()
    {
        var state = new PanelLayoutState();
        state.SetMode(PanelLayoutMode.EditorOnly, Editor, Preview);

        state.CaptureSplitWidths(PanelWidth.Star(1), PanelWidth.Star(1));

        Assert.Equal(Editor, state.SplitEditorWidth);
        Assert.Equal(Preview, state.SplitPreviewWidth);
    }

    [Fact]
    public void CaptureSplitWidths_InSplitView_UpdatesWidths()
    {
        var state = new PanelLayoutState();

        state.CaptureSplitWidths(PanelWidth.Star(5), PanelWidth.Star(5));

        Assert.Equal(PanelWidth.Star(5), state.SplitEditorWidth);
        Assert.Equal(PanelWidth.Star(5), state.SplitPreviewWidth);
    }

    [Theory]
    [InlineData(0, 7)]
    [InlineData(3, 0)]
    public void CaptureSplitWidths_CollapsedColumn_IsIgnored(double editorValue, double previewValue)
    {
        var state = new PanelLayoutState();

        // e.g. full screen already collapsed the editor column
        state.CaptureSplitWidths(PanelWidth.Pixel(editorValue), PanelWidth.Star(previewValue));

        Assert.Equal(PanelLayoutState.DefaultEditorWidth, state.SplitEditorWidth);
        Assert.Equal(PanelLayoutState.DefaultPreviewWidth, state.SplitPreviewWidth);
    }

    [Fact]
    public void PanelWidth_AutoIsNotCollapsed()
    {
        Assert.False(new PanelWidth(0, PanelWidthUnit.Auto).IsCollapsed);
        Assert.True(PanelWidth.Pixel(0).IsCollapsed);
        Assert.False(PanelWidth.Star(0.5).IsCollapsed);
    }

    #endregion

    #region Restore (saved layout at startup)

    [Theory]
    [InlineData(PanelLayoutMode.Split)]
    [InlineData(PanelLayoutMode.EditorOnly)]
    [InlineData(PanelLayoutMode.PreviewOnly)]
    public void Restore_SetsModeAndSplitWidths(PanelLayoutMode mode)
    {
        var state = new PanelLayoutState();

        state.Restore(mode, PanelWidth.Star(4), PanelWidth.Star(6));

        Assert.Equal(mode, state.Mode);
        Assert.Equal(PanelWidth.Star(4), state.SplitEditorWidth);
        Assert.Equal(PanelWidth.Star(6), state.SplitPreviewWidth);
    }

    [Fact]
    public void Restore_UndefinedMode_FallsBackToSplit()
    {
        var state = new PanelLayoutState();
        state.SetMode(PanelLayoutMode.EditorOnly, Editor, Preview);

        state.Restore((PanelLayoutMode)42, Editor, Preview);

        Assert.Equal(PanelLayoutMode.Split, state.Mode);
    }

    [Theory]
    [InlineData(0, 6, PanelWidthUnit.Star)]
    [InlineData(4, 0, PanelWidthUnit.Pixel)]
    [InlineData(0, 0, PanelWidthUnit.Auto)]
    public void Restore_UnusableSplitWidths_KeepsDefaults(double editor, double preview, PanelWidthUnit unit)
    {
        var state = new PanelLayoutState();

        state.Restore(PanelLayoutMode.PreviewOnly, new PanelWidth(editor, unit), new PanelWidth(preview, unit));

        Assert.Equal(PanelLayoutMode.PreviewOnly, state.Mode);
        Assert.Equal(PanelLayoutState.DefaultEditorWidth, state.SplitEditorWidth);
        Assert.Equal(PanelLayoutState.DefaultPreviewWidth, state.SplitPreviewWidth);
    }

    #endregion
}
