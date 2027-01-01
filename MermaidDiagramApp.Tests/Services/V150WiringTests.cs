using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source, XAML, App and the preview
/// page to check that the five v1.5.0 features are wired end to end: tab commands and Split
/// Compare, Theme Studio presets, the click-to-jump Diagram Inspector, the sidebar Search /
/// Diagrams views, and Presentation Mode with slide deck export, with theme tokens only (no hex
/// colours in MainWindow.xaml), while every v1.2–v1.4 source-scan contract keeps holding.
/// </summary>
public class V150WiringTests
{
    private static string Source(string file) => File.ReadAllText(FindRepoFile("MermaidDiagramApp", file));

    private static string Xaml => Source("MainWindow.xaml");

    private static string Renderer => Source(Path.Combine("Assets", "UnifiedRenderer.html"));

    private static string Constructor => ExtractBody(Source("MainWindow.xaml.cs"), "public MainWindow(");

    // ---------- 0. XAML: names, handlers, tokens only ----------

    [Theory]
    [InlineData("ReopenClosedTabMenuItem")]
    [InlineData("ExportSlideDeckMenuItem")]
    [InlineData("ToolbarExportSlideDeckMenuItem")]
    [InlineData("SearchViewMenuItem")]
    [InlineData("DiagramsViewMenuItem")]
    [InlineData("SplitCompareMenuItem")]
    [InlineData("ClickToInspectMenuItem")]
    [InlineData("DiagramThemePresetSeparator")]
    [InlineData("ThemeStudioMenuItem")]
    [InlineData("PresentationModeMenuItem")]
    [InlineData("PresentFromCurrentSlideMenuItem")]
    [InlineData("TabContextFlyout")]
    [InlineData("TabCloseMenuItem")]
    [InlineData("TabCloseOthersMenuItem")]
    [InlineData("TabCloseToRightMenuItem")]
    [InlineData("TabReopenClosedMenuItem")]
    [InlineData("TabCompareMenuItem")]
    [InlineData("TabCopyPathMenuItem")]
    [InlineData("TabRevealMenuItem")]
    [InlineData("SidebarSearchTab")]
    [InlineData("SidebarDiagramsTab")]
    [InlineData("SidebarTitleText")]
    [InlineData("WorkspaceSearchView")]
    [InlineData("WorkspaceSearchWholeWordToggle")]
    [InlineData("WorkspaceSearchRegexToggle")]
    [InlineData("WorkspaceSearchProgressRing")]
    [InlineData("WorkspaceSearchNoFolderHint")]
    [InlineData("DiagramIndexView")]
    [InlineData("DiagramIndexFilterBox")]
    [InlineData("DiagramIndexTypeComboBox")]
    [InlineData("DiagramIndexStatusText")]
    [InlineData("DiagramIndexListView")]
    [InlineData("DiagramIndexNoFolderHint")]
    [InlineData("CompareSplitter")]
    [InlineData("ComparePane")]
    [InlineData("CompareHeader")]
    [InlineData("CompareTargetComboBox")]
    [InlineData("CompareViewPreviewToggle")]
    [InlineData("CompareViewSourceToggle")]
    [InlineData("CompareSwapButton")]
    [InlineData("CloseCompareButton")]
    [InlineData("ComparePreviewBrowser")]
    [InlineData("CompareSourceTextBox")]
    [InlineData("CompareEmptyState")]
    [InlineData("CompareBrowseButton")]
    [InlineData("ThemeStudioDialog")]
    [InlineData("ThemePresetListView")]
    [InlineData("ThemeDuplicateButton")]
    [InlineData("ThemeDeleteButton")]
    [InlineData("ThemeNameTextBox")]
    [InlineData("ThemeModeRadioButtons")]
    [InlineData("ThemeVariantLightToggle")]
    [InlineData("ThemeVariantDarkToggle")]
    [InlineData("ThemeFontFamilyComboBox")]
    [InlineData("ThemePrimarySwatch")]
    [InlineData("ThemeSecondarySwatch")]
    [InlineData("ThemeTertiarySwatch")]
    [InlineData("ThemeLineSwatch")]
    [InlineData("ThemeBackgroundSwatch")]
    [InlineData("ThemeColorPicker")]
    [InlineData("ThemeHexTextBox")]
    [InlineData("ThemeHandDrawnToggle")]
    [InlineData("ThemePreviewSwatchStrip")]
    [InlineData("ThemeSampleComboBox")]
    [InlineData("ThemeStudioPreviewBrowser")]
    [InlineData("ThemeSaveButton")]
    [InlineData("ThemeResetButton")]
    [InlineData("ThemeStatusInfoBar")]
    [InlineData("DiagramInspectorFlyout")]
    [InlineData("InspectorKindIcon")]
    [InlineData("InspectorTitleText")]
    [InlineData("InspectorLineButton")]
    [InlineData("InspectorLabelTextBox")]
    [InlineData("InspectorLinkTextBox")]
    [InlineData("InspectorLinkTooltipTextBox")]
    [InlineData("InspectorLinkUnsupportedText")]
    [InlineData("InspectorErrorText")]
    [InlineData("InspectorGoToSourceButton")]
    [InlineData("InspectorApplyButton")]
    [InlineData("BatchExportThemeComboBox")]
    public void Xaml_DeclaresV150Element(string name)
    {
        Assert.Contains($"x:Name=\"{name}\"", Xaml);
    }

