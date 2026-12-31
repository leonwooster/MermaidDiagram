using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source, XAML, App and the preview
/// page to check that the five v1.6.0 features are wired end to end: the Canvas Edit toolbar,
/// Git Diagram Diff &amp; Timeline, Generate from Folder, the external-change InfoBar with Watch &amp;
/// Auto-Export (GUI and CLI --watch), and High-DPI copy / PowerPoint / Markdown pack exports. They
/// also guard the WinUI rules the Linux stub build can't catch: no x:Bind converters in
/// MainWindow.xaml (CS1503: Window isn't a FrameworkElement), especially inside DataTemplates, and
/// theme tokens only (no hex colours) in the XAML and in the new renderer CSS.
/// </summary>
public class V160WiringTests
{
    private static string Source(string file) => File.ReadAllText(FindRepoFile("MermaidDiagramApp", file));

    private static string Xaml => Source("MainWindow.xaml");

    private static string Renderer => Source(Path.Combine("Assets", "UnifiedRenderer.html"));

    private static string AllMainWindowSources => string.Concat(
        Directory.GetFiles(AppFolder, "MainWindow*.cs").Select(File.ReadAllText));

    private static string AppFolder => Path.GetDirectoryName(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"))!;

    // ---------- W1–W4: XAML safety ----------

    [Fact]
    public void W1_Xaml_XBind_NeverUsesConverter()
    {
        Assert.DoesNotMatch(new Regex(@"\{x:Bind[^}]*Converter="), Xaml);
    }

    [Fact]
    public void W2_DataTemplates_UseOnlyPlainPathsOrStaticFunctionBindings_CS1503Guard()
    {
        var xaml = Xaml;
        var templates = DataTemplates(xaml);
        Assert.True(templates.Count >= 10, $"Expected the existing DataTemplates to be found, got {templates.Count}");

        var allowed = new Regex(@"^\{x:Bind\s+(?:[\w.]+|[\w:.]+\([^{}]*\))(?:\s*,\s*Mode=(?:OneTime|OneWay|TwoWay))?\s*\}$");
        var problems = new List<string>();
        foreach (var template in templates)
        {
            if (template.Contains("Converter={StaticResource", StringComparison.Ordinal) || template.Contains("Converter={ThemeResource", StringComparison.Ordinal))
            {
                problems.Add("converter resource in a DataTemplate");
            }
            foreach (Match binding in Regex.Matches(template, @"\{x:Bind[^}]*\}"))
            {
                if (!allowed.IsMatch(binding.Value)) problems.Add(binding.Value);
            }
        }

        Assert.True(problems.Count == 0,
            "x:Bind inside a MainWindow.xaml DataTemplate must be a plain path or a static function call: a converter makes the " +
            "XAML compiler generate a LookupConverter on the Window root, which fails CS1503 (MainWindow is not a FrameworkElement). " +
            "Offending: " + string.Join(" | ", problems.Distinct()));
    }

    [Fact]
    public void W2_TimelineTemplate_BindsPreformattedStrings()
    {
        var list = ExtractElement(Xaml, "<ListView x:Name=\"DiagramHistoryTimelineList\"", "ListView");
        Assert.Contains("x:DataType=\"viewmodels:GitCommitItem\"", list);
        Assert.Contains("Text=\"{x:Bind Subject}\"", list);
        Assert.Contains("Text=\"{x:Bind MetaLine}\"", list);
        Assert.DoesNotContain("Converter", list);
    }

    [Fact]
    public void W3_V160Display_IsAPureStaticHelper_UsedWithANamespacePrefix()
    {
        var display = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Converters"), "V160Display.cs"));
        Assert.Contains("public static class V160Display", display);
        foreach (var member in new[] { "StatusGlyph(", "StatusText(", "CountBadge(", "VisibleIf(", "RelativeDate(", "AutoExportBadgeText(" })
        {
            Assert.Contains(member, display);
        }
        Assert.DoesNotContain("IValueConverter", display);

        // Any XAML use of V160Display is a function binding through a namespace prefix
        foreach (Match use in Regex.Matches(Xaml, @"[\w:]*V160Display\."))
        {
            Assert.True(use.Value.StartsWith("helpers:", StringComparison.Ordinal) || use.Value.StartsWith("converters:", StringComparison.Ordinal), use.Value);
        }

        // The code-behind uses it for every computed badge text
        var history = Source("MainWindow.DiagramHistory.cs");
        Assert.Contains("V160Display.AddedOrNoChangesText(", history);
        Assert.Contains("V160Display.RemovedBadgeText(", history);
        Assert.Contains("V160Display.ModifiedBadgeText(", history);
        Assert.Contains("V160Display.AutoExportBadgeText(", Source("MainWindow.AutoExport.cs"));
    }

    [Fact]
    public void W4_Xaml_HasNoHexColours()
    {
        var xaml = Xaml;
        Assert.DoesNotMatch(new Regex(@"=""#[0-9A-Fa-f]{3,8}"""), xaml);
        Assert.DoesNotMatch(new Regex(@"<Color[^>]*>\s*#"), xaml);
    }

    [Theory]
    [InlineData("<Border x:Name=\"DiagramHistoryBar\"", "Border")]
    [InlineData("<ContentDialog x:Name=\"GenerateFromFolderDialog\"", "ContentDialog")]
    [InlineData("<ContentDialog x:Name=\"AutoExportDialog\"", "ContentDialog")]
    [InlineData("<ContentDialog x:Name=\"PortablePackDialog\"", "ContentDialog")]
    [InlineData("<StackPanel x:Name=\"InspectorCanvasActionsPanel\"", "StackPanel")]
    [InlineData("<StackPanel x:Name=\"ExternalChangeActionsPanel\"", "StackPanel")]
    [InlineData("<Button x:Name=\"AutoExportBadge\"", "Button")]
    [InlineData("<MenuBarItem x:Name=\"ToolsMenuBarItem\"", "MenuBarItem")]
    [InlineData("<MenuFlyoutSubItem x:Name=\"CopyImageOptionsMenu\"", "MenuFlyoutSubItem")]
    public void W4_NewXamlBlocks_UseThemeResourcesOnly(string startTag, string tagName)
    {
        var block = ExtractElement(Xaml, startTag, tagName);
        Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{3,8}\b(?![;\w])"), Regex.Replace(block, @"&#x[0-9A-Fa-f]+;", string.Empty));
        Assert.DoesNotMatch(new Regex(@"(Background|Foreground|Fill|BorderBrush)=""(White|Black|Red|Green|Blue|Gray|Grey)"""), block);
        foreach (Match brush in Regex.Matches(block, @"(Background|Foreground|Fill|BorderBrush)=""([^""]+)"""))
        {
            var value = brush.Groups[2].Value;
            Assert.True(value.StartsWith("{ThemeResource ", StringComparison.Ordinal) || value == "Transparent",
                $"{brush.Groups[1].Value}=\"{value}\" in {startTag} must be a ThemeResource token");
        }
    }

    // ---------- W5–W8: names, handlers, menu placement, preview rows ----------

    [Theory]
    [InlineData("ToolsMenuBarItem")]
    [InlineData("GenerateFromFolderMenuItem")]
    [InlineData("GitDiagramHistoryMenuItem")]
    [InlineData("WatchAutoExportMenuItem")]
    [InlineData("CanvasEditMenuItem")]
    [InlineData("ExportPptxMenuItem")]
    [InlineData("ExportPortablePackMenuItem")]
    [InlineData("ToolbarExportPptxMenuItem")]
    [InlineData("ToolbarExportPackMenuItem")]
    [InlineData("CopyDiagramImageMenuItem")]
    [InlineData("CopyImageOptionsMenu")]
    [InlineData("CopyScale2xMenuItem")]
    [InlineData("CopyScale3xMenuItem")]
    [InlineData("CopyScale4xMenuItem")]
    [InlineData("CopyTransparentMenuItem")]
    [InlineData("CopyFormatPngMenuItem")]
    [InlineData("CopyFormatSvgMenuItem")]
    [InlineData("DiagramHistoryBar")]
    [InlineData("DiagramHistoryTimelineButton")]
    [InlineData("DiagramHistoryTimelineList")]
    [InlineData("DiagramHistoryBeforeComboBox")]
    [InlineData("DiagramHistoryAfterComboBox")]
    [InlineData("DiagramHistoryDiagramComboBox")]
    [InlineData("DiagramHistoryAddedBadge")]
    [InlineData("DiagramHistoryRemovedBadge")]
    [InlineData("DiagramHistoryModifiedBadge")]
    [InlineData("DiagramHistoryRestoreButton")]
    [InlineData("DiagramHistoryExportButton")]
    [InlineData("DiagramHistoryCloseButton")]
    [InlineData("GenerateFromFolderDialog")]
    [InlineData("GenerateFolderPathTextBox")]
    [InlineData("GenerateModeComboBox")]
    [InlineData("GenerateMaxDepthNumberBox")]
    [InlineData("GenerateMaxNodesNumberBox")]
    [InlineData("GenerateRespectGitIgnoreCheckBox")]
    [InlineData("GenerateScanButton")]
    [InlineData("GenerateStatsText")]
    [InlineData("AutoExportDialog")]
    [InlineData("AutoExportEnabledToggle")]
    [InlineData("AutoExportFormatComboBox")]
    [InlineData("AutoExportFolderTextBox")]
    [InlineData("AutoExportBadge")]
    [InlineData("AutoExportBadgeText")]
    [InlineData("PortablePackDialog")]
    [InlineData("PortablePackZipRadio")]
    [InlineData("PortablePackFolderRadio")]
    [InlineData("InspectorCanvasActionsPanel")]
    [InlineData("InspectorShapeDropDown")]
    [InlineData("InspectorConnectButton")]
    [InlineData("InspectorDeleteNodeButton")]
    [InlineData("ExternalChangeCompareButton")]
    public void W5_Xaml_DeclaresV160Element(string name)
    {
        Assert.Contains($"x:Name=\"{name}\"", Xaml);
    }

    [Fact]
    public void W5_NewControls_HaveAutomationNames_AndLiveCounters()
    {
        var xaml = Xaml;
        foreach (var name in new[] { "DiagramHistoryTimelineButton", "DiagramHistoryCloseButton", "InspectorShapeDropDown", "AutoExportBadge", "GenerateFolderPathTextBox" })
        {
            var tagStart = xaml.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
            var tagEnd = xaml.IndexOf('>', tagStart);
            Assert.Contains("AutomationProperties.Name=", xaml.Substring(tagStart, tagEnd - tagStart));
        }
        Assert.Contains("AutomationProperties.LiveSetting=\"Polite\"", ExtractElement(xaml, "<Border x:Name=\"DiagramHistoryBar\"", "Border"));
        Assert.Matches(new Regex(@"x:Name=""GenerateStatsText""[^>]*AutomationProperties.LiveSetting=""Polite"""), xaml);
    }

    [Fact]
    public void W6_Xaml_EveryEventHandler_IsImplemented()
    {
        var xaml = Xaml;
        var sources = AllMainWindowSources;
        var events = new[]
        {
            "Click", "Toggled", "SelectionChanged", "TextChanged", "ItemClick", "KeyDown", "PreviewKeyDown", "Closed", "Closing",
            "Opening", "ValueChanged", "PrimaryButtonClick", "SecondaryButtonClick", "CloseButtonClick"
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

    [Theory]
    [InlineData("ExportPptxMenuItem", "ExportPptx_Click")]
    [InlineData("ToolbarExportPptxMenuItem", "ExportPptx_Click")]
    [InlineData("ExportPortablePackMenuItem", "ExportPortablePack_Click")]
    [InlineData("ToolbarExportPackMenuItem", "ExportPortablePack_Click")]
    [InlineData("GenerateFromFolderMenuItem", "GenerateFromFolder_Click")]
    [InlineData("GitDiagramHistoryMenuItem", "GitDiagramHistory_Click")]
    [InlineData("WatchAutoExportMenuItem", "WatchAutoExport_Click")]
    [InlineData("CanvasEditMenuItem", "CanvasEditMenuItem_Click")]
    [InlineData("CopyDiagramImageMenuItem", "CopyAsImage_Click")]
    [InlineData("CopyScale3xMenuItem", "CopyImageOption_Click")]
    [InlineData("CopyTransparentMenuItem", "CopyImageOption_Click")]
    [InlineData("CopyFormatSvgMenuItem", "CopyImageOption_Click")]
    [InlineData("ExternalChangeCompareButton", "ExternalChangeCompare_Click")]
    [InlineData("InspectorConnectButton", "InspectorConnect_Click")]
    [InlineData("InspectorDeleteNodeButton", "InspectorDeleteNode_Click")]
    [InlineData("DiagramHistoryExportButton", "DiagramHistoryExport_Click")]
    [InlineData("DiagramHistoryCloseButton", "DiagramHistoryClose_Click")]
    public void W6_MenuItemsAndButtons_UseTheirHandlers(string name, string handler)
    {
        Assert.Matches(new Regex($@"x:Name=""{name}""[^>]*Click=""{handler}"""), Xaml);
    }

    [Fact]
    public void W6_CopyOptions_UseTags_AndGroups()
    {
        var options = ExtractElement(Xaml, "<MenuFlyoutSubItem x:Name=\"CopyImageOptionsMenu\"", "MenuFlyoutSubItem");
        foreach (var tag in new[] { "scale:2", "scale:3", "scale:4", "transparent", "format:png", "format:svg" })
        {
            Assert.Contains($"Tag=\"{tag}\"", options);
        }
        Assert.Equal(3, Regex.Matches(options, "GroupName=\"CopyScale\"").Count);
        Assert.Equal(2, Regex.Matches(options, "GroupName=\"CopyFormat\"").Count);
        Assert.Contains("Text=\"High-DPI Copy Options\"", options);
        Assert.Contains("Text=\"Copy Diagram Image (High-DPI)\"", Xaml);
    }

    [Fact]
    public void W7_ToolsMenu_SitsBetweenViewAndHelp_WithShortcutTexts()
    {
        var xaml = Xaml;
        var view = xaml.IndexOf("<MenuBarItem Title=\"View\"", StringComparison.Ordinal);
        var tools = xaml.IndexOf("<MenuBarItem x:Name=\"ToolsMenuBarItem\" Title=\"Tools\"", StringComparison.Ordinal);
        var help = xaml.IndexOf("<MenuBarItem Title=\"Help\"", StringComparison.Ordinal);
        Assert.True(view >= 0 && tools > view && help > tools, $"View {view}, Tools {tools}, Help {help}");

        var menu = ExtractElement(xaml, "<MenuBarItem x:Name=\"ToolsMenuBarItem\"", "MenuBarItem");
        Assert.Contains("KeyboardAcceleratorTextOverride=\"Ctrl+Shift+G\"", menu);
        Assert.Contains("Text=\"Generate from Folder…\"", menu);
        Assert.Contains("Text=\"Watch &amp; Auto-Export…\"", menu);
        Assert.Matches(new Regex(@"x:Name=""CanvasEditMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+M"""), xaml);

        // File menu order: Slide Deck, then PowerPoint and the pack, then Batch Export
        var deck = xaml.IndexOf("x:Name=\"ExportSlideDeckMenuItem\"", StringComparison.Ordinal);
        var pptx = xaml.IndexOf("x:Name=\"ExportPptxMenuItem\"", StringComparison.Ordinal);
        var pack = xaml.IndexOf("x:Name=\"ExportPortablePackMenuItem\"", StringComparison.Ordinal);
        var batch = xaml.IndexOf("x:Name=\"BatchExportMenuItem\"", StringComparison.Ordinal);
        Assert.True(deck < pptx && pptx < pack && pack < batch);
    }

    [Fact]
    public void W8_PreviewGrid_HasHistoryRow_AndKeepsTheDefaultSplit()
    {
        var xaml = Xaml;
        Assert.Matches(new Regex(@"<WebView2 x:Name=""PreviewBrowser""[^>]*Grid\.Row=""1"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""PreviewLoadingOverlay""\s+Grid\.Row=""1"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""FloatingRefreshButton""\s+Grid\.Row=""1"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""ZoomControlsPanel""\s+Grid\.Row=""1"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""DiagramHistoryBar""\s+Grid\.Row=""0""\s+Visibility=""Collapsed"""), xaml);

        var previewGrid = xaml.Substring(xaml.IndexOf("<Grid Grid.Column=\"6\">", StringComparison.Ordinal), 400);
        Assert.Contains("<RowDefinition Height=\"Auto\"/>", previewGrid);
        Assert.Contains("<RowDefinition Height=\"*\"/>", previewGrid);

        Assert.Contains("<ColumnDefinition x:Name=\"EditorColumn\" Width=\"3*\"/>", xaml);
        Assert.Contains("<ColumnDefinition x:Name=\"PreviewColumn\" Width=\"7*\"/>", xaml);
    }

    [Fact]
    public void W8_OffMeansInvisible_ForTheNewChrome()
    {
        var xaml = Xaml;
        Assert.Matches(new Regex(@"x:Name=""AutoExportBadge""\s+Visibility=""Collapsed"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""InspectorCanvasActionsPanel""[^>]*Visibility=""Collapsed"""), xaml);
        Assert.Contains("Visibility = Visibility.Collapsed", ExtractBody(Source("MainWindow.DiagramHistory.cs"), "private async void CloseDiagramHistory("));
    }

    // ---------- W9–W18: C# wiring ----------

    [Theory]
    [InlineData("case WebMessageTypes.CanvasAddNode")]
    [InlineData("case WebMessageTypes.CanvasConnectNodes")]
    [InlineData("case WebMessageTypes.CanvasChangeNodeShape")]
    [InlineData("case WebMessageTypes.CanvasDeleteNode")]
    [InlineData("case WebMessageTypes.CanvasDeleteEdge")]
    [InlineData("case WebMessageTypes.CanvasPreferences")]
    [InlineData("case WebMessageTypes.CanvasExit")]
    [InlineData("case WebMessageTypes.DiagramDiffExit")]
    [InlineData("case WebMessageTypes.DiagramDiffPreferences")]
    [InlineData("\"G\" when key.CtrlKey && key.ShiftKey")]
    [InlineData("\"M\" when key.CtrlKey && key.ShiftKey")]
    [InlineData("\"Z\" when key.CtrlKey")]
    [InlineData("\"Y\" when key.CtrlKey")]
    public void W9_WebView_DispatchesV160MessagesAndKeys(string fragment)
    {
        Assert.Contains(fragment, Source("MainWindow.WebView.cs"));
    }

    [Fact]
    public void W9_ForwardedKeys_CallTheV160Actions()
    {
        var keys = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleForwardedKey(");
        Assert.Contains("ToggleDiagramHistory", keys);
        Assert.Contains("ToggleCanvasEdit", keys);
        Assert.Contains("CanvasUndo", keys);
        Assert.Contains("CanvasRedo", keys);

        // Window shortcuts: handled in PreviewKeyDown (works while Focus Mode hides the menu bar)
        var keyDown = ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_PreviewKeyDown(");
        Assert.Contains("TryHandleV160Key(e)", keyDown);
        Assert.True(keyDown.IndexOf("TryHandleTabCommandKey(e)", StringComparison.Ordinal) < keyDown.IndexOf("TryHandleV160Key(e)", StringComparison.Ordinal));
        var v160Key = ExtractBody(Source("MainWindow.UI.cs"), "private bool TryHandleV160Key(");
        Assert.Contains("VirtualKey.G", v160Key);
        Assert.Contains("VirtualKey.M", v160Key);
        Assert.Contains("IsContentDialogOpen()", v160Key);
    }

    [Theory]
    [InlineData("HandleCanvasAddNode")]
    [InlineData("HandleCanvasConnectNodes")]
    [InlineData("HandleCanvasChangeNodeShape")]
    [InlineData("HandleCanvasDeleteNode")]
    [InlineData("HandleCanvasDeleteEdge")]
    public void W10_CanvasHandlers_CheckDocId_UseTheService_AndApplyOneEdit(string handler)
    {
        var body = ExtractBody(Source("MainWindow.CanvasEdit.cs"), $"private void {handler}(");
        Assert.Contains("docId", body);
        Assert.Contains("MermaidCanvasEditService.", body);
        Assert.Contains("ApplyCanvasEdit(", body);
        Assert.Contains("string.Join(\"\\n\", CodeEditor.Lines)", body);
        Assert.Contains("IsMarkdownContent(_currentContentType)", body);
    }

    [Fact]
    public void W10_CanvasAndInspectorEdits_ShareTryApplySourceEdit()
    {
        var canvas = Source("MainWindow.CanvasEdit.cs");
        Assert.Contains("TryApplySourceEdit(", ExtractBody(canvas, "private void ApplyCanvasEdit("));
        Assert.Contains("TryApplySourceEdit(", ExtractBody(Source("MainWindow.Inspector.cs"), "private bool ApplyInspectorEdit("));

        var apply = ExtractBody(canvas, "private bool TryApplySourceEdit(");
        Assert.Contains("MatchesExpected", apply);
        Assert.Contains("SetSelection(", apply);
        Assert.Contains("SelectedText", apply);

        var guard = ExtractBody(canvas, "private bool IsCanvasMessageForActiveTab(");
        Assert.Contains("_isCanvasEditEnabled", guard);
        Assert.Contains("_presentation.IsActive", guard);
        Assert.Contains("_isClosed", guard);
        Assert.Contains("active.Id.ToString(\"N\")", guard);
    }

    [Fact]
    public void W10_CanvasUndoRedo_UseTheEditor_WithAFallbackHint()
    {
        var canvas = Source("MainWindow.CanvasEdit.cs");
        Assert.Contains("CodeEditor.Undo()", ExtractBody(canvas, "private void CanvasUndo("));
        Assert.Contains("Press Ctrl+Z in the editor to undo", ExtractBody(canvas, "private void CanvasUndo("));
        Assert.Contains("CodeEditor.Redo()", ExtractBody(canvas, "private void CanvasRedo("));
        // The edge map travels with every render, next to the inspect map
        Assert.Contains("\\\"edgeMap\\\":", Source("MainWindow.ScrollSync.cs"));
        Assert.Contains("MermaidCanvasEditService.SerializeEdgeMap(", canvas);
    }

    [Fact]
    public void W10_InspectorQuickActions_AreFlowchartNodesOnly()
    {
        var inspector = Source("MainWindow.Inspector.cs");
        Assert.Contains("InspectorCanvasActionsPanel.Visibility = location.Kind == \"node\" && location.DiagramType == \"flowchart\"", inspector);
        Assert.Contains("MermaidCanvasEditService.ChangeNodeShape(", ExtractBody(inspector, "private void InspectorShape_Click("));
        Assert.Contains("MermaidCanvasEditService.DeleteNode(", ExtractBody(inspector, "private void InspectorDeleteNode_Click("));
        Assert.Contains("window.canvasBeginConnect", ExtractBody(inspector, "private async void InspectorConnect_Click("));
    }

    [Fact]
    public void W11_EscapePriority_PresentationThenDiagramHistoryThenFocusMode()
    {
        var body = ExtractBody(Source("MainWindow.WebView.cs"), "private void ExitFullScreenOrPresentation(");
        var presentation = body.IndexOf("TryExitPresentationOnEscape()", StringComparison.Ordinal);
        var history = body.IndexOf("TryExitDiagramHistoryOnEscape()", StringComparison.Ordinal);
        var focus = body.IndexOf("TryExitFocusModeOnEscape()", StringComparison.Ordinal);
        Assert.True(presentation >= 0 && history > presentation && focus > history, $"{presentation} {history} {focus}");
    }

    [Fact]
    public void W12_NoFileSystemWatcherInWindowOrApp_OnlyInTheWatchService()
    {
        foreach (var file in Directory.GetFiles(AppFolder, "MainWindow*.cs").Concat(Directory.GetFiles(AppFolder, "App*.cs")))
        {
            Assert.DoesNotContain("new FileSystemWatcher", File.ReadAllText(file));
        }
        Assert.Contains("IncludeSubdirectories", Source(Path.Combine("Services", "ExternalFileWatchService.cs")));
    }

    [Fact]
    public void W13_GitHistory_UsesArgumentListOnly_WithValidatedHashesAndDoubleDash()
    {
        var git = Source(Path.Combine("Services", "GitDiagramHistoryService.cs"));
        Assert.Contains("RunGitAsync(", git);
        Assert.Contains("IsValidCommitHash(", git);
        Assert.Contains("\"--\"", git);
        Assert.DoesNotContain(".Arguments =", git);
        Assert.DoesNotContain("UseShellExecute = true", git);
        Assert.DoesNotContain("cmd.exe", git);
        Assert.DoesNotContain("powershell", git, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void W13_Generator_StartsNoProcesses_AndServicesNeverUseTheShell()
    {
        var services = Path.Combine(AppFolder, "Services");
        foreach (var file in new[] { "CodebaseMermaidGeneratorService.cs", "CodebaseSchemaParsers.cs", "CodebaseTypeParsers.cs", "CodebaseImportParsers.cs",
                     "CodebaseMermaidEmitter.cs", "PhysicalCodebaseFileSource.cs", "GitIgnoreMatcher.cs" })
        {
            Assert.DoesNotContain("Process.Start(", File.ReadAllText(Path.Combine(services, file)));
        }

        var allowList = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // existing Launcher uses would go here; none today
        var offenders = Directory.GetFiles(services, "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("UseShellExecute = true", StringComparison.Ordinal) && !allowList.Contains(Path.GetFileName(f)))
            .Select(Path.GetFileName)
            .ToList();
        Assert.True(offenders.Count == 0, "UseShellExecute = true in: " + string.Join(", ", offenders));
    }

    [Fact]
    public void W14_PptxBuilder_IsZipArchiveOnly_16x9()
    {
        var pptx = Source(Path.Combine("Services", "PptxDeckBuilderService.cs"));
        Assert.Contains("ZipArchive", pptx);
        Assert.Contains("12192000", pptx);
        Assert.Contains("6858000", pptx);
        Assert.DoesNotContain("DocumentFormat.OpenXml", pptx);
        Assert.DoesNotContain("Microsoft.Office.Interop", pptx);
    }

    [Fact]
    public void W14_NoNewPackageReferences()
    {
        var project = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        var packages = Regex.Matches(project, @"<PackageReference Include=""([^""]+)""").Select(m => m.Groups[1].Value).ToList();
        var known = new[]
        {
            "DocumentFormat.OpenXml", "Microsoft.Extensions.DependencyInjection", "Markdig", "Microsoft.Windows.SDK.BuildTools",
            "Microsoft.WindowsAppSDK", "Svg.Skia", "SkiaSharp", "System.Drawing.Common", "TextControlBox.WinUI.JuliusKirsch",
            "CommunityToolkit.WinUI.UI.Controls"
        };
        Assert.All(packages, p => Assert.Contains(p, known));
    }

    [Fact]
    public void W15_Cli_WatchLoop_AndPackLayout()
    {
        var cli = Source("App.CliExport.cs");
        Assert.Contains("parsed.Watch", cli);
        Assert.Contains("CancelKeyPress", cli);
        Assert.Contains("ExternalFileWatchService", cli);
        Assert.Contains("PackAsFolder = parsed.PackAsFolder", cli);
        Assert.Contains("IncludeOnly = new[] { change.Path }", cli);
        Assert.Contains("Watching {request.InputPath} for changes. Press Ctrl+C to stop.", cli);
        Assert.Contains("excludeDirectory: outputRoot", cli);
        Assert.DoesNotContain("new FileSystemWatcher", cli);

        var usage = MermaidDiagramApp.Services.CliExportOptionsParser.UsageText;
        Assert.Contains("--watch", usage);
        Assert.Contains("pptx", usage);
        Assert.Contains("pack", usage);
    }

    [Fact]
    public void W16_App_RegistersTheV160Services()
    {
        var app = Source("App.xaml.cs");
        foreach (var service in new[] { "GitDiagramHistoryService", "CodebaseMermaidGeneratorService", "CanvasSettingsService", "GitHistorySettingsService",
                     "GeneratorSettingsService", "AutoExportSettingsService", "DiagramCopySettingsService" })
        {
            Assert.Contains($"services.AddSingleton(_ => new {service}())", app);
        }
    }

    [Fact]
    public void W17_CtrlShiftC_StillCopyAsImage_NowWithHighDpiOptions()
    {
        var xaml = Xaml;
        Assert.Contains("<KeyboardAccelerator Key=\"C\" Modifiers=\"Control,Shift\"/>", xaml);
        var clipboard = Source("MainWindow.Clipboard.cs");
        Assert.Contains("private async void CopyAsImage_Click(", clipboard);
        var execute = ExtractBody(clipboard, "private async Task ExecuteCopyAsImageAsync(");
        Assert.Contains("_diagramCopySettings", execute);
        Assert.Contains("window.copyDiagram", execute);
        Assert.Contains("CopyOrchestrator.ExecuteAsync(", execute);   // pure Markdown: the v1.5 viewport capture

        var withOptions = ExtractBody(clipboard, "private async Task CopyDiagramWithOptionsAsync(");
        Assert.Contains("CopyPngAsync(svgContent, settings.Scale, settings.Transparent)", withOptions);
        Assert.Contains("TryTakePendingCopyRequest()", Source("MainWindow.WebView.cs"));
        Assert.Contains("DiagramExportService.TransparentBackground", clipboard);
    }

    [Fact]
    public void W18_ExternalChange_KeepsTheReloadEngine_AddsCompare()
    {
        var watch = Source("MainWindow.FileWatch.cs");
        Assert.Contains("ExternalChangeCompare_Click", watch);
        Assert.Contains("Keep Mine", watch);
        Assert.Contains("ReloadDecision.Decide(", watch);
        Assert.Contains("Nothing is lost until you choose.", watch);
        Assert.Contains("ShowTextCompareAsync(", watch);
        Assert.Contains("TriggerAutoExport(path, AutoExportTrigger.ExternalChange, diskHash)", watch);
        Assert.Contains("TriggerAutoExport(filePath, AutoExportTrigger.Save,", Source("MainWindow.FileOps.cs"));
        Assert.Contains("\"Visual diff\"", Source("MainWindow.GitDiff.cs"));
    }

    [Fact]
    public void DiagramHistory_ClosesOnTabSwitch_AndRestoresAsOneUndoStep()
    {
        Assert.Contains("CloseDiagramHistoryForTabSwitch(tab.Id)", Source("MainWindow.Tabs.cs"));
        var history = Source("MainWindow.DiagramHistory.cs");
        Assert.Contains("Diagram History closed (switched tabs)", history);
        Assert.Contains("TryApplySourceEdit(", ExtractBody(history, "private bool RestoreDiagramInEditor("));
        Assert.Contains("CodeEditor.SelectedText", ExtractBody(history, "private void RestoreWholeEditorText("));
        Assert.Contains("GitDiagramHistory.GetFileHistoryAsync(", history);
        Assert.Contains("MermaidDiagramDiffService.PairDiagrams(", history);
        Assert.Contains("MermaidDiagramDiffService.BuildHighlightPayload(", history);
        Assert.Contains("DiagramDiffReportBuilder.Build(", history);
        Assert.Contains("window.getDiagramDiffSvgs", history);
        Assert.Contains("This file isn't in a Git repository", history);
        Assert.Contains("Save the file to see its Git history", history);
        Assert.DoesNotContain("SaveSession", history);
    }

    [Fact]
    public void Generator_OpensAnUntitledDirtyTab()
    {
        var generator = Source("MainWindow.CodebaseGenerator.cs");
        var open = ExtractBody(generator, "private async Task OpenGeneratedDiagramAsync(");
        Assert.Contains("_tabService.AddTab(string.Empty, source, ContentType.Mermaid)", open);
        Assert.Contains("_tabService.MarkDirty(tab.Id, true)", open);
        Assert.Contains("Choose an existing folder", generator);
        Assert.Contains("CodebaseGenerator.GenerateAsync(", generator);
        Assert.Contains("_generatorSettings.Save(", generator);
    }

    [Fact]
    public void AutoExport_IsSessionOnly_AndUsesTheBatchPipeline()
    {
        var auto = Source("MainWindow.AutoExport.cs");
        Assert.Contains("new AutoExportScheduler(RunAutoExportAsync) { IsEnabled = false }", auto);
        Assert.Contains("BatchExportHost.CreateExporter(", auto);
        Assert.Contains("CreateBatchExportRenderers(", auto);
        Assert.Contains("_batchExportTheme = theme", auto);
        Assert.Contains("PackAsFolder = profile.PackAsFolder", auto);
        Assert.Contains("Save the file first", auto);
        Assert.DoesNotContain("SaveEnabled", auto);
    }

    [Fact]
    public void PptxAndPackExports_AreWired()
    {
        var pptx = Source("MainWindow.PptxExport.cs");
        Assert.Contains("PptxDeckPlanner.Plan(", pptx);
        Assert.Contains("BatchExportFormat.Pptx", pptx);
        Assert.Contains("ExportFormats.Extension(ExportFormat.Pptx)", pptx);
        var pack = Source("MainWindow.PortablePack.cs");
        Assert.Contains("PortableMarkdownPackService.Plan(", pack);
        Assert.Contains("PortableMarkdownPackService.Assemble(", pack);
        Assert.Contains("PortableMarkdownPackService.WriteAsync(", pack);
        Assert.Contains("PortablePackLayout.Folder", pack);
        var batch = Source("MainWindow.BatchExport.cs");
        Assert.Contains("BatchExportFormat.Pptx, BatchExportFormat.Pack", batch);
        Assert.Contains("<x:String>PowerPoint (.pptx)</x:String>", Xaml);
        Assert.Contains("<x:String>Portable Markdown Pack</x:String>", Xaml);
    }

    // ---------- W19–W21: renderer ----------

    [Theory]
    [InlineData("'canvasAddNode'")]
    [InlineData("'canvasConnectNodes'")]
    [InlineData("'canvasChangeNodeShape'")]
    [InlineData("'canvasDeleteNode'")]
    [InlineData("'canvasDeleteEdge'")]
    [InlineData("'canvasPreferences'")]
    [InlineData("'canvasExit'")]
    [InlineData("'diagramDiffExit'")]
    [InlineData("'diagramDiffPreferences'")]
    [InlineData("window.setCanvasEdit")]
    [InlineData("window.canvasEditResult")]
    [InlineData("window.canvasBeginConnect")]
    [InlineData("window.enterDiagramDiff")]
    [InlineData("window.updateDiagramDiff")]
    [InlineData("window.exitDiagramDiff")]
    [InlineData("window.getDiagramDiffSvgs")]
    [InlineData("window.isDiagramDiffOpen")]
    [InlineData("id=\"mdd-canvas-bar\"")]
    [InlineData("role=\"toolbar\" aria-label=\"Canvas edit\"")]
    [InlineData("id=\"mdd-canvas-prompt\"")]
    [InlineData("id=\"mdd-canvas-menu\"")]
    [InlineData("id=\"mdd-diff-view\"")]
    [InlineData("--mdd-diff-added")]
    [InlineData("--mdd-diff-removed")]
    [InlineData("--mdd-diff-modified")]
    [InlineData("--mdd-canvas-hit")]
    [InlineData("isGitHistory")]
    [InlineData("isCanvasToggle")]
    [InlineData("isCanvasUndo")]
    [InlineData("edgeMap: Array.isArray(o.edgeMap)")]
    [InlineData("data-edge-from")]
    public void W19_Renderer_HasV160Hooks(string fragment)
    {
        Assert.Contains(fragment, Renderer);
    }

    [Fact]
    public void W19_DiffTokens_DefinedForDarkAndLight()
    {
        var renderer = Renderer;
        var body = ExtractCssBlock(renderer, "        body {");
        var light = ExtractCssBlock(renderer, "        body.light-theme {");
        foreach (var token in new[] { "--mdd-diff-added:", "--mdd-diff-added-fill:", "--mdd-diff-removed:", "--mdd-diff-removed-fill:", "--mdd-diff-modified:", "--mdd-diff-modified-fill:", "--mdd-canvas-hit:" })
        {
            Assert.Contains(token, body);
            Assert.Contains(token, light);
        }
        Assert.Contains("--mdd-diff-added: #3fb950;", body);
        Assert.Contains("--mdd-diff-added: #1a7f37;", light);
    }

    [Fact]
    public void W20_EarlierRendererContracts_StillHold()
    {
        var renderer = Renderer;
        var loadLibraries = ExtractBody(renderer, "function loadLibraries");
        Assert.Contains("Promise.all", loadLibraries);
        Assert.DoesNotContain("await loadScript(", loadLibraries);
        foreach (var contract in new[] { "copyPng", "copySvg", "jumpToLine", "diagramError", "diagramElementClick", "enterPresentation", "setDiagramThemePreset" })
        {
            Assert.Contains(contract, renderer);
        }
        Assert.DoesNotContain("Markdig", renderer);
    }

    [Fact]
    public void W21_NewRendererCss_UsesTokensOnly()
    {
        var renderer = Renderer;
        var styleStart = renderer.IndexOf("<style>", StringComparison.Ordinal);
        var styleEnd = renderer.IndexOf("</style>", styleStart, StringComparison.Ordinal);
        var css = renderer.Substring(styleStart, styleEnd - styleStart);

        var rules = Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}")
            .Where(m => m.Groups[1].Value.Contains(".mdd-canvas-", StringComparison.Ordinal) || m.Groups[1].Value.Contains(".mdd-diff-", StringComparison.Ordinal))
            .ToList();
        Assert.True(rules.Count >= 20, $"Expected the .mdd-canvas-* / .mdd-diff-* rules, found {rules.Count}");
        foreach (var rule in rules)
        {
            var declarations = rule.Groups[2].Value;
            Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{3,8}\b"), declarations);
            Assert.DoesNotMatch(new Regex(@"\b(rgba?|hsla?)\("), declarations);
            Assert.DoesNotMatch(new Regex(@":\s*(white|black|red|green|blue|gray|grey)\b", RegexOptions.IgnoreCase), declarations);
        }
    }

    [Fact]
    public void Renderer_CanvasKeys_RespectTextFields_AndEscapeOrder()
    {
        var renderer = Renderer;
        var keys = ExtractBody(renderer, "function handleCanvasKeydown");
        Assert.Contains("isTextInput(e.target)", keys);
        Assert.Contains("stopImmediatePropagation", keys);
        var prompt = keys.IndexOf("canvasState.prompt", StringComparison.Ordinal);
        var tool = keys.IndexOf("canvasState.tool !== 'select'", StringComparison.Ordinal);
        Assert.True(prompt >= 0 && tool > prompt, "Esc cancels the label prompt before the pending tool");
        Assert.Contains("window.addEventListener('keydown', handleCanvasKeydown, true)", renderer);
        // Copies / exports never carry the canvas hit paths
        Assert.Contains("stripCanvasDecorations(clone);", ExtractBody(renderer, "function serializeSvg"));
    }

    [Fact]
    public void VersionIs160_Everywhere()
    {
        Assert.Contains("<Version>1.6.0</Version>", File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj")));
        Assert.Contains("Version=\"1.6.0.0\"", File.ReadAllText(FindRepoFile("MermaidDiagramApp", "Package.appxmanifest")));
        Assert.Contains("#define MyAppVersion \"1.6.0\"", File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss")));
        Assert.Equal("1.6.0", MermaidDiagramApp.Services.AppUpdateService.FallbackCurrentVersion);
        Assert.Contains("What's new in 1.6.0", File.ReadAllText(FindRepoFile(string.Empty, "readme.md")));
        var guide = File.ReadAllText(FindRepoFile("docs", "USER_GUIDE.md"));
        Assert.Contains("## 16. New in Version 1.6.0", guide);
        Assert.Contains("`Ctrl+Shift+G`", guide);
        Assert.Contains("`Ctrl+Shift+M`", guide);
        Assert.Contains("--watch", guide);
    }

    // ---------- Helpers ----------

    private static List<string> DataTemplates(string xaml)
    {
        var templates = new List<string>();
        var index = 0;
        while ((index = xaml.IndexOf("<DataTemplate", index, StringComparison.Ordinal)) >= 0)
        {
            var element = ExtractElement(xaml.Substring(index), "<DataTemplate", "DataTemplate");
            templates.Add(element);
            index += "<DataTemplate".Length;
        }
        return templates;
    }

    private static string ExtractCssBlock(string source, string selectorLine)
    {
        var start = source.IndexOf(selectorLine, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{selectorLine}' not found");
        var end = source.IndexOf('}', start);
        return source.Substring(start, end - start);
    }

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

        Assert.Fail($"No end tag for '{startTag}'");
        return string.Empty;
    }
}
