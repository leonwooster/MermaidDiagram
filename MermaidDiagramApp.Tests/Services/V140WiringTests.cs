using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source, XAML, App and the preview
/// page to check that the five v1.4.0 features are wired end to end: the diagram lightbox, Sync
/// Scroll, the Ctrl+K snippet picker, Git badges with Compare, and batch / command-line export,
/// with theme tokens only and an uncluttered toolbar.
/// </summary>
public class V140WiringTests
{
    private static string Source(string file) => File.ReadAllText(FindRepoFile("MermaidDiagramApp", file));

    private static string Xaml => Source("MainWindow.xaml");

    private static string Renderer => Source(Path.Combine("Assets", "UnifiedRenderer.html"));

    // ---------- 1. Diagram lightbox ----------

    [Fact]
    public void Renderer_HasLightboxOverlay_PanZoomControls_AndCopyButtons()
    {
        var html = Renderer;

        Assert.Contains("<div id=\"diagram-lightbox\" class=\"diagram-lightbox\" role=\"dialog\"", html);
        Assert.Contains("function zoomLightboxAt(", html);
        Assert.Contains("function applyLightboxTransform(", html);
        Assert.Contains("lightboxState.drag = {", html);
        Assert.Contains("case 'copyPng': copyLightboxDiagram('png'); break;", html);
        Assert.Contains("case 'copySvg': copyLightboxDiagram('svg'); break;", html);
        Assert.Contains("window.openPrimaryDiagramLightbox = function", html);
        // The lightbox reports copies through the same message as the hover toolbar
        Assert.Contains("postToHost({ type: 'diagramAction', action: 'copySvg', svgContent: serializeSvg(svgElement) });", ExtractBody(html, "function copyLightboxDiagram("));
    }

