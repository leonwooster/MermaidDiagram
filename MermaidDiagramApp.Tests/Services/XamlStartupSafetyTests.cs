using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0.1 startup crash (Microsoft.UI.Xaml.dll 0xc000027b, E_XAMLPARSEFAILED 0x802B000A): a control with an
/// initial state in XAML (SelectedIndex, IsChecked, IsSelected, IsOn, Value, Text, or a child item with
/// IsSelected/IsChecked="True") raises its wired SelectionChanged / Checked / Toggled / ValueChanged /
/// TextChanged handler synchronously inside InitializeComponent(), before later named controls and the
/// constructor body exist. These tests parse every XAML file and require each such handler to return early
/// until its window/dialog is initialized. MainWindow goes further: every state-change handler it wires
/// starts with <c>if (!_isWindowInitialized) return;</c>, so a new control can't reintroduce the crash.
/// </summary>
public class XamlStartupSafetyTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Events XAML initial state can raise while the page is still being parsed.</summary>
    internal static readonly string[] StateChangeEvents =
    {
        "SelectionChanged", "Checked", "Unchecked", "Indeterminate", "Toggled", "ValueChanged", "TextChanged",
        "ColorChanged", "PasswordChanged"
    };

    /// <summary>Attributes that give a control an initial state.</summary>
    internal static readonly string[] InitialStateAttributes =
    {
        "SelectedIndex", "SelectedItem", "SelectedValue", "IsChecked", "IsSelected", "IsOn", "Value", "Text", "Color", "Password"
    };

    private const string MainWindowGuard = "if (!_isWindowInitialized) return;";

    /// <summary>First statement of a guarded handler: returns while the owner is not initialized yet.</summary>
    private static readonly Regex AnyInitGuard = new(
        @"^if\s*\(\s*(?:!\s*_is\w*(?:Initialized|Loaded|Ready)|_isInitializing)\s*\)\s*return;",
        RegexOptions.Compiled);

    internal sealed record StatefulHandler(string XamlFile, string Element, string? Name, string Event, string Handler, string StateSource);

    // ---------- detection ----------

    /// <summary>Elements with an initial state and a state-change handler, including item controls whose child item is pre-selected.</summary>
    internal static List<StatefulHandler> FindStatefulHandlers(XDocument document, string xamlFile)
    {
        var result = new List<StatefulHandler>();
        foreach (var element in document.Descendants())
        {
            var events = element.Attributes()
                .Where(a => a.Name.Namespace == XNamespace.None && StateChangeEvents.Contains(a.Name.LocalName))
                .ToList();
            if (events.Count == 0) continue;

            var state = element.Attributes()
                .FirstOrDefault(a => a.Name.Namespace == XNamespace.None && InitialStateAttributes.Contains(a.Name.LocalName));
            var stateSource = state != null ? $"{state.Name.LocalName}=\"{state.Value}\"" : PreselectedChild(element);
            if (stateSource == null) continue;

            foreach (var ev in events)
            {
                result.Add(new StatefulHandler(xamlFile, element.Name.LocalName, (string?)element.Attribute(X + "Name"),
                    ev.Name.LocalName, ev.Value, stateSource));
            }
        }
        return result;
    }

    /// <summary>A child item (direct, or inside a property element such as &lt;ComboBox.Items&gt;) with IsSelected/IsChecked="True".</summary>
    private static string? PreselectedChild(XElement element)
    {
        var items = element.Elements()
            .SelectMany(child => child.Name.LocalName.Contains('.') ? child.Elements() : new[] { child });
        foreach (var item in items)
        {
            foreach (var attribute in new[] { "IsSelected", "IsChecked" })
            {
                if (string.Equals((string?)item.Attribute(attribute), "True", StringComparison.OrdinalIgnoreCase))
                {
                    return $"<{item.Name.LocalName} {attribute}=\"True\">";
                }
            }
        }
        return null;
    }

    /// <summary>Every state-change handler wired in a XAML file (with or without initial state).</summary>
    private static List<(string Event, string Handler)> AllStateChangeHandlers(XDocument document) =>
        document.Descendants()
            .SelectMany(e => e.Attributes())
            .Where(a => a.Name.Namespace == XNamespace.None && StateChangeEvents.Contains(a.Name.LocalName))
            .Select(a => (a.Name.LocalName, a.Value))
            .Distinct()
            .ToList();

    /// <summary>
    /// The handler's body text after its opening brace, with leading blank lines and // comments removed.
    /// Expression-bodied handlers return their expression (which can never be a guard).
    /// </summary>
    internal static string? HandlerBodyStart(string source, string handler)
    {
        var match = Regex.Match(source, @"\b(?:void|Task)\s+" + Regex.Escape(handler) + @"\s*\([^)]*\)\s*(\{|=>)");
        if (!match.Success) return null;

        var rest = source.Substring(match.Index + match.Length);
        if (match.Groups[1].Value == "=>") return "=> " + rest.TrimStart();

        var lines = rest.Split('\n').Select(l => l.Trim()).SkipWhile(l => l.Length == 0 || l.StartsWith("//", StringComparison.Ordinal));
        return string.Join("\n", lines);
    }

    // ---------- files ----------

    private static string AppFolder => Path.GetDirectoryName(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"))!;

    private static IEnumerable<string> XamlFiles()
    {
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(AppFolder, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"))
            .OrderBy(f => f, StringComparer.Ordinal);
    }

    /// <summary>The code-behind that defines a XAML file's handlers: every MainWindow*.cs partial for MainWindow.xaml, else X.xaml.cs.</summary>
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

    // ---------- tests ----------

    [Fact]
    public void Detector_FindsTheV200CrashControls()
    {
        var xaml = FindRepoFile("MermaidDiagramApp", "MainWindow.xaml");
        var found = FindStatefulHandlers(XDocument.Load(xaml), xaml).Select(h => h.Handler).ToHashSet();

        foreach (var handler in new[]
                 {
                     "WalkthroughExportFormatRadio_SelectionChanged",  // RadioButtons SelectedIndex="0"
                     "GenerateSourceKind_Checked",                     // RadioButton IsChecked="True"
                     "PluginManagerTabSelector_SelectionChanged",      // SelectorBarItem IsSelected="True"
                     "MarketplaceCategory_SelectionChanged",           // ComboBox SelectedIndex="0"
                     "AiDiffViewSelector_SelectionChanged",            // SelectorBarItem IsSelected="True"
                     "GenerateNumber_ValueChanged",                    // NumberBox Value="6"
                     "PluginEnabledToggle_Toggled"                     // ToggleSwitch IsOn="{x:Bind …}" in a DataTemplate
                 })
        {
            Assert.Contains(handler, found);
        }
    }

    [Fact]
    public void Detector_HandlesAttributesPreselectedChildrenAndPropertyElements()
    {
        var doc = XDocument.Parse("""
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <StackPanel>
                <ComboBox x:Name="A" SelectedIndex="0" SelectionChanged="A_Changed"/>
                <ComboBox x:Name="B" SelectionChanged="B_Changed"><ComboBoxItem Content="x"/></ComboBox>
                <SelectorBar x:Name="C" SelectionChanged="C_Changed"><SelectorBarItem Text="t" IsSelected="True"/></SelectorBar>
                <ComboBox x:Name="D" SelectionChanged="D_Changed"><ComboBox.Items><ComboBoxItem IsSelected="True"/></ComboBox.Items></ComboBox>
                <CheckBox x:Name="E" IsChecked="True" Checked="E_Changed" Unchecked="E_Changed"/>
                <ToggleSwitch x:Name="F" IsOn="True"/>
                <TextBox x:Name="G" Text="hi" TextChanged="G_Changed"/>
                <Slider x:Name="H" Value="3" ValueChanged="H_Changed"/>
              </StackPanel>
            </Page>
            """);

        var found = FindStatefulHandlers(doc, "test.xaml");

        Assert.Equal(new[] { "A_Changed", "C_Changed", "D_Changed", "E_Changed", "E_Changed", "G_Changed", "H_Changed" },
            found.Select(h => h.Handler).ToArray());
        Assert.Equal(new[] { "Checked", "Unchecked" }, found.Where(h => h.Name == "E").Select(h => h.Event).ToArray());
        Assert.Equal("<SelectorBarItem IsSelected=\"True\">", found.Single(h => h.Name == "C").StateSource);
    }

    [Fact]
    public void HandlerBodyStart_SkipsCommentsAndRecognisesExpressionBodies()
    {
        const string source = """
            private void A_Changed(object sender, SelectionChangedEventArgs e)
            {
                // a comment

                if (!_isWindowInitialized) return;
                Work();
            }

            private void B_Changed(object sender, RoutedEventArgs e) => Work();
            """;

        Assert.StartsWith(MainWindowGuard, HandlerBodyStart(source, "A_Changed"));
        Assert.StartsWith("=>", HandlerBodyStart(source, "B_Changed"));
        Assert.Null(HandlerBodyStart(source, "Missing_Changed"));
    }

    [Fact]
    public void EveryXamlHandler_WithInitialState_IsGuardedAgainstRunningBeforeInitialization()
    {
        var failures = new List<string>();
        var checkedCount = 0;
        foreach (var xaml in XamlFiles())
        {
            var code = CodeBehind(xaml);
            var isMainWindow = Path.GetFileName(xaml) == "MainWindow.xaml";
            foreach (var handler in FindStatefulHandlers(XDocument.Load(xaml), xaml))
            {
                checkedCount++;
                var body = HandlerBodyStart(code, handler.Handler);
                var where = $"{Relative(xaml)}: <{handler.Element} {handler.Name} {handler.StateSource} {handler.Event}=\"{handler.Handler}\">";
                if (body == null)
                {
                    failures.Add($"{where} — handler not found in code-behind");
                }
                else if (isMainWindow ? !body.StartsWith(MainWindowGuard, StringComparison.Ordinal) : !AnyInitGuard.IsMatch(body))
                {
                    failures.Add($"{where} — first statement must return until initialized (e.g. {MainWindowGuard})");
                }
            }
        }

        Assert.True(checkedCount >= 20, $"Only {checkedCount} stateful handlers found; the XAML scan is broken");
        Assert.True(failures.Count == 0, "Handlers that can run inside InitializeComponent() without a readiness guard:\n" + string.Join("\n", failures));
    }

    [Fact]
    public void MainWindow_EveryStateChangeHandler_StartsWithTheReadinessGuard()
    {
        var xaml = FindRepoFile("MermaidDiagramApp", "MainWindow.xaml");
        var code = CodeBehind(xaml);
        var handlers = AllStateChangeHandlers(XDocument.Load(xaml));

        Assert.True(handlers.Count >= 80, $"Only {handlers.Count} state-change handlers found in MainWindow.xaml");
        var unguarded = handlers
            .Where(h => HandlerBodyStart(code, h.Handler) is not { } body || !body.StartsWith(MainWindowGuard, StringComparison.Ordinal))
            .Select(h => $"{h.Event}=\"{h.Handler}\"")
            .Distinct()
            .ToList();

        Assert.True(unguarded.Count == 0, $"MainWindow handlers must start with `{MainWindowGuard}`:\n" + string.Join("\n", unguarded));
    }

    [Fact]
    public void MainWindow_ReadinessFlag_IsSetOnlyAsTheLastStatementOfTheConstructor()
    {
        var mainWindow = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"));
        var all = CodeBehind(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml"));

        Assert.Contains("private bool _isWindowInitialized;", mainWindow);
        Assert.Single(Regex.Matches(all, @"_isWindowInitialized\s*=\s*true;"));
        Assert.DoesNotMatch(new Regex(@"_isWindowInitialized\s*=\s*false;"), all);

        var ctorStart = mainWindow.IndexOf("this.InitializeComponent();", StringComparison.Ordinal);
        var loaded = mainWindow.IndexOf("private async void MainWindow_Loaded(", StringComparison.Ordinal);
        Assert.True(ctorStart >= 0 && loaded > ctorStart);
        var ctorTail = mainWindow.Substring(ctorStart, loaded - ctorStart).TrimEnd();

        // ...; _isWindowInitialized = true; }  — nothing else runs after it in the constructor
        Assert.Matches(new Regex(@"_isWindowInitialized\s*=\s*true;\s*\}$"), ctorTail);
    }

    [Fact]
    public void MarkdownStyleSettingsDialog_SliderHandlers_ReturnWhileInitializing()
    {
        // Its sliders set Value="…" in XAML; the flag is cleared at the end of its constructor
        var code = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Views"), "MarkdownStyleSettingsDialog.xaml.cs"));

        Assert.Contains("private bool _isInitializing = true;", code);
        foreach (var handler in new[] { "FontSizeSlider_ValueChanged", "LineHeightSlider_ValueChanged", "MaxWidthSlider_ValueChanged", "CodeFontSizeSlider_ValueChanged" })
        {
            Assert.StartsWith("if (_isInitializing) return;", HandlerBodyStart(code, handler));
        }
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
}