    [Fact]
    public void Xaml_HasNoHexColourLiterals()
    {
        Assert.DoesNotMatch(new Regex("=\"#[0-9A-Fa-f]{3,8}\""), Xaml);
        Assert.DoesNotMatch(new Regex("<Color[^>]*>#[0-9A-Fa-f]{3,8}<"), Xaml);
    }

    [Fact]
    public void Xaml_PresetSwatches_ComeFromBindings_ThroughHexToBrushConverter()
    {
        var xaml = Xaml;
        foreach (var slot in new[] { "PrimaryHex", "SecondaryHex", "TertiaryHex", "LineHex", "BackgroundHex" })
        {
            Assert.Contains($"{{x:Bind converters:HexToBrushConverter.ToBrush({slot})}}", xaml);
        }
    }

    [Fact]
    public void Xaml_XBind_NeverUsesConverter_BecauseWindowIsNotAFrameworkElement()
    {
        // Window is not a FrameworkElement in WinUI 3, so x:Bind converter lookup code generated for
        // MainWindow fails CS1503. Use x:Bind function bindings instead.
        Assert.DoesNotMatch(new Regex(@"\{x:Bind[^}]*Converter="), Xaml);
    }

    [Fact]
    public void Xaml_EveryEventHandler_IsImplemented()
    {
        var xaml = Xaml;
        var sources = string.Concat(Directory.GetFiles(Path.GetDirectoryName(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"))!, "MainWindow*.cs")
            .Select(File.ReadAllText));

        var events = new[]
        {
            "Click", "Toggled", "SelectionChanged", "TextChanged", "ItemClick", "KeyDown", "PreviewKeyDown",
            "Closed", "Opening", "ColorChanged", "ManipulationStarted", "ManipulationDelta", "ManipulationCompleted", "PrimaryButtonClick", "CloseButtonClick", "TextSubmitted"
        };
        var missing = new List<string>();
        foreach (Match m in Regex.Matches(xaml, @"\s(\w+)=""([A-Z]\w*_\w+)"""))
        {
            if (!events.Contains(m.Groups[1].Value)) continue;
            var handler = m.Groups[2].Value;
            if (!Regex.IsMatch(sources, @"\bvoid\s+" + Regex.Escape(handler) + @"\s*\(")) missing.Add($"{m.Groups[1].Value}={handler}");
        }
        Assert.True(missing.Count == 0, "Handlers referenced in MainWindow.xaml without an implementation: " + string.Join(", ", missing.Distinct()));
    }

    [Fact]
    public void MainGrid_KeepsDefaultSplit_AndAppendsCompareColumnsLast()
    {
        var mainGridStart = Xaml.IndexOf("x:Name=\"MainGrid\"", StringComparison.Ordinal);
        var columns = ExtractElement(Xaml.Substring(mainGridStart), "<Grid.ColumnDefinitions>", "Grid.ColumnDefinitions");

        Assert.Contains("<ColumnDefinition x:Name=\"EditorColumn\" Width=\"3*\"/>", columns);
        Assert.Contains("<ColumnDefinition x:Name=\"PreviewColumn\" Width=\"7*\"/>", columns);

        var names = Regex.Matches(columns, "<ColumnDefinition x:Name=\"(\\w+)\"").Select(m => m.Groups[1].Value).ToList();
        // v1.7 appends the AI Copilot splitter + panel columns after CompareColumn, v1.8 the Tool Drawer
        // splitter + drawer columns after AiCopilotColumn (indices stay put)
        Assert.Equal(17, names.Count);
        Assert.Equal("ZoomPanelColumn", names[10]);
        Assert.Equal("CompareSplitterColumn", names[11]);
        Assert.Equal("CompareColumn", names[12]);
        Assert.Equal("AiCopilotSplitterColumn", names[13]);
        Assert.Equal("AiCopilotColumn", names[14]);
        Assert.Equal("ToolDrawerSplitterColumn", names[15]);
        Assert.Equal("ToolDrawerColumn", names[16]);

        // A plain drag handle: a GridSplitter in column 11 would resize the 0 px zoom panel column
        var handle = ExtractElement(Xaml, "<Border x:Name=\"CompareSplitter\"", "Border");
        Assert.Contains("Grid.Column=\"11\"", handle);
        Assert.Contains("ManipulationMode=\"TranslateX\"", handle);
        Assert.Contains("ManipulationDelta=\"CompareSplitter_ManipulationDelta\"", handle);
        Assert.Contains("Grid.Column=\"12\"", ExtractElement(Xaml, "<Border x:Name=\"ComparePane\"", "Border"));
    }

    // ---------- 1. Keyboard chain, F5 repurpose, Esc order ----------

    [Fact]
    public void PreviewKeyDown_ChainsV150Handlers_InSpecOrder()
    {
        var keys = ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_PreviewKeyDown(");
        var order = new[]
        {
            "IsCommandOverlayOpen", "TryHandlePresentationKey(e)", "TryHandleFocusModeKey(e)", "TryHandleWorkspaceKey(e)",
            "TryHandleSnippetKey(e)", "TryHandleTabCommandKey(e)", "TryHandleTabCycleKey(e)", "TryHandleSplitCompareKey(e)",
            "TryHandleZoomKey(e)", "TryHandleExportKey(e)", "_zoomPanelService.IsOpen"
        };
        var last = -1;
        foreach (var call in order)
        {
            var index = keys.IndexOf(call, StringComparison.Ordinal);
            Assert.True(index > last, $"{call} must come after the previous handler in MainWindow_PreviewKeyDown");
            last = index;
        }
    }

    [Fact]
    public void F11_StaysFocusMode_F5_IsPresentationMode()
    {
        var focusKey = ExtractBody(Source("MainWindow.FocusMode.cs"), "private bool TryHandleFocusModeKey(");
        Assert.DoesNotContain("VirtualKey.F5", focusKey);
        Assert.Contains("VirtualKey.F11", focusKey);

        Assert.Contains("private void PresentationMode_Click(object sender, RoutedEventArgs e) => TogglePresentationMode(false);", Source("MainWindow.UI.cs"));

        var forwarded = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleForwardedKey(");
        Assert.Contains("case \"F11\" when noModifiers:", forwarded);
        var f5 = forwarded.IndexOf("case \"F5\" when noModifiers:", StringComparison.Ordinal);
        var ctrlF5 = forwarded.IndexOf("case \"F5\" when key.CtrlKey", StringComparison.Ordinal);
        Assert.True(ctrlF5 >= 0 && f5 > ctrlF5, "Ctrl+F5 (Refresh) is matched before plain F5");
        Assert.Contains("TogglePresentationMode(false)", forwarded.Substring(f5));
        Assert.Contains("case \"F5\" when key.ShiftKey && !key.CtrlKey && !key.AltKey:", forwarded);
        Assert.Contains("TogglePresentationMode(true)", forwarded);
        Assert.Contains("case \"T\" when key.CtrlKey && key.ShiftKey && !key.AltKey:", forwarded);
        Assert.Contains("ReopenClosedTabAsync()", forwarded);
        Assert.Contains("case \"Backslash\" when key.CtrlKey && !key.ShiftKey && !key.AltKey:", forwarded);
        Assert.Contains("ToggleSplitCompare", forwarded);

        var presentationKey = ExtractBody(Source("MainWindow.Presentation.cs"), "private bool TryHandlePresentationKey(");
        Assert.Contains("VirtualKey.F5", presentationKey);
        Assert.Contains("if (ctrl || alt || IsContentDialogOpen()) return false;", presentationKey);
        foreach (var key in new[] { "Right", "Left", "PageDown", "PageUp", "Space", "Home", "End", "Back" })
        {
            Assert.Contains($"VirtualKey.{key}", presentationKey);
        }
    }

    [Fact]
    public void Escape_ExitsPresentation_BeforeFocusMode_Everywhere()
    {
        static void AssertBefore(string body, string first, string second)
        {
            var a = body.IndexOf(first, StringComparison.Ordinal);
            var b = body.IndexOf(second, StringComparison.Ordinal);
            Assert.True(a >= 0 && b > a, $"'{first}' must come before '{second}'");
        }

        AssertBefore(ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_KeyDown("), "TryExitPresentationOnEscape()", "TryExitFocusModeOnEscape()");
        AssertBefore(ExtractBody(Source("MainWindow.WebView.cs"), "private void ExitFullScreenOrPresentation("), "TryExitPresentationOnEscape()", "TryExitFocusModeOnEscape()");

        var previewEsc = ExtractBody(Source("MainWindow.RenderMode.cs"), "private void PreviewBrowser_KeyDown(");
        AssertBefore(previewEsc, "TryExitPresentationOnEscape()", "TryExitFocusModeOnEscape()");
        Assert.DoesNotContain("PresentationMode_Click", previewEsc);

        // Leaving Focus Mode also closes the slides; dialogs / flyouts / overlays take Esc first
        Assert.Contains("StopPresentationForFocusModeExit();", ExtractBody(Source("MainWindow.FocusMode.cs"), "private void ExitFocusMode("));
        Assert.Contains("IsModalUiOpen()", ExtractBody(Source("MainWindow.Presentation.cs"), "private bool TryExitPresentationOnEscape("));
    }

    // ---------- 2. Tabs and Split Compare ----------

    [Fact]
    public void TabCommands_AreWired_ToStripHistoryAndSession()
    {
        var strip = Source("MainWindow.TabStrip.cs");
        Assert.Contains("TabContextFlyout", strip);
        Assert.Contains("AttachTabCommands(item);", strip);

        var commands = Source("MainWindow.TabCommands.cs");
        Assert.Contains("TabBatchClosePlanner.Plan(", commands);
        Assert.Contains("_closedTabHistory.TryPopReopenable(", commands);
        Assert.Contains("_tabService.TabClosed += OnTabClosedForHistory;", commands);
        Assert.Contains("OpenSplitCompareWith(tab.Id)", commands);

        var ctor = Constructor;
        Assert.Contains("InitializeTabCommands();", ctor);
        Assert.Contains("InitializeSplitCompare();", ctor);
        var cleanup = ExtractBody(Source("MainWindow.xaml.cs"), "private void CleanupOnClose(");
        Assert.Contains("CleanupTabCommands();", cleanup);
        Assert.Contains("CleanupSplitCompare();", cleanup);
    }

    [Fact]
    public void Session_CapturesAndRestores_SplitCompareAndRecentlyClosed()
    {
        var session = Source("MainWindow.Session.cs");
        Assert.Contains("SessionService.Capture(_tabService.Tabs, active?.Id, CaptureSplitCompareSession(), _closedTabHistory.Snapshot())", session);
        Assert.Contains("_closedTabHistory.Load(recentlyClosed);", session);
        Assert.Contains("RestoreSplitCompareFromSession(saved0);", session);

        var compare = Source("MainWindow.SplitCompare.cs");
        Assert.Contains("SessionService.PlanSplitCompare(", compare);
        Assert.Contains("_splitCompare.ToSession(", compare);
    }

    [Fact]
    public void SplitCompare_UsesController_LazyWebView_AndReadOnlyMessages()
    {
        var compare = Source("MainWindow.SplitCompare.cs");
        Assert.Contains("private readonly SplitCompareController _splitCompare = new();", compare);
        Assert.Contains("(VirtualKey)220", compare);
        Assert.Contains("SplitCompareController.CanOpen(_isBuilderVisible)", compare);
        Assert.Contains("SplitCompareController.IsReferenceFileTooLarge(", compare);
        Assert.Contains("ComparePane.FindName(\"ComparePreviewBrowser\")", compare);
        Assert.Contains("InitializeSecondaryRendererAsync(browser, ComparePreview_WebMessageReceived)", compare);
        Assert.Contains("PushDiagramThemePresetAsync(ComparePreviewBrowser, CurrentPreviewThemeConfig)", compare);
        Assert.Contains("_splitCompare.OnActiveTabChanged(", compare);
        Assert.Contains("_splitCompare.OnTabClosed(", compare);
        Assert.Contains("new FileChangeMonitor()", compare);

        // The compare page ignores scrollToLine / diagramElementClick / jumpToLine
        var messages = ExtractBody(compare, "private void ComparePreview_WebMessageReceived(");
        Assert.DoesNotContain("ScrollToLine", messages);
        Assert.DoesNotContain("DiagramElementClick", messages);
        Assert.DoesNotContain("JumpToLine", messages);

        // Focus / Presentation Mode collapse the pane; the panel layout puts it back
        Assert.Contains("HideSplitCompareColumns();", ExtractBody(Source("MainWindow.UI.cs"), "private void ShowOnlyPreviewColumn("));
        Assert.Contains("UpdateSplitCompareLayout();", ExtractBody(Source("MainWindow.PanelLayout.cs"), "private void ApplyPanelLayout("));
    }

    // ---------- 3. Theme Studio ----------

    [Fact]
    public void ThemeStudio_AppliesPresets_ToPreviewCompareAndExports()
    {
        var studio = Source("MainWindow.ThemeStudio.cs");
        Assert.Contains("MermaidThemeConfigBuilder.ForExport(_activeThemePreset)", studio);
        Assert.Contains("window.setDiagramThemePreset", studio);
        Assert.Contains("ThemePresets.SaveActiveId(preset.Id);", studio);
        Assert.Contains("ScheduleCompareRender(immediate: true);", ExtractBody(studio, "private void ApplyDiagramThemePreset("));
        Assert.Contains("InitializeThemeStudio();", Constructor);

        var theme = Source("MainWindow.Theme.cs");
        Assert.Contains("PushDiagramThemePresetAsync(PreviewBrowser, CurrentPreviewThemeConfig)", ExtractBody(theme, "private async Task ApplyPreviewAppearanceAsync("));
        Assert.Contains("window.setHostTokens", theme);

        // Exports: preset export variant (the built-in default keeps v1.4 output)
        var export = Source("MainWindow.Export.cs");
        Assert.Contains("var exportPreset = CurrentExportThemeConfig;", ExtractBody(export, "private async Task WithLightExportRenderAsync("));
        Assert.Contains("DiagramExportBackgroundHex", ExtractBody(export, "private async Task<StorageFile?> ExportDiagramPngAsync("));

        var batch = Source("MainWindow.BatchExport.cs");
        Assert.Contains("BatchExportFormat.Deck", batch);
        Assert.Contains("ThemePresetId: SelectedBatchExportTheme.Id", batch);
        Assert.Contains("Theme = theme,", ExtractBody(batch, "private BatchExportRenderers CreateBatchExportRenderers("));
        Assert.Contains("theme.Background", ExtractBody(batch, "private async Task<string> RenderBatchSvgWithPreviewAsync("));

        var cli = Source("App.CliExport.cs");
        Assert.Contains("CliExportOptionsParser.TryResolveTheme(", cli);
        Assert.Contains("MermaidThemeConfigBuilder.ForExport(themePreset)", cli);
        Assert.Contains("BatchExportFormat.Deck", cli);
        Assert.Contains("theme.Background", cli);
    }

    [Fact]
    public void App_RegistersV150Services()
    {
        var services = ExtractBody(Source("App.xaml.cs"), "internal static IServiceProvider ConfigureServices(");
        foreach (var type in new[] { "ThemePresetService", "InspectorSettingsService", "SearchOptionsSettingsService", "WorkspaceSettingsService" })
        {
            Assert.Contains($"services.AddSingleton(_ => new {type}());", services);
        }
        Assert.Contains("ResolveAppService<ThemePresetService>()", Source("MainWindow.ThemeStudio.cs"));
    }

    // ---------- 4. Diagram Inspector ----------

    [Fact]
    public void Inspector_HandlesClicks_ReResolves_AndAppliesOneUndoStep()
    {
        var handler = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleWebMessage(");
        Assert.Contains("case WebMessageTypes.DiagramElementClick:", handler);
        Assert.Contains("HandleDiagramElementClick(message)", handler);
        Assert.Contains("case WebMessageTypes.PresentationState:", handler);
        Assert.Contains("case WebMessageTypes.PresentationExit:", handler);

        var inspector = Source("MainWindow.Inspector.cs");
        var click = ExtractBody(inspector, "private void HandleDiagramElementClick(");
        Assert.Contains("!_isClickToInspectEnabled || _presentation.IsActive", click);
        Assert.Contains("active.Id.ToString(\"N\")", click);
        Assert.Contains("MermaidElementLocator.Locate(", click);
        Assert.Contains("message.GetRect(\"anchor\")", click);

        // v1.6: the stale check + single replacement moved to TryApplySourceEdit (shared with Canvas Edit)
        Assert.Contains("TryApplySourceEdit(edit", ExtractBody(inspector, "private bool ApplyInspectorEdit("));
        var apply = ExtractBody(Source("MainWindow.CanvasEdit.cs"), "private bool TryApplySourceEdit(");
        Assert.Contains("MermaidSourceEditService.MatchesExpected(lines, edit)", apply);
        Assert.Contains("edit.GetReplacement(lines)", apply);
        Assert.Contains("CodeEditor.SetSelection(start, length);", apply);
        Assert.Contains("CodeEditor.SelectedText = replacement;", apply);
        Assert.Contains("The source changed. Click the element again.", inspector);
        Assert.Contains("DiagramInspectorFlyout.ShowAt(PreviewBrowser, new FlyoutShowOptions", inspector);
        Assert.Contains("window.setClickToInspect", ExtractBody(inspector, "private async void ClickToInspectMenuItem_Click("));
        Assert.Contains("InitializeInspector();", Constructor);

        // The render payload carries the inspect map next to the line map
        var options = ExtractBody(Source("MainWindow.ScrollSync.cs"), "private string BuildRenderOptionsJson(");
        Assert.Contains("MermaidElementLocator.SerializeInspectMap(content, isMarkdown)", options);
        Assert.Contains("\\\"inspectMap\\\":", options);
    }

    // ---------- 5. Sidebar Search and Diagrams ----------

    [Fact]
    public void Sidebar_HasFourViews_SavedAndSwitched()
    {
        var workspace = Source("MainWindow.Workspace.cs");
        var update = ExtractBody(workspace, "private void UpdateSidebarView(");
        foreach (var view in new[] { "WorkspaceFilesView", "WorkspaceSearchView", "DiagramIndexView", "OutlineView" })
        {
            Assert.Contains($"{view}.Visibility", update);
        }
        Assert.Contains("SidebarTitleText.Text", update);
        Assert.Contains("_workspaceSettings.SaveSidebarView(view);", ExtractBody(workspace, "private void SetSidebarView("));
        Assert.Contains("RefreshDiagramIndex();", workspace);
        Assert.Contains("RerunWorkspaceSearchIfActive();", workspace);
    }

    [Fact]
    public void Search_MovedToSidebar_WithOptionsAndGroupedResults()
    {
        var xaml = Xaml;
        Assert.DoesNotContain("x:Name=\"WorkspaceSearchCard\"", xaml);
        Assert.Contains("x:Name=\"QuickOpenCard\"", xaml);
        Assert.Contains("ItemTemplateSelector=\"{StaticResource WorkspaceSearchTemplateSelector}\"", xaml);
        var sidebar = ExtractElement(xaml, "<Border x:Name=\"OutlinePanel\"", "Border");
        Assert.Contains("WorkspaceSearchTextBox", sidebar);
        Assert.Contains("DiagramIndexListView", sidebar);

        var quickOpen = Source("MainWindow.QuickOpen.cs");
        var show = ExtractBody(quickOpen, "private void ShowWorkspaceSearch(");
        Assert.Contains("ShowSidebarView(WorkspaceSettingsService.SearchView);", show);
        Assert.Contains("GetSingleLineEditorSelection()", show);
        Assert.DoesNotContain("WorkspaceSearchCard", quickOpen);

        Assert.Contains("WorkspaceIndexService.Search(", quickOpen);
        Assert.Contains("WorkspaceSearchFileItem.Group(outcome.Results)", quickOpen);
        Assert.Contains("WorkspaceSearchSummary.Describe(outcome)", quickOpen);
        Assert.Contains("_searchOptionsSettings.Save(", quickOpen);
        var keys = ExtractBody(quickOpen, "private void WorkspaceSearchTextBox_PreviewKeyDown(");
        Assert.Contains("VirtualKey.C => WorkspaceSearchMatchCaseToggle", keys);
        Assert.Contains("VirtualKey.W => WorkspaceSearchWholeWordToggle", keys);
        Assert.Contains("VirtualKey.R => WorkspaceSearchRegexToggle", keys);
        Assert.Contains("OpenWorkspaceFileAsync(item.Result.FullPath, item.Result.LineNumber)", quickOpen);
    }

    [Fact]
    public void DiagramIndex_IndexesInBackground_FiltersAndOpensAtFence()
    {
        var index = Source("MainWindow.DiagramIndex.cs");
        Assert.Contains("MermaidDiagramIndexService.Index(", index);
        Assert.Contains("cancellationToken: cts.Token", index);
        Assert.Contains("MermaidDiagramIndexService.Filter(", index);
        Assert.Contains("DiagramTypeFilterItem.Build(", index);
        Assert.Contains("DiagramIndexSummary.Describe(", index);
        Assert.Contains("TimeSpan.FromMilliseconds(150)", index);
        Assert.Contains("OpenWorkspaceFileAsync(item.Entry.FullPath, item.Entry.Line)", index);
        Assert.Contains("InitializeDiagramIndex();", Source("MainWindow.Workspace.cs"));
    }

    // ---------- 6. Presentation Mode and slide decks ----------

    [Fact]
    public void Presentation_ReusesFocusMode_AndDrivesThePage()
    {
        var presentation = Source("MainWindow.Presentation.cs");
        var start = ExtractBody(presentation, "private async void StartPresentation(");
        Assert.Contains("SlideSplitter.Split(", start);
        Assert.Contains("SlideSplitter.FindSlideForLine(", start);
        Assert.Contains("EnterFocusMode();", start);
        Assert.Contains("PresentationModeController.BuildEnterPayloadJson(", start);
        Assert.Contains("window.enterPresentation", start);

        var stop = ExtractBody(presentation, "private void StopPresentation(");
        Assert.Contains("_presentation.Stop()", stop);
        Assert.Contains("ExitFocusMode();", stop);
        Assert.Contains("JumpToEditorLine(", stop);
        Assert.Contains("window.exitPresentation", presentation);
        Assert.Contains("window.presentationGoTo", presentation);
        Assert.Contains("_presentation.OnStateMessage(", presentation);
    }

    [Fact]
    public void SlideDeckExport_PreRendersDiagrams_WithFallbackScript()
    {
        var deck = Source("MainWindow.SlideDeckExport.cs");
        Assert.Contains("SlideDeckHtmlBuilder.Build(deck, new SlideDeckOptions", deck);
        Assert.Contains("Theme = theme,", deck);
        Assert.Contains("RenderedSvgs = svgs,", deck);
        Assert.Contains("MermaidScript = mermaidScript,", deck);
        Assert.Contains("ExportFormats.FileTypeLabel(ExportFormat.Deck)", deck);
        Assert.Contains("RenderBatchSvgWithPreviewAsync(", deck);

        var xaml = Xaml;
        Assert.Contains("Click=\"ExportSlideDeck_Click\"", ExtractElement(xaml, "<MenuFlyoutItem x:Name=\"ExportSlideDeckMenuItem\"", "MenuFlyoutItem"));
    }

    // ---------- 7. Renderer hooks ----------

    [Fact]
    public void Renderer_ExposesV150Hooks()
    {
        var html = Renderer;
        foreach (var hook in new[]
                 {
                     "window.setDiagramThemePreset = function", "window.setHostTokens = function", "window.setClickToInspect = function",
                     "window.highlightInspectedElement = function", "window.clearInspectedElement = function",
                     "window.enterPresentation = function", "window.presentationGoTo = function", "window.presentationStep = function",
                     "window.renderMermaidForExport = function (content, theme = 'light', cfg = null)",
                     "function applyDiagramInspectMap(", "type: 'diagramElementClick'", "type: 'presentationExit'",
                     "id=\"presentation-root\"", "id=\"presentation-counter\"", "id=\"presentation-progress\"", "mdd-preset-tokens"
                 })
        {
            Assert.Contains(hook, html);
        }

        // Forwarded keys: Ctrl+Shift+T and Ctrl+\ (physical key)
        Assert.Contains("isReopenTab ? 'T'", html);
        Assert.Contains("isSplitCompare ? 'Backslash'", html);
        Assert.Contains("e.code === 'Backslash'", html);

        // Earlier contracts
        var load = ExtractBody(html, "function loadLibraries");
        Assert.Contains("Promise.all", load);
        Assert.DoesNotContain("await loadScript(", load);
        Assert.Contains("isWorkspaceSearch ? 'F'", html);
    }

    // ---------- 8. Docs ----------

    [Fact]
    public void Docs_DescribeV150Features()
    {
        var readme = File.ReadAllText(FindRepoFile(".", "readme.md"));
        Assert.Contains("## What's new in 1.5.0", readme);
        foreach (var text in new[] { "Split Compare", "Theme Studio", "Diagram Inspector", "Presentation Mode", "--format deck", "--theme" })
        {
            Assert.Contains(text, readme);
        }

        var guide = File.ReadAllText(FindRepoFile("docs", "USER_GUIDE.md"));
        Assert.Contains("## 15. New in Version 1.5.0", guide);
        foreach (var text in new[] { "`Ctrl+Shift+T`", "`Ctrl+\\`", "`F5`", "`Shift+F5`", "`F11`", "Theme Studio", "Diagram Inspector", "Diagrams", "--theme", "deck" })
        {
            Assert.Contains(text, guide);
        }
    }

    // ---------- Helpers ----------

    private static string FindRepoFile(string folder, string fileName)
    {
        var dir = Directory.GetCurrentDirectory();
        while (dir != null)
        {
            var candidate = Path.Combine(dir, folder, fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new FileNotFoundException($"Could not find {folder}/{fileName}");
    }

    private static string ExtractBody(string source, string signatureStart)
    {
        var start = source.IndexOf(signatureStart, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{signatureStart}' not found");

        var open = source.IndexOf('{', start);
        var depth = 1;
        var i = open + 1;
        while (i < source.Length && depth > 0)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}') depth--;
            i++;
        }

        return source.Substring(open + 1, i - open - 2);
    }

    /// <summary>XAML text of an element (start tag through its matching end tag), counting nested same-name elements.</summary>
    private static string ExtractElement(string xaml, string startTag, string tagName)
    {
        var start = xaml.IndexOf(startTag, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{startTag}' not found");

        var tokens = new Regex($@"<{Regex.Escape(tagName)}[\s>/]|</{Regex.Escape(tagName)}>|/>");
        var depth = 0;
        var inStartTag = false;
        foreach (Match token in tokens.Matches(xaml, start))
        {
            if (token.Value.StartsWith("</", StringComparison.Ordinal))
            {
                depth--;
            }
            else if (token.Value == "/>")
            {
                if (inStartTag) depth--;
                inStartTag = false;
            }
            else
            {
                depth++;
                inStartTag = true;
                var tagEnd = xaml.IndexOf('>', token.Index);
                if (tagEnd > 0 && xaml[tagEnd - 1] != '/') inStartTag = false;
                continue;
            }

            if (depth == 0)
            {
                var end = token.Index + token.Length;
                return xaml.Substring(start, end - start);
            }
        }

        return xaml.Substring(start);
    }
}