    [Fact]
    public void ViewMenu_ExpandsLightbox_AndHostHandlesItsCopyMessages()
    {
        var xaml = Xaml;
        Assert.Contains("x:Name=\"ExpandDiagramLightboxMenuItem\"", xaml);
        Assert.Contains("Click=\"ExpandDiagramLightbox_Click\"", xaml);

        var clipboard = Source("MainWindow.Clipboard.cs");
        Assert.Contains("window.openPrimaryDiagramLightbox", ExtractBody(clipboard, "private async void ExpandDiagramLightbox_Click("));
        Assert.Contains("ExpandDiagramLightboxMenuItem.IsEnabled = hasDiagram;", ExtractBody(clipboard, "private void UpdateDiagramCopyCommands("));

        var action = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleDiagramAction(");
        Assert.Contains("CopyDiagramToClipboardAsync(svgContent, DiagramClipboardFormat.Png)", action);
        Assert.Contains("CopyDiagramToClipboardAsync(svgContent, DiagramClipboardFormat.Svg)", action);
    }

    // ---------- 2. Sync Scroll ----------

    [Fact]
    public void ViewMenu_HasPersistedSyncScrollToggle()
    {
        var xaml = Xaml;
        Assert.Contains("<ToggleMenuFlyoutItem x:Name=\"SyncScrollMenuItem\"", xaml);
        Assert.Contains("Text=\"Sync Scroll\"", xaml);
        Assert.Contains("Click=\"SyncScrollMenuItem_Click\"", xaml);

        var restore = ExtractBody(Source("MainWindow.ViewLayout.cs"), "private void RestoreViewLayout(");
        Assert.Contains("syncScrollEnabled = settings.IsSyncScrollEnabled;", restore);
        Assert.Contains("ApplySyncScrollSetting(syncScrollEnabled);", restore);

        var scrollSync = Source("MainWindow.ScrollSync.cs");
        var toggle = ExtractBody(scrollSync, "private void SyncScrollMenuItem_Click(");
        Assert.Contains("_viewLayoutSettings.SaveSyncScrollEnabled(enabled);", toggle);
        Assert.Contains("_scrollSyncController.SetEnabled(enabled);", ExtractBody(scrollSync, "private void ApplySyncScrollSetting("));
    }

    [Fact]
    public void EditorToPreview_UsesControllerMapperAndRendererHelper()
    {
        var scrollSync = Source("MainWindow.ScrollSync.cs");
        var sync = ExtractBody(scrollSync, "private async Task SyncPreviewToEditorScrollAsync(");
        Assert.Contains("_scrollSyncController.TryBeginSync(ScrollSyncSource.Editor)", sync);
        Assert.Contains("ScrollSyncMapper.MapLineToFractionWithAnchors(", sync);
        Assert.Contains("window.syncPreviewScrollFraction", sync);

        // TextControlBox 1.1.5 has no scroll event: the editor's VerticalScroll is sampled
        Assert.Contains("CodeEditor.VerticalScroll", ExtractBody(scrollSync, "private void EditorScrollPollTimer_Tick("));
        Assert.DoesNotMatch(new Regex(@"CodeEditor\.(Scroll|ViewChanged|ScrollChanged|VerticalScrollChanged)\s*\+="), scrollSync);

        // Click-to-sync is kept
        Assert.Contains("CodeEditor.PointerPressed += CodeEditor_PointerPressed;", ExtractBody(scrollSync, "private void InitializeSynchronizedScrolling("));
        Assert.Contains("window.revealSourceLine", scrollSync);
    }

    [Fact]
    public void PreviewToEditor_IsParsedAndMappedBack()
    {
        var parser = Source(Path.Combine("Services", "WebMessageParser.cs"));
        Assert.Contains("public const string PreviewScroll = \"previewScroll\";", parser);
        Assert.Contains("public const string PreviewScrollAnchors = \"previewScrollAnchors\";", parser);

        var handler = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleWebMessage(");
        Assert.Contains("case WebMessageTypes.PreviewScroll:", handler);
        Assert.Contains("case WebMessageTypes.PreviewScrollAnchors:", handler);

        var scrollSync = Source("MainWindow.ScrollSync.cs");
        Assert.Contains("_scrollSyncController.TryBeginSync(ScrollSyncSource.Preview)", ExtractBody(scrollSync, "private void HandlePreviewScrollMessage("));
        var editor = ExtractBody(scrollSync, "private void ScrollEditorToFraction(");
        Assert.Contains("ScrollSyncMapper.MapFractionToLineWithAnchors(", editor);
        // Our own editor scroll must not be mirrored back to the preview
        Assert.Contains("_lastEditorVerticalScroll = CodeEditor.VerticalScroll;", editor);
    }

    [Fact]
    public void Renderer_ReportsUserScrolls_AndIgnoresProgrammaticOnes()
    {
        var html = Renderer;

        Assert.Contains("window.syncPreviewScrollFraction = function", html);
        Assert.Contains("postToHost({ type: 'previewScroll', fraction: fraction, topLine: findTopSourceLine() });", html);
        Assert.Contains("postToHost({ type: 'previewScrollAnchors', anchors: anchors });", html);
        Assert.Contains("window.addEventListener('scroll', onPreviewScroll, { passive: true });", html);
        Assert.Contains("installScrollSync();", html);

        Assert.Contains("markProgrammaticScroll(", ExtractBody(html, "window.syncPreviewScrollFraction = function"));
        Assert.Contains("markProgrammaticScroll(", ExtractBody(html, "window.revealSourceLine = function"));
        Assert.Contains("markProgrammaticScroll(", ExtractBody(html, "window.scrollToHeading = function"));
        Assert.Contains("markProgrammaticScroll(", ExtractBody(html, "function swapContent("));

        var onScroll = ExtractBody(html, "function onPreviewScroll(");
        Assert.Contains("scrollSyncState.programmaticUntil", onScroll);
        Assert.Contains("SCROLL_SYNC_INTENT_MS", onScroll);
    }

    // ---------- 3. Snippets (Ctrl+K) ----------

    [Fact]
    public void EditMenu_HasSnippetPicker_WithCtrlK_AndSaveSelection()
    {
        var xaml = Xaml;

        Assert.Contains("x:Name=\"InsertSnippetMenuItem\"", xaml);
        Assert.Contains("Text=\"Insert Mermaid Template / Snippet…\"", xaml);
        Assert.Contains("KeyboardAcceleratorTextOverride=\"Ctrl+K\"", xaml);
        Assert.Contains("Click=\"InsertSnippet_Click\"", xaml);
        Assert.Contains("Text=\"Save Selection as Snippet…\"", xaml);
        Assert.Contains("Click=\"SaveSelectionAsSnippet_Click\"", xaml);

        var picker = ExtractElement(xaml, "<ContentDialog x:Name=\"SnippetPickerDialog\"", "ContentDialog");
        Assert.Contains("PrimaryButtonText=\"Insert\"", picker);
        Assert.Contains("x:Name=\"SnippetSearchBox\"", picker);
        Assert.Contains("x:Name=\"SnippetCategoryComboBox\"", picker);
        Assert.Contains("x:DataType=\"viewmodels:SnippetListItem\"", picker);
        Assert.Contains("x:Name=\"SnippetPreviewCode\"", picker);
        Assert.Contains("FontFamily=\"Cascadia Mono, Consolas, Courier New\"", picker);
        Assert.Contains("x:Name=\"SnippetDeleteButton\"", picker);

        Assert.Contains("PrimaryButtonClick=\"SaveSnippetDialog_PrimaryButtonClick\"", ExtractElement(xaml, "<ContentDialog x:Name=\"SaveSnippetDialog\"", "ContentDialog"));
    }

    [Fact]
    public void CtrlK_IsHandledOnce_FromEditorAndPreview()
    {
        var xaml = Xaml;
        // Shown as text only; no accelerator (it would fire twice with PreviewKeyDown) and no other Ctrl+K
        Assert.DoesNotMatch(new Regex(@"<KeyboardAccelerator\s+Key=""K"""), xaml);
        Assert.DoesNotContain("VirtualKey.K", Source(Path.Combine("Services", "KeyboardShortcutManager.cs")));

        Assert.Contains("TryHandleSnippetKey(e)", ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_PreviewKeyDown("));
        var forwarded = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleForwardedKey(");
        Assert.Contains("case \"K\" when key.CtrlKey && !key.ShiftKey && !key.AltKey:", forwarded);
        Assert.Contains("ShowSnippetPickerAsync()", forwarded);
        Assert.Contains("isSnippetPicker ? 'K'", Renderer);
    }

    [Fact]
    public void Snippets_UseLibraryService_ForSearchInsertSaveAndDelete()
    {
        var snippets = Source("MainWindow.Snippets.cs");

        Assert.Contains("_snippetLibrary.Search(SnippetSearchBox.Text)", snippets);
        Assert.Contains("SnippetPickerLogic.FilterByCategory(", snippets);
        Assert.Contains("SnippetLibraryService.FormatForInsertion(snippet, isMarkdown)", ExtractBody(snippets, "private void InsertSnippetIntoEditor("));
        Assert.Contains("CodeEditor.SelectedText = text;", ExtractBody(snippets, "private void InsertSnippetIntoEditor("));
        Assert.Contains("_snippetLibrary.SaveCustomSnippet(", ExtractBody(snippets, "private void SaveSnippetDialog_PrimaryButtonClick("));
        Assert.Contains("_snippetLibrary.DeleteCustomSnippet(item.Snippet.Id)", snippets);
        Assert.Contains("CodeEditor.SelectedText", ExtractBody(snippets, "private string GetSnippetSourceText("));
        Assert.Contains("BatchExportService.ExtractMermaidBlocks(", ExtractBody(snippets, "private string GetSnippetSourceText("));
    }

    // ---------- 4. Git badges and Compare ----------

    [Fact]
    public void WorkspaceTree_ShowsThemedGitBadge()
    {
        var items = Source(Path.Combine("ViewModels", "WorkspaceItems.cs"));
        Assert.Contains("public sealed class WorkspaceTreeItem : INotifyPropertyChanged", items);
        Assert.Contains("public bool HasGitStatus", items);
        Assert.Contains("public string GitBadgeText", items);
        Assert.Contains("public string GitStatusToolTip", items);
        Assert.Contains("public bool ApplyGitStatus(GitWorkspaceStatus status)", items);

        var tree = ExtractElement(Xaml, "<TreeView x:Name=\"WorkspaceTreeView\"", "TreeView");
        Assert.Contains("Visibility=\"{x:Bind HasGitStatus, Mode=OneWay}\"", tree);
        Assert.Contains("Text=\"{x:Bind GitBadgeText, Mode=OneWay}\"", tree);
        Assert.Contains("ToolTipService.ToolTip=\"{x:Bind GitStatusToolTip, Mode=OneWay}\"", tree);
        foreach (var brush in new[] { "SystemFillColorCautionBrush", "SystemFillColorSuccessBrush", "SystemFillColorCriticalBrush", "AccentTextFillColorPrimaryBrush" })
        {
            Assert.Contains($"Foreground=\"{{ThemeResource {brush}}}\"", tree);
        }
    }

    [Fact]
    public void GitStatus_RefreshesInBackground_OnOpenRefreshAndSave()
    {
        var git = Source("MainWindow.GitDiff.cs");
        var refresh = ExtractBody(git, "private async Task RefreshGitStatusAsync(");
        Assert.Contains("Task.Run(() => _gitWorkspaceStatusService.GetWorkspaceStatusAsync(root, cts.Token), cts.Token)", refresh);
        Assert.Contains("ApplyGitStatusToTree();", refresh);

        Assert.Contains("RefreshGitStatusSoon(immediate: true);", ExtractBody(Source("MainWindow.Workspace.cs"), "private async Task RefreshWorkspaceAsync("));
        Assert.Contains("CancelGitStatusRefresh();", ExtractBody(Source("MainWindow.Workspace.cs"), "private void CloseWorkspaceFolder("));
        Assert.Contains("RefreshGitStatusSoon(immediate: false);", ExtractBody(Source("MainWindow.FileOps.cs"), "private async Task<bool> WriteTabToFileAsync("));
    }

    [Fact]
    public void CompareWithHead_InContextMenuAndFileMenu_UsesDiffService()
    {
        var xaml = Xaml;
        var tree = ExtractElement(xaml, "<TreeView x:Name=\"WorkspaceTreeView\"", "TreeView");
        Assert.Contains("ContextRequested=\"WorkspaceTreeView_ContextRequested\"", tree);
        Assert.Contains("x:Name=\"WorkspaceCompareMenuItem\" Text=\"Compare with HEAD / Saved File…\"", tree);
        Assert.Contains("x:Name=\"CompareWithHeadMenuItem\" Text=\"Compare with HEAD / Saved File…\" Click=\"CompareWithHead_Click\"", xaml);

        var git = Source("MainWindow.GitDiff.cs");
        var compare = ExtractBody(git, "private async Task CompareFileWithBaselineAsync(");
        Assert.Contains("await _gitWorkspaceStatusService.GetHeadFileContentAsync(filePath)", compare);
        Assert.Contains("\"Saved file\"", compare);
        Assert.Contains("MarkdownDiffService.ComputeDiff(baseline, current ?? string.Empty, baselineLabel, currentLabel)", compare);
        Assert.Contains("DiffRowItem.BuildRows(_currentDiff,", git);
        Assert.Contains("MarkdownDiffService.FormatUnifiedDiff(diff)", git);

        var dialog = ExtractElement(xaml, "<ContentDialog x:Name=\"GitDiffDialog\"", "ContentDialog");
        Assert.Contains("x:Name=\"GitDiffAddedText\"", dialog);
        Assert.Contains("x:Name=\"GitDiffRemovedText\"", dialog);
        Assert.Contains("x:DataType=\"viewmodels:DiffRowItem\"", dialog);
        Assert.Contains("{ThemeResource SystemFillColorSuccessBackgroundBrush}", dialog);
        Assert.Contains("{ThemeResource SystemFillColorCriticalBackgroundBrush}", dialog);
    }

    // ---------- 5. Batch export and --export ----------

    [Fact]
    public void FileMenu_BatchExportWorkspace_DialogWithFormatsAndDiagramsOnly()
    {
        var xaml = Xaml;
        Assert.Contains("x:Name=\"BatchExportMenuItem\" Text=\"Batch Export Workspace…\" Click=\"BatchExport_Click\"", xaml);

        var dialog = ExtractElement(xaml, "<ContentDialog x:Name=\"BatchExportDialog\"", "ContentDialog");
        Assert.Contains("x:Name=\"BatchExportSourceBox\"", dialog);
        Assert.Contains("x:Name=\"BatchExportOutputBox\"", dialog);
        Assert.Contains("Click=\"BatchExportBrowseSource_Click\"", dialog);
        Assert.Contains("Click=\"BatchExportBrowseOutput_Click\"", dialog);
        foreach (var format in new[] { "HTML", "SVG", "PNG", "PDF" })
        {
            Assert.Contains($"<x:String>{format}</x:String>", dialog);
        }
        Assert.Contains("x:Name=\"BatchExportDiagramsOnlyCheckBox\"", dialog);
        Assert.Contains("Export Mermaid diagrams only", dialog);
        Assert.Contains("<ProgressBar x:Name=\"BatchExportProgressBar\"", dialog);
        Assert.Contains("<InfoBar x:Name=\"BatchExportSummaryInfoBar\"", dialog);
    }

    [Fact]
    public void BatchExport_ReusesExportPipeline()
    {
        var batch = Source("MainWindow.BatchExport.cs");

        var run = ExtractBody(batch, "private async Task RunBatchExportAsync(");
        Assert.Contains("BatchExportHost.LoadMermaidScript(mermaidScriptPath)", run);
        Assert.Contains("OffscreenWebView2Renderer.CreateAsync(", run);
        Assert.Contains("new BatchExportService(exporter)", run);
        Assert.Contains("service.ExportAsync(request, progress, cts.Token)", run);

        var renderers = ExtractBody(batch, "private BatchExportRenderers CreateBatchExportRenderers(");
        Assert.Contains("RenderBatchSvgWithPreviewAsync(code, ct)", renderers);
        Assert.Contains("_diagramExportService.RasterizeSvgToPngAsync(", renderers);
        Assert.Contains("pdfRenderer.PrintHtmlToPdfAsync(html, outputPath, sourceFolder, ct)", renderers);
        Assert.Contains("window.renderMermaidForExport(", ExtractBody(batch, "private async Task<string> RenderBatchSvgWithPreviewAsync("));
        Assert.Contains("new FolderPicker", ExtractBody(batch, "private async Task<string?> PickBatchFolderAsync("));

        // Batch / --export PDF use File > Export > PDF's page setup
        var pdfSettings = ExtractBody(Source(Path.Combine("Services", "Export", "OffscreenWebView2Renderer.cs")), "public static CoreWebView2PrintSettings CreatePdfPrintSettings(");
        Assert.Contains("DocumentExportService.GetPdfPageSizeForCurrentRegion()", pdfSettings);
        Assert.Contains("ShouldPrintBackgrounds = true", pdfSettings);
        Assert.Contains("ShouldPrintHeaderAndFooter = false", pdfSettings);
        Assert.Contains("const double marginInches = 16 / 25.4;", pdfSettings);
        Assert.Contains("\"mermaid.min.js\"", Source(Path.Combine("Services", "Export", "BatchExportHost.cs")));
    }

    [Fact]
    public void App_InterceptsExportMode_BeforeAnyWindowOrSingleInstance()
    {
        var launched = ExtractBody(Source("App.xaml.cs"), "protected override void OnLaunched(");
        var cli = launched.IndexOf("TryRunCliExport()", StringComparison.Ordinal);
        var startup = launched.IndexOf("GetStartupArguments()", StringComparison.Ordinal);
        var singleInstance = launched.IndexOf("new SingleInstanceService(", StringComparison.Ordinal);
        var window = launched.IndexOf("new MainWindow(", StringComparison.Ordinal);
        Assert.True(cli >= 0 && cli < startup && cli < singleInstance && cli < window,
            "--export must be handled before the single-instance check and before any window is created");

        // Normal launches still parse files the same way
        Assert.Contains("CommandLineFileArguments.Parse(", ExtractBody(Source("App.xaml.cs"), "private CommandLineParseResult GetStartupArguments("));
    }

    [Fact]
    public void CliExport_AttachesConsole_ReportsAndSetsExitCode()
    {
        var cli = Source("App.CliExport.cs");

        Assert.Contains("[DllImport(\"kernel32.dll\", SetLastError = true)]", cli);
        Assert.Contains("AttachConsole(AttachParentProcess);", cli);

        var tryRun = ExtractBody(cli, "private bool TryRunCliExport(");
        Assert.Contains("CliExportOptionsParser.Parse(args, Environment.CurrentDirectory, skipFirstArgument: true)", tryRun);
        Assert.Contains("if (!parsed.IsExportMode) return false;", tryRun);
        Assert.Contains("Console.Error.WriteLine(parsed.ErrorMessage);", tryRun);
        Assert.Contains("ExitCli(parsed.ExitCode);", tryRun);

        var run = ExtractBody(cli, "private async Task RunCliExportAsync(");
        Assert.Contains("new BatchExportService(exporter).ExportAsync(request, progress)", run);
        Assert.Contains("CliExportOptionsParser.FormatSummary(summary)", run);
        Assert.Contains("CliExportOptionsParser.GetExitCode(summary)", run);
        Assert.Contains("BatchExportHost.LoadMermaidScript(mermaidScriptPath)", run);
        Assert.DoesNotContain("Activate()", run);
        Assert.DoesNotContain("new MainWindow(", cli);

        var exit = ExtractBody(cli, "private void ExitCli(");
        Assert.Contains("Environment.ExitCode = exitCode;", exit);
        Assert.Contains("Exit();", exit);
    }

    // ---------- Visual rules ----------

    [Fact]
    public void NewXaml_UsesThemeResources_NoHardcodedColours()
    {
        var xaml = Xaml;
        var hex = new Regex(@"=""#[0-9A-Fa-f]{3,8}""");
        var named = new Regex(@"(Background|Foreground|BorderBrush|Fill)=""(White|Black|Gray|LightGray|DarkGray|Red|Green)""");

        foreach (var (start, tag) in new[]
                 {
                     ("<ContentDialog x:Name=\"SnippetPickerDialog\"", "ContentDialog"),
                     ("<ContentDialog x:Name=\"SaveSnippetDialog\"", "ContentDialog"),
                     ("<ContentDialog x:Name=\"GitDiffDialog\"", "ContentDialog"),
                     ("<ContentDialog x:Name=\"BatchExportDialog\"", "ContentDialog"),
                     ("<TreeView x:Name=\"WorkspaceTreeView\"", "TreeView")
                 })
        {
            var element = ExtractElement(xaml, start, tag);
            Assert.DoesNotMatch(hex, element);
            Assert.DoesNotMatch(named, element);
            Assert.Contains("{ThemeResource", element);
        }

        foreach (var name in new[] { "SyncScrollMenuItem", "InsertSnippetMenuItem", "SaveSelectionAsSnippetMenuItem", "CompareWithHeadMenuItem", "BatchExportMenuItem", "ExpandDiagramLightboxMenuItem" })
        {
            var start = xaml.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
            Assert.True(start >= 0, name);
            var end = xaml.IndexOf('>', start);
            Assert.DoesNotMatch(hex, xaml.Substring(start, end - start));
        }
    }

    [Fact]
    public void Toolbar_StaysUncluttered()
    {
        var toolbar = ExtractElement(Xaml, "<StackPanel x:Name=\"ToolbarPanel\"", "StackPanel");

        Assert.DoesNotContain("SyncScroll", toolbar);
        Assert.DoesNotContain("InsertSnippet_Click", toolbar);
        Assert.DoesNotContain("SaveSelectionAsSnippet_Click", toolbar);
        Assert.DoesNotContain("CompareWithHead_Click", toolbar);
        Assert.DoesNotContain("BatchExport_Click", toolbar);
        Assert.DoesNotContain("ExpandDiagramLightbox_Click", toolbar);
    }

    [Fact]
    public void NewDialogs_FollowTheAppTheme()
    {
        var applyTheme = ExtractBody(Source("MainWindow.Theme.cs"), "private void ApplyTheme(");
        foreach (var dialog in new[] { "SnippetPickerDialog", "SaveSnippetDialog", "GitDiffDialog", "BatchExportDialog" })
        {
            Assert.Contains(dialog, applyTheme);
        }
        Assert.Contains("PrepareDialog(SnippetPickerDialog)", Source("MainWindow.Snippets.cs"));
        Assert.Contains("PrepareDialog(GitDiffDialog)", Source("MainWindow.GitDiff.cs"));
        Assert.Contains("PrepareDialog(BatchExportDialog)", Source("MainWindow.BatchExport.cs"));
    }

    // ---------- Docs ----------

    [Fact]
    public void Readme_And_UserGuide_DescribeTheNewFeatures()
    {
        var readme = File.ReadAllText(FindRepoFile(string.Empty, "readme.md"));
        var guide = File.ReadAllText(FindRepoFile("docs", "USER_GUIDE.md"));

        foreach (var doc in new[] { readme, guide })
        {
            Assert.Contains("1.4.0", doc);
            Assert.Contains("lightbox", doc, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Sync Scroll", doc);
            Assert.Contains("Ctrl+K", doc);
            Assert.Contains("Save Selection as Snippet", doc);
            Assert.Contains("Compare with HEAD / Saved File", doc);
            Assert.Contains("Batch Export Workspace", doc);
            Assert.Contains("--export", doc);
            Assert.Contains("--format", doc);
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

        var tokens = new Regex($@"<{tagName}[\s>/]|</{tagName}>|/>");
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
                return xaml.Substring(start, token.Index + token.Length - start);
            }
        }

        return xaml.Substring(start);
    }
}
