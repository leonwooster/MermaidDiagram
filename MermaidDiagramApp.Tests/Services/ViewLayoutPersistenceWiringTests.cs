using System.Text.RegularExpressions;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these tests read its source to check that the
/// Outline / panel layout toggles are restored at startup (before any file is opened) and saved
/// on every change and on close, and that the installer never ships a Data folder over the
/// user's settings.
/// </summary>
public class ViewLayoutPersistenceWiringTests
{
    [Fact]
    public void Constructor_RestoresViewLayout_AfterOutlineInit_BeforeFilesLoad()
    {
        var source = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"));
        var ctor = ExtractBody(source, "public MainWindow(");

        var outlineInit = ctor.IndexOf("InitializeOutline();", StringComparison.Ordinal);
        var restore = ctor.IndexOf("RestoreViewLayout();", StringComparison.Ordinal);
        Assert.True(outlineInit >= 0, "InitializeOutline() not found in constructor");
        Assert.True(restore > outlineInit, "RestoreViewLayout() must run in the constructor after InitializeOutline()");

        // Builder visibility resets the editor/preview columns; restore must come after it
        var builderReset = ctor.IndexOf("UpdateBuilderVisibility();", StringComparison.Ordinal);
        Assert.True(builderReset >= 0 && builderReset < restore);

        // Command-line / Explorer files are only opened after Loaded, i.e. after the constructor
        var loaded = ExtractBody(source, "private async void MainWindow_Loaded(");
        Assert.DoesNotContain("RestoreViewLayout", loaded);
    }

    [Fact]
    public void Closed_SavesViewLayoutBeforeCleanup()
    {
        var source = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"));
        var closed = ExtractBody(source, "private void MainWindow_Closed(");

        var save = closed.IndexOf("SaveViewLayout(captureSplitWidths: true)", StringComparison.Ordinal);
        var cleanup = closed.IndexOf("CleanupOnClose()", StringComparison.Ordinal);
        Assert.True(save >= 0, "MainWindow_Closed must save the view layout");
        Assert.True(save < cleanup, "View layout must be saved before the window is torn down");
    }

    [Fact]
    public void OutlineToggle_SingleChokePointSaves()
    {
        var source = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.Outline.cs"));

        Assert.Contains("SaveViewLayout();", ExtractBody(source, "private void SetOutlineOpen("));

        // Toolbar button, View menu, close button and Ctrl+Shift+O all go through SetOutlineOpen
        Assert.Contains("OutlineToggleButton_Click(object sender, RoutedEventArgs e) => ToggleOutline();", source);
        Assert.Contains("OutlineMenuItem_Click(object sender, RoutedEventArgs e) => ToggleOutline();", source);
        Assert.Contains("private void ToggleOutline() => SetOutlineOpen(!_isOutlineOpen);", source);
        Assert.Contains("SetOutlineOpen(false);", ExtractBody(source, "private void CloseOutline_Click("));
        Assert.DoesNotMatch(new Regex(@"(?<!_)\b_isOutlineOpen\s*=(?!=)"),
            source.Replace("_isOutlineOpen = open;", string.Empty));
    }

    [Fact]
    public void PanelLayoutToggle_SingleChokePointSaves()
    {
        var source = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.PanelLayout.cs"));
        var setMode = ExtractBody(source, "private void SetPanelLayoutMode(");

        Assert.Contains("SaveViewLayout();", setMode);
        Assert.True(setMode.IndexOf("ApplyPanelLayout();", StringComparison.Ordinal)
                    < setMode.IndexOf("SaveViewLayout();", StringComparison.Ordinal));

        // Toolbar button, View menu radio items, the cycle menu item and F8 all go through SetPanelLayoutMode
        Assert.Contains("SetPanelLayoutMode(_panelLayout.NextMode);", ExtractBody(source, "private void CyclePanelLayout("));
        Assert.Contains("CyclePanelLayout();", ExtractBody(source, "private void PanelLayoutButton_Click("));
        Assert.Contains("CyclePanelLayout();", ExtractBody(source, "private void CyclePanelLayout_Click("));
        Assert.Contains("SetPanelLayoutMode(mode);", ExtractBody(source, "private void PanelLayoutMenuItem_Click("));
    }

    [Fact]
    public void WebViewShortcuts_UseTheSavingToggles()
    {
        var source = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.WebView.cs"));

        Assert.Contains("DispatcherQueue.TryEnqueue(CyclePanelLayout);", source);
        Assert.Contains("DispatcherQueue.TryEnqueue(ToggleOutline);", source);
    }

    [Fact]
    public void Restore_AppliesBothToggleVisualsAndLayout()
    {
        var source = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.ViewLayout.cs"));
        var restore = ExtractBody(source, "private void RestoreViewLayout(");

        Assert.Contains("_viewLayoutSettings.Load()", restore);
        Assert.Contains("ViewLayoutSettingsService.ApplyTo(settings, _panelLayout);", restore);
        Assert.Contains("ApplyPanelLayout();", restore);          // columns, splitter, button + menu
        Assert.Contains("_isOutlineOpen = settings.IsOutlineOpen;", restore);
        Assert.Contains("UpdateOutlineVisibility();", restore);   // rail, toggle button + menu
        Assert.Contains("catch (Exception", restore);
    }

    [Fact]
    public void Installer_DoesNotPackageDataFolder()
    {
        var iss = File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss"));
        var filesLine = iss.Split('\n').Single(l => l.TrimStart().StartsWith("Source: \"{#SourceDir}", StringComparison.Ordinal));

        Assert.Matches(new Regex(@"Excludes:\s*""[^""]*\\Data\\\*"), filesLine);
    }

    [Fact]
    public void PortableBuildClean_KeepsDataFolder()
    {
        var script = File.ReadAllText(FindRepoFile("installer", "build-portable.ps1"));

        Assert.DoesNotContain("Remove-Item \"$OutputDir\\*\"", script);
        Assert.Contains("$_.Name -ne 'Data'", script);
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

    /// <summary>Body of the member whose declaration starts with <paramref name="signatureStart"/>.</summary>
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
}
