using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source, XAML and the preview page
/// to check that the five v1.3.0 features are wired end to end: diagram Copy PNG / SVG, the
/// folder workspace with Quick Open and Search in Workspace, click-to-jump Mermaid errors, Focus
/// Mode (F11), and the GitHub update check, with theme tokens only and an uncluttered toolbar.
/// </summary>
public class V130WiringTests
{
    private static string Source(string file) => File.ReadAllText(FindRepoFile("MermaidDiagramApp", file));

    private static string Xaml => Source("MainWindow.xaml");

    private static string Renderer => Source(Path.Combine("Assets", "UnifiedRenderer.html"));

    // ---------- 1. Copy diagram to clipboard ----------

    [Fact]
    public void Renderer_DiagramToolbar_HasCopyPngAndCopySvg()
    {
        var html = Renderer;

        Assert.Contains("['copyPng',", html);
        Assert.Contains("['copySvg',", html);
        Assert.Contains("'Copy PNG (2x)'", html);
        Assert.Contains("'Copy SVG'", html);
        Assert.Contains("action: 'copyPng'", html);
        Assert.Contains("action: 'copySvg'", html);
        Assert.Contains("window.copyDiagram = function", html);
        // Both themes style the toolbar
        Assert.Contains("body.light-theme .diagram-hover-toolbar", html);
    }

