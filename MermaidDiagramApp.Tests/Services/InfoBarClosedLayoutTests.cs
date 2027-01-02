using System.Text.RegularExpressions;
using System.Xml.Linq;
using MermaidDiagramApp.Helpers;
using Microsoft.UI.Xaml;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0.2: a closed InfoBar (IsOpen="False") collapses its content but keeps its Margin (and any parent StackPanel
/// Spacing) in layout unless its Visibility is Collapsed. Five closed row-0 bars with Margin="12,12,12,0" left a 60px
/// blank band above the menu bar. The fix is InfoBarLayoutSync: Visibility follows IsOpen for every InfoBar, attached
/// from code right after InitializeComponent(). These tests parse every XAML file and fail if any InfoBar could reserve
/// space while closed: it must be synced, or be closed-safe (Collapsed, or no vertical margin outside a spaced StackPanel).
/// </summary>
public class InfoBarClosedLayoutTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal sealed record InfoBarInfo(string XamlFile, string? Name, string? IsOpen, string? Margin, string? Visibility, bool InSpacedStackPanel);

    // ---------- pure helpers ----------

    [Fact]
    public void VisibilityFor_OpenIsVisible_ClosedIsCollapsed()
    {
        Assert.Equal(Visibility.Visible, InfoBarLayoutSync.VisibilityFor(true));
        Assert.Equal(Visibility.Collapsed, InfoBarLayoutSync.VisibilityFor(false));
    }

    [Theory]
    [InlineData(null, 0, 0)]
    [InlineData("", 0, 0)]
    [InlineData("12", 12, 12)]
    [InlineData("12,6", 6, 6)]
    [InlineData("12,12,12,0", 12, 0)]
    [InlineData("12 0 12 8", 0, 8)]
    [InlineData("{StaticResource Gap}", -1, -1)]
    public void VerticalMargins_ParsesXamlThickness(string? margin, double top, double bottom)
    {
        Assert.Equal((top, bottom), VerticalMargins(margin));
    }

    [Fact]
    public void ClosedSafe_RejectsTheV201Row0Bar()
    {
        var v201 = new InfoBarInfo("MainWindow.xaml", "UpdateInfoBar", "False", "12,12,12,0", null, false);
        Assert.False(IsClosedSafe(v201));
        Assert.True(IsClosedSafe(v201 with { Visibility = "Collapsed" }));
        Assert.True(IsClosedSafe(v201 with { Margin = "12,0,12,0" }));
        Assert.False(IsClosedSafe(v201 with { Margin = "12,0,12,0", InSpacedStackPanel = true }));
        Assert.False(IsClosedSafe(v201 with { Margin = "{StaticResource Gap}" }));
    }

    // ---------- XAML scan ----------

    [Fact]
    public void Scan_FindsTheRow0AndAiPanelInfoBars()
    {
        var all = AllInfoBars().ToList();
        Assert.True(all.Count >= 29, $"Expected at least 29 InfoBars, found {all.Count}");
        foreach (var name in new[] { "UpdateInfoBar", "AppUpdateInfoBar", "PluginConsentInfoBar", "DrawioBridgeInfoBar", "DrawioStatusInfoBar", "LinterInfoBar", "StatusInfoBar" })
        {
            Assert.Contains(all, b => b.Name == name);
        }
    }

    [Fact]
    public void EveryInfoBar_IsNamedAndAttachedToInfoBarLayoutSync()
    {
        var problems = new List<string>();
        foreach (var bar in AllInfoBars())
        {
            if (bar.Name == null)
            {
                problems.Add($"{bar.XamlFile}: InfoBar without x:Name can't be attached to InfoBarLayoutSync");
                continue;
            }
            if (!AttachedNames(bar.XamlFile).Contains(bar.Name))
            {
                problems.Add($"{bar.XamlFile}: {bar.Name} is not passed to InfoBarLayoutSync.Attach(...)");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void NoClosedInfoBar_ReservesMarginSpace()
    {
        // The spec rule: a closed, non-Collapsed InfoBar with a top/bottom margin reserves space, unless synced.
        var problems = AllInfoBars()
            .Where(b => !IsClosedSafe(b) && (b.Name == null || !AttachedNames(b.XamlFile).Contains(b.Name)))
            .Select(b => $"{b.XamlFile}: {b.Name ?? "(unnamed)"} IsOpen={b.IsOpen} Margin={b.Margin} Visibility={b.Visibility ?? "Visible"}")
            .ToList();
        Assert.True(problems.Count == 0, "Closed InfoBars that reserve layout space:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void NoCodeBehind_SetsInfoBarVisibilityDirectly()
    {
        // A direct Visibility assignment would get out of step with IsOpen; set IsOpen instead.
        var problems = new List<string>();
        foreach (var group in AllInfoBars().Where(b => b.Name != null).GroupBy(b => b.XamlFile))
        {
            var code = CodeBehind(Path.Combine(AppFolder, group.Key));
            foreach (var bar in group)
            {
                if (Regex.IsMatch(code, @"\b" + Regex.Escape(bar.Name!) + @"\.Visibility\s*="))
                    problems.Add($"{group.Key}: {bar.Name}.Visibility is assigned in code");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    // ---------- the helper and its call sites ----------

    [Fact]
    public void Helper_AppliesInitialStateAndTracksIsOpen()
    {
        var source = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Helpers"), "InfoBarLayoutSync.cs"));
        var attach = source.Substring(source.IndexOf("public static void Attach(", StringComparison.Ordinal));
        var apply = attach.IndexOf("Apply(infoBar);", StringComparison.Ordinal);
        var register = attach.IndexOf("RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, OnIsOpenChanged)", StringComparison.Ordinal);
        Assert.True(apply >= 0 && register > apply, "Attach must apply the current state, then register the IsOpen callback");
        Assert.Contains("VisibilityFor(infoBar.IsOpen)", source);
        Assert.Contains("isOpen ? Visibility.Visible : Visibility.Collapsed", source);
    }

    [Fact]
    public void MainWindow_AttachesRightAfterInitializeComponent_BeforeWindowInitialized()
    {
        var ctor = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"));
        var init = ctor.IndexOf("this.InitializeComponent();", StringComparison.Ordinal);
        var sync = ctor.IndexOf("InitializeInfoBarLayoutSync();", StringComparison.Ordinal);
        var ready = ctor.IndexOf("_isWindowInitialized = true;", StringComparison.Ordinal);
        Assert.True(init >= 0 && sync > init && ready > sync, "InitializeInfoBarLayoutSync() must run after InitializeComponent() and before _isWindowInitialized = true");

        var xaml = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml"));
        Assert.DoesNotContain("IsOpenChanged=", xaml);
    }

    [Fact]
    public void AiDiagramGeneratorPanel_AttachesAfterInitializeComponent()
    {
        var code = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Views"), "AiDiagramGeneratorPanel.xaml.cs"));
        var init = code.IndexOf("this.InitializeComponent();", StringComparison.Ordinal);
        var attach = code.IndexOf("InfoBarLayoutSync.Attach(StatusInfoBar);", StringComparison.Ordinal);
        Assert.True(init >= 0 && attach > init);
    }

    // ---------- scanning helpers ----------

    /// <summary>Closed-safe without the sync helper: open, Collapsed, or no vertical margin and no parent StackPanel spacing.</summary>
    internal static bool IsClosedSafe(InfoBarInfo bar)
    {
        if (string.Equals(bar.Visibility, "Collapsed", StringComparison.Ordinal)) return true;
        if (string.Equals(bar.IsOpen, "True", StringComparison.OrdinalIgnoreCase)) return true;
        var (top, bottom) = VerticalMargins(bar.Margin);
        return top == 0 && bottom == 0 && !bar.InSpacedStackPanel;
    }

    /// <summary>Top and bottom of a XAML Thickness ("u", "h,v", "l,t,r,b"); (-1,-1) when not a literal.</summary>
    internal static (double Top, double Bottom) VerticalMargins(string? margin)
    {
        if (string.IsNullOrWhiteSpace(margin)) return (0, 0);
        var parts = margin.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var values = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i]))
                return (-1, -1);
        }
        return values.Length switch
        {
            1 => (values[0], values[0]),
            2 => (values[1], values[1]),
            4 => (values[1], values[3]),
            _ => (-1, -1),
        };
    }

    private static IEnumerable<InfoBarInfo> AllInfoBars()
    {
        foreach (var file in XamlFiles())
        {
            var doc = XDocument.Load(file);
            foreach (var e in doc.Descendants().Where(e => e.Name.LocalName == "InfoBar"))
            {
                var parent = e.Parent;
                var spaced = parent != null && parent.Name.LocalName == "StackPanel"
                    && parent.Attribute("Spacing") is { } spacing && spacing.Value.Trim() != "0";
                yield return new InfoBarInfo(Relative(file), (string?)e.Attribute(X + "Name"), (string?)e.Attribute("IsOpen"),
                    (string?)e.Attribute("Margin"), (string?)e.Attribute("Visibility"), spaced);
            }
        }
    }

    private static readonly Dictionary<string, HashSet<string>> AttachedCache = new();

    /// <summary>Names passed to InfoBarLayoutSync.Attach(...) in a XAML file's code-behind.</summary>
    private static HashSet<string> AttachedNames(string relativeXaml)
    {
        lock (AttachedCache)
        {
            if (AttachedCache.TryGetValue(relativeXaml, out var cached)) return cached;
            var names = new HashSet<string>(StringComparer.Ordinal);
            var code = CodeBehind(Path.Combine(AppFolder, relativeXaml));
            foreach (Match m in Regex.Matches(code, @"InfoBarLayoutSync\.Attach\(([^;]*)\);"))
            {
                foreach (var arg in m.Groups[1].Value.Split(','))
                {
                    var name = arg.Trim();
                    if (Regex.IsMatch(name, @"^\w+$")) names.Add(name);
                }
            }
            AttachedCache[relativeXaml] = names;
            return names;
        }
    }

    private static string AppFolder => Path.GetDirectoryName(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"))!;

    private static IEnumerable<string> XamlFiles()
    {
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(AppFolder, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
            .OrderBy(f => f, StringComparer.Ordinal);
    }

    /// <summary>Every MainWindow*.cs partial for MainWindow.xaml, else X.xaml.cs.</summary>
    private static string CodeBehind(string xamlFile)
    {
        if (string.Equals(Path.GetFileName(xamlFile), "MainWindow.xaml", StringComparison.Ordinal))
        {
            return string.Concat(Directory.GetFiles(AppFolder, "MainWindow*.cs").OrderBy(f => f, StringComparer.Ordinal).Select(File.ReadAllText));
        }
        var path = xamlFile + ".cs";
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static string Relative(string path) => Path.GetRelativePath(AppFolder, path);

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
}