    [Fact]
    public void Host_RoutesCopyActions_ThroughDiagramClipboardHelper()
    {
        var action = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleDiagramAction(");
        Assert.Contains("\"copyPng\"", action);
        Assert.Contains("\"copySvg\"", action);
        Assert.Contains("CopyDiagramToClipboardAsync(svgContent, DiagramClipboardFormat.Png)", action);
        Assert.Contains("CopyDiagramToClipboardAsync(svgContent, DiagramClipboardFormat.Svg)", action);

        var clipboard = Source("MainWindow.Clipboard.cs");
        Assert.Contains("new DiagramClipboardHelper(", clipboard);
        Assert.Contains("_diagramExportService.RasterizeSvgToPngAsync(svg, scale, background)", clipboard);
        Assert.Contains("window.copyDiagram", clipboard);

        Assert.Contains("Task<bool> CopyTextToClipboardAsync(string text);", Source(Path.Combine("Services", "IClipboardService.cs")));
        Assert.Contains("dataPackage.SetText(text);", Source(Path.Combine("Services", "ClipboardService.cs")));
    }

    [Fact]
    public void EditMenu_HasCopyDiagramCommands()
    {
        var xaml = Xaml;

        Assert.Contains("x:Name=\"CopyDiagramPngMenuItem\" Text=\"Copy Diagram as PNG (2x)\"", xaml);
        Assert.Contains("x:Name=\"CopyDiagramSvgMenuItem\" Text=\"Copy Diagram as SVG\"", xaml);
        Assert.Contains("Click=\"CopyDiagramPng_Click\"", xaml);
        Assert.Contains("Click=\"CopyDiagramSvg_Click\"", xaml);
        Assert.Contains("UpdateDiagramCopyCommands(", ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleRenderComplete("));
    }

    // ---------- 2. Workspace, Quick Open, Search ----------

    [Fact]
    public void FileMenu_OpenAndCloseFolder_UseFolderPickerWithWindowHandle()
    {
        var xaml = Xaml;
        Assert.Contains("Text=\"Open Folder…\" Click=\"OpenFolder_Click\"", xaml);
        Assert.Contains("x:Name=\"CloseFolderMenuItem\"", xaml);
        Assert.Contains("Click=\"CloseFolder_Click\"", xaml);

        var open = ExtractBody(Source("MainWindow.Workspace.cs"), "private async void OpenFolder_Click(");
        Assert.Contains("new FolderPicker", open);
        Assert.Contains("WinRT_InterOp.InitializeWithWindow(picker, this);", open);
        Assert.Contains("PickSingleFolderAsync()", open);
    }

    [Fact]
    public void Workspace_IsRestoredAtStartup_AndPersisted()
    {
        var workspace = Source("MainWindow.Workspace.cs");
        Assert.Contains("_workspaceSettings.LoadLastFolder()", ExtractBody(workspace, "private void InitializeWorkspace("));
        Assert.Contains("_workspaceSettings.SaveLastFolder(_workspaceRoot);", workspace);
        Assert.Contains("_workspaceSettings.SaveLastFolder(null);", workspace);
        Assert.Contains("WorkspaceIndexService.IndexFiles(", workspace);
        Assert.Contains("WorkspaceIndexService.BuildTree(", workspace);

        var ctor = ExtractBody(Source("MainWindow.xaml.cs"), "public MainWindow(");
        var outline = ctor.IndexOf("InitializeOutline();", StringComparison.Ordinal);
        var workspaceInit = ctor.IndexOf("InitializeWorkspace();", StringComparison.Ordinal);
        var restore = ctor.IndexOf("RestoreViewLayout();", StringComparison.Ordinal);
        Assert.True(outline >= 0 && workspaceInit > outline && restore > workspaceInit,
            "The workspace sidebar is set up after the outline and before the saved layout is applied");
        Assert.Contains("InitializeQuickOpen();", ctor);
    }

    [Fact]
    public void Sidebar_SharesFilesAndOutline_WithCompactSwitcher()
    {
        var xaml = Xaml;

        Assert.Contains("x:Name=\"SidebarFilesTab\"", xaml);
        Assert.Contains("x:Name=\"SidebarOutlineTab\"", xaml);
        Assert.Contains("x:Name=\"WorkspaceFilesView\"", xaml);
        Assert.Contains("x:Name=\"OutlineView\"", xaml);
        Assert.Contains("<TreeView x:Name=\"WorkspaceTreeView\"", xaml);
        Assert.Contains("ItemInvoked=\"WorkspaceTreeView_ItemInvoked\"", xaml);
        Assert.Contains("x:DataType=\"viewmodels:WorkspaceTreeItem\"", xaml);

        // Both views live inside the one sidebar border
        var sidebar = ExtractElement(xaml, "<Border x:Name=\"OutlinePanel\"", "Border");
        Assert.Contains("WorkspaceTreeView", sidebar);
        Assert.Contains("OutlineListView", sidebar);
    }

    [Fact]
    public void QuickOpen_AndWorkspaceSearch_AreWired()
    {
        var xaml = Xaml;
        Assert.Contains("x:Name=\"CommandOverlay\"", xaml);
        Assert.Contains("x:Name=\"QuickOpenTextBox\"", xaml);
        Assert.Contains("PreviewKeyDown=\"QuickOpenTextBox_PreviewKeyDown\"", xaml);
        Assert.Contains("x:Name=\"WorkspaceSearchTextBox\"", xaml);
        Assert.Contains("x:Name=\"WorkspaceSearchMatchCaseToggle\"", xaml);
        Assert.Contains("KeyboardAcceleratorTextOverride=\"Ctrl+P\"", xaml);
        Assert.Contains("KeyboardAcceleratorTextOverride=\"Ctrl+Shift+F\"", xaml);

        var quickOpen = Source("MainWindow.QuickOpen.cs");
        Assert.Contains("WorkspaceIndexService.RankQuickOpen(", quickOpen);
        Assert.Contains("WorkspaceIndexService.Search(", quickOpen);
        var keys = ExtractBody(quickOpen, "private void QuickOpenTextBox_PreviewKeyDown(");
        Assert.Contains("VirtualKey.Down", keys);
        Assert.Contains("VirtualKey.Up", keys);
        Assert.Contains("VirtualKey.Enter", keys);
        Assert.Contains("VirtualKey.Escape", keys);

        // Search results open the file at the 1-based line
        Assert.Contains("OpenWorkspaceFileAsync(item.Result.FullPath, item.Result.LineNumber)", quickOpen);
        Assert.Contains("JumpToEditorLine(lineNumber.Value)", Source("MainWindow.Workspace.cs"));
    }

    [Fact]
    public void Shortcuts_CtrlP_CtrlShiftF_WorkFromEditorAndPreview()
    {
        Assert.Contains("TryHandleWorkspaceKey(e)", ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_PreviewKeyDown("));

        var forwarded = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleForwardedKey(");
        Assert.Contains("ShowQuickOpen", forwarded);
        Assert.Contains("ShowWorkspaceSearch", forwarded);

        var html = Renderer;
        Assert.Contains("isQuickOpen ? 'P'", html);
        Assert.Contains("isWorkspaceSearch ? 'F'", html);
    }

    // ---------- 3. Click-to-jump diagnostics ----------

    [Fact]
    public void Renderer_ErrorBanner_PostsDiagnostics()
    {
        var html = Renderer;

        Assert.Contains("diagram-error-banner", html);
        Assert.Contains("Click to jump to editor", html);
        Assert.Contains("type: 'jumpToLine'", html);
        Assert.Contains("type: 'diagramError'", html);
        Assert.Contains("function parseMermaidErrorLocation(", html);
        // Standalone .mmd: diagram 0 starting at document line 1; embedded: fence line + 1
        Assert.Contains("describeDiagramError(error, content, 0, 0, 1)", html);
        Assert.Contains("job.line > 0 ? job.line + 1 : 0", html);
    }

    [Fact]
    public void Host_HandlesDiagnosticMessages_AndJumpsToEditor()
    {
        var parser = Source(Path.Combine("Services", "WebMessageParser.cs"));
        Assert.Contains("public const string DiagramError = \"diagramError\";", parser);
        Assert.Contains("public const string JumpToLine = \"jumpToLine\";", parser);

        var handler = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleWebMessage(");
        Assert.Contains("case WebMessageTypes.DiagramError:", handler);
        Assert.Contains("case WebMessageTypes.JumpToLine:", handler);

        var diagnostics = Source("MainWindow.Diagnostics.cs");
        Assert.Contains("MermaidErrorDiagnosticParser.Diagnose(", diagnostics);

        var ensure = ExtractBody(diagnostics, "private void EnsureEditorVisible(");
        Assert.Contains("if (_panelLayout.Mode == PanelLayoutMode.PreviewOnly)", ensure);
        Assert.Contains("SetPanelLayoutMode(PanelLayoutMode.Split);", ensure);
        Assert.Contains("ExitFocusMode();", ensure);

        var reveal = ExtractBody(diagnostics, "private void RevealAndHighlightEditorLine(");
        Assert.Contains("CodeEditor.GoToLine(lineIndex);", reveal);
        Assert.Contains("CodeEditor.SelectLine(lineIndex);", reveal);
        Assert.Contains("CodeEditor.ScrollLineToCenter(lineIndex);", reveal);
        Assert.Contains("CodeEditor.Focus(FocusState.Programmatic);", reveal);
    }

    [Fact]
    public void StatusBar_HasClickableDiagnosticIndicator()
    {
        var xaml = Xaml;

        Assert.Contains("x:Name=\"DiagnosticIndicatorButton\"", xaml);
        Assert.Contains("Click=\"DiagnosticIndicator_Click\"", xaml);
        Assert.Contains("JumpToDiagnostic(_activeDiagnostic)", Source("MainWindow.Diagnostics.cs"));
    }

    // ---------- 4. Focus / Presentation Mode ----------

    [Fact]
    public void F11_TogglesFocusMode_FromWindowAndPreview()
    {
        var xaml = Xaml;
        Assert.Contains("x:Name=\"FocusModeMenuItem\"", xaml);
        Assert.Contains("Click=\"FocusMode_Click\"", xaml);
        // F11 is handled in PreviewKeyDown only: an accelerator too would toggle twice
        Assert.DoesNotMatch(new Regex(@"<KeyboardAccelerator\s+Key=""F11""\s*/>"), xaml);
        Assert.DoesNotMatch(new Regex(@"<KeyboardAccelerator\s+Key=""F5""\s*/>"), xaml);

        Assert.Contains("TryHandleFocusModeKey(e)", ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_PreviewKeyDown("));

        var forwarded = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleForwardedKey(");
        Assert.Contains("case \"F11\" when noModifiers:", forwarded);
        Assert.Contains("ToggleFocusMode", forwarded);
        Assert.Contains("'F11'", Renderer);
    }

    [Fact]
    public void FocusMode_UsesControllerAndFullScreenPresenter()
    {
        var focus = Source("MainWindow.FocusMode.cs");

        Assert.Contains("_focusMode.Enter(CaptureFocusModeLayout(appWindow))", focus);
        Assert.Contains("var prior = _focusMode.Exit();", focus);
        Assert.Contains("FocusModeController.GetRestorePresenter(prior)", focus);
        Assert.Contains("appWindow.SetPresenter(", focus);
        Assert.Contains("_focusMode.ShouldExitOnEscape(IsModalUiOpen(), IsFindBarOpen)", focus);

        // Hides menu bar, toolbar, tab bar and status bar; the sidebar follows _isPresentationMode
        var chrome = ExtractBody(focus, "private void ApplyFocusModeChrome(");
        Assert.Contains("MainMenuBar.Visibility", chrome);
        Assert.Contains("ToolbarPanel.Visibility", chrome);
        Assert.Contains("TabBarGrid.Visibility", chrome);
        Assert.Contains("StatusBar.Visibility", chrome);
        Assert.Contains("var chromeVisible = !_isFullScreen && !_isPresentationMode;", Source("MainWindow.Outline.cs"));
    }

    [Fact]
    public void FocusMode_NeverWritesTheSavedLayout()
    {
        var focus = Source("MainWindow.FocusMode.cs");

        Assert.DoesNotContain("SaveViewLayout(", focus);
        Assert.DoesNotContain("SetPanelLayoutMode(", focus);
        // The panel layout is guarded while presentation mode owns the columns
        Assert.Contains("if (_isFullScreen || _isPresentationMode)", ExtractBody(Source("MainWindow.PanelLayout.cs"), "private void SetPanelLayoutMode("));
        Assert.Contains("!_isPresentationMode", ExtractBody(Source("MainWindow.ViewLayout.cs"), "private void SaveViewLayout("));
    }

    [Fact]
    public void Escape_ExitsFocusMode_FromWindowAndPreview()
    {
        Assert.Contains("TryExitFocusModeOnEscape()", ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_KeyDown("));
        Assert.Contains("TryExitFocusModeOnEscape()", ExtractBody(Source("MainWindow.WebView.cs"), "private void ExitFullScreenOrPresentation("));
    }

    [Fact]
    public void Closing_LeavesFocusMode_BeforeSavingWindowState()
    {
        var closed = ExtractBody(Source("MainWindow.xaml.cs"), "private void MainWindow_Closed(");

        var exit = closed.IndexOf("ExitFocusModeBeforeClose();", StringComparison.Ordinal);
        var save = closed.IndexOf("WindowStateManager.SaveWindowState(", StringComparison.Ordinal);
        Assert.True(exit >= 0 && exit < save, "The full-screen window must not be saved as the normal window size");
    }

    // ---------- 5. App update check ----------

    [Fact]
    public void HelpMenu_CheckForAppUpdates_AndInfoBar()
    {
        var xaml = Xaml;

        Assert.Contains("x:Name=\"CheckAppUpdatesMenuItem\" Text=\"Check for App Updates…\" Click=\"CheckAppUpdates_Click\"", xaml);
        Assert.Contains("<InfoBar x:Name=\"AppUpdateInfoBar\"", xaml);
        Assert.Contains("x:Name=\"AppUpdateDownloadButton\"", xaml);
        Assert.Contains("Content=\"Skip this version\"", xaml);
        Assert.Contains("IsClosable=\"True\"", ExtractElement(xaml, "<InfoBar x:Name=\"AppUpdateInfoBar\"", "InfoBar"));
    }

    [Fact]
    public void AppUpdates_ManualAlwaysChecks_StartupIsThrottled()
    {
        var updates = Source("MainWindow.AppUpdate.cs");

        Assert.Contains("CheckForUpdatesAsync(isManual: true)", ExtractBody(updates, "private async void CheckAppUpdates_Click("));
        Assert.Contains("CheckForUpdatesAsync(isManual: false)", ExtractBody(updates, "private async Task CheckForAppUpdatesOnStartupAsync("));
        Assert.Contains("Windows.System.Launcher.LaunchUriAsync(uri)", updates);
        Assert.Contains("AppUpdates.SkipVersion(", updates);
        Assert.Contains("_ = CheckForAppUpdatesOnStartupAsync();", ExtractBody(Source("MainWindow.xaml.cs"), "public MainWindow("));
    }

    // ---------- Visual rules ----------

    [Fact]
    public void NewChrome_UsesThemeTokens_NotHardcodedColours()
    {
        var xaml = Xaml;

        Assert.DoesNotMatch(new Regex(@"(Background|Foreground|Fill|BorderBrush|Color)=""#[0-9A-Fa-f]{3,8}"""), xaml);
        Assert.DoesNotMatch(new Regex(@"(Background|Foreground|BorderBrush)=""(White|Black|Gray|LightGray|DarkGray)"""), xaml);
        Assert.DoesNotMatch(new Regex(@"<Setter Property=""(Background|Foreground|BorderBrush)"" Value=""#"), xaml);

        foreach (var element in new[] { "<Grid x:Name=\"CommandOverlay\"", "<Border x:Name=\"FocusModeHint\"", "<Border x:Name=\"OutlinePanel\"" })
        {
            var tag = element.Substring(1, element.IndexOf(' ') - 1);
            Assert.Contains("{ThemeResource", ExtractElement(xaml, element, tag));
        }
    }

    [Fact]
    public void Toolbar_StaysUncluttered()
    {
        var toolbar = ExtractElement(Xaml, "<StackPanel x:Name=\"ToolbarPanel\"", "StackPanel");

        Assert.DoesNotContain("OpenFolder_Click", toolbar);
        Assert.DoesNotContain("FocusMode_Click", toolbar);
        Assert.DoesNotContain("CheckAppUpdates_Click", toolbar);
        Assert.DoesNotContain("QuickOpen_Click", toolbar);
        Assert.DoesNotContain("SearchInWorkspace_Click", toolbar);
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
                // Only a self-closing tag of the element being tracked ends it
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
