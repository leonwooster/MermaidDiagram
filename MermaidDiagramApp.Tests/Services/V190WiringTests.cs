using System.Text.RegularExpressions;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source, XAML, App and the preview
/// page to check that the v1.9.0 features are wired end to end: the two-tier plugin SDK with the
/// Plugin Manager, the Command Palette, the bundled draw.io plugin and the Microsoft Store (MSIX)
/// edition. They also guard the WinUI rules the Linux stub build can't catch: no converters in
/// MainWindow.xaml (CS1503: Window isn't a FrameworkElement), especially inside DataTemplates,
/// theme tokens only (no hex colours), and a PasswordBox that is never bound. Security wiring
/// (no secrets in logs, DPAPI, zip validation, no shell, sandboxed plugin frames, XML without DTDs,
/// sidecars gated by the distribution policy) is checked as text too. Paths are built with
/// Path.Combine and compared by file name, so the suite runs the same on Windows and Linux.
/// </summary>
public class V190WiringTests
{
    private static string Source(string file) => File.ReadAllText(FindRepoFile("MermaidDiagramApp", file));

    private static string Service(string file) => Source(Path.Combine("Services", file));

    private static string Xaml => Source("MainWindow.xaml");

    private static string Renderer => Source(Path.Combine("Assets", "UnifiedRenderer.html"));

    private static string AllMainWindowSources => string.Concat(
        Directory.GetFiles(AppFolder, "MainWindow*.cs").Select(File.ReadAllText));

    private static string AppFolder => Path.GetDirectoryName(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"))!;

    /// <summary>Folder holding MermaidDiagramApp (symlinks resolved, so a test harness that links the app folder still finds .gitignore).</summary>
    private static string RepoRoot
    {
        get
        {
            var app = new DirectoryInfo(AppFolder);
            var resolved = app.LinkTarget != null ? app.ResolveLinkTarget(true) as DirectoryInfo ?? app : app;
            return resolved.Parent!.FullName;
        }
    }

    private static string ServicesFolder => Path.Combine(AppFolder, "Services");

    private static readonly string[] V190Partials = { "MainWindow.Plugins.cs", "MainWindow.CommandPalette.cs", "MainWindow.Drawio.cs" };

    /// <summary>Every Pass 1 file of spec §9.1 under Services/.</summary>
    private static readonly string[] V190Services =
    {
        "AppStoragePaths.cs", "CommandPaletteService.cs", "DistributionPolicy.cs", "DrawioBridgeSession.cs", "DrawioColorMap.cs",
        "DrawioCompression.cs", "DrawioDesktopLauncher.cs", "DrawioDesktopLocator.cs", "DrawioErMapper.cs", "DrawioFlowchartMapper.cs",
        "DrawioFlowchartStructure.cs", "DrawioHostService.cs", "DrawioInteropService.cs", "DrawioLabelText.cs", "DrawioLayoutEngine.cs",
        "DrawioMermaidText.cs", "DrawioRoundTripMetadata.cs", "DrawioSequenceMapper.cs", "DrawioStyle.cs", "DrawioSvgWriter.cs",
        "DrawioToMermaidConverter.cs", "DrawioTypeDetector.cs", "DrawioTypedWriters.cs", "DrawioWebLink.cs", "DrawioXmlReader.cs",
        "DrawioXmlWriter.cs", "IPluginFileSystem.cs", "IPluginSecretStore.cs", "IProcessLauncher.cs", "JsonRpcLineReader.cs",
        "JsonRpcMessage.cs", "MermaidToDrawioConverter.cs", "PackageIdentity.cs", "PluginCompatibility.cs", "PluginContentHasher.cs",
        "PluginDiscoveryService.cs", "PluginFolderInstaller.cs", "PluginFolderWatcher.cs", "PluginHostRequestValidator.cs",
        "PluginIdRules.cs", "PluginInstallService.cs", "PluginLogFilter.cs", "PluginManifestParser.cs", "PluginPermissionCatalog.cs",
        "PluginRegistry.cs", "PluginRuntimeCoordinator.cs", "PluginSettingsService.cs", "PluginStateStore.cs", "PluginStorageService.cs",
        "PluginTierPolicy.cs", "PluginUninstallService.cs", "PluginWebMessages.cs", "PluginZipInstaller.cs",
        "ProtectedFilePluginSecretStore.cs", "SidecarHostFactory.cs", "SidecarJobObject.cs", "SidecarLaunchSpec.cs",
        "SidecarPermissionMediator.cs", "SidecarProcessHost.cs", "SidecarSession.cs", "StateStatementParser.cs",
        "WebView2EnvironmentFactory.cs", "WinRtPackagedFolders.cs"
    };

    /// <summary>G10: the only v1.9 service files allowed to touch WinRT / WinUI / WebView2.</summary>
    private static readonly string[] WinRtSeams = { "WinRtPackagedFolders.cs", "WebView2EnvironmentFactory.cs", "DrawioDesktopLauncher.cs" };

    private static readonly string[] NewXamlBlocks = { "PluginManagerDialog", "CommandPaletteCard", "DrawioBridgeInfoBar", "PluginManagerButton" };

    /// <summary>Element types that are interactive (or announce something) and so need an AutomationProperties.Name.</summary>
    private static readonly string[] NamedControlTypes =
    {
        "Button", "HyperlinkButton", "ToggleSwitch", "ToggleButton", "DropDownButton", "MenuFlyoutItem", "MenuFlyoutSubItem",
        "ListView", "ItemsControl", "TextBox", "AutoSuggestBox", "PasswordBox", "ComboBox", "CheckBox", "RadioButton", "InfoBar",
        "ContentDialog", "Expander", "ScrollViewer"
    };

    public static IEnumerable<object[]> NewElementNames() => new[]
    {
        // menus + toolbar
        "ImportMenuSubItem", "ExportDrawioMenuItem", "ExportDrawioSvgMenuItem", "PluginExportersSeparator", "CommandPaletteMenuItem",
        "PluginManagerMenuItem", "PluginCommandsMenuSubItem", "DrawioMenuSubItem", "DrawioOpenDesktopMenuItem", "DrawioOpenWebMenuItem",
        "DrawioReimportMenuItem", "DrawioCopyXmlMenuItem", "StoreUpdatesMenuItem", "PluginSdkDocsMenuItem", "ToolbarExportDrawioMenuItem",
        "ToolbarExportDrawioSvgMenuItem", "PluginManagerButton", "PluginProblemsBadge",
        // plugin manager
        "PluginManagerDialog", "PluginSearchBox", "PluginFilterSegmented", "PluginFilterAllRadio", "PluginFilterEnabledRadio",
        "PluginFilterBuiltInRadio", "PluginFilterInstalledRadio", "PluginFilterProblemsRadio", "PluginInstallDropDown",
        "PluginInstallFromZipItem", "PluginInstallFromFolderItem", "PluginReloadAllButton", "PluginListView", "PluginDetailsPanel",
        "PluginDetailsContent", "PluginDetailsPlaceholderText", "PluginDetailsMonogramText", "PluginDetailsNameText", "PluginDetailsIdText",
        "PluginDetailsDescriptionText", "PluginDetailsSourceBadge", "PluginDetailsSourceText", "PluginDetailsWebBadge",
        "PluginDetailsNativeBadge", "PluginDetailsStateText", "PluginDetailsStateReasonText", "PluginDetailsToggle", "PluginFaultText",
        "PluginDetailsHomepagePanel", "PluginDetailsHomepageText", "PluginDetailsHomepageButton", "PluginDetailsLocationText",
        "PluginOpenFolderButton", "PluginPermissionsList", "PluginNoPermissionsText", "PluginNativeWarningBar", "PluginContributionsHeader",
        "PluginContributionsList", "PluginSecretsSection", "PluginSecretsList", "PluginSecretEditPanel", "PluginSecretPasswordBox",
        "PluginSecretSaveButton", "PluginSecretCancelButton", "PluginProblemsSection", "PluginDiagnosticsList", "PluginReloadButton",
        "PluginResetDataButton", "PluginResetDataFlyout", "PluginResetDataConfirmButton", "PluginUninstallButton", "PluginUninstallFlyout",
        "PluginUninstallPromptText", "PluginUninstallDeleteDataCheckBox", "PluginUninstallConfirmButton", "PluginInstallReviewPanel",
        "PluginReviewTitleText", "PluginReviewSourceText", "PluginReviewDescriptionText", "PluginReviewWebBadge", "PluginReviewNativeBadge",
        "PluginReviewUpgradeText", "PluginReviewPermissionsList", "PluginReviewNoPermissionsText", "PluginReviewNativeWarningBar",
        "PluginReviewContributionsHeader", "PluginReviewContributionsText", "PluginReviewProblemsSection", "PluginReviewProblemsText",
        "PluginReviewInstallEnableButton", "PluginReviewInstallDisabledButton", "PluginReviewCancelButton", "PluginEmptyStatePanel",
        "PluginEmptyStateText", "PluginEmptyStateDocsLink", "PluginManagerInfoBar", "PluginManagerInfoDetailsExpander",
        "PluginManagerInfoDetailsText", "PluginStoreEditionInfoBar", "PluginStoreEditionLearnMoreButton", "PluginDeveloperModeToggle",
        "PluginManagerStatusText", "PluginConsentInfoBar", "PluginConsentAllowButton", "PluginConsentDenyButton",
        // command palette
        "CommandPaletteCard", "CommandPaletteTextBox", "CommandPaletteListView", "CommandPaletteStatusText",
        // draw.io
        "DrawioBridgeInfoBar", "DrawioBridgeReimportButton", "DrawioBridgeNewTabButton", "DrawioBridgeStopButton", "DrawioStatusInfoBar",
        "DrawioStatusDetailsExpander", "DrawioStatusDetailsText", "DrawioNotFoundActionsPanel", "DrawioGetDesktopButton",
        "DrawioOpenWebFallbackButton", "DrawioSaveCopyButton", "DrawioFlyoutAnchor", "DrawioImportPageFlyout", "DrawioImportPageTitleText",
        "DrawioImportPageComboBox", "DrawioImportPageButton", "DrawioImportAllPagesButton"
    }.Select(name => new object[] { name });

    // ---------- X1–X4: XAML safety ----------

    [Fact]
    public void X1_Xaml_XBind_NeverUsesConverter()
    {
        // v1.9 adds no Views/*.xaml; the DiagramCanvas / PropertiesPanel UserControls keep their pre-v1.9 converters
        // (a UserControl root is a FrameworkElement, so CS1503 only bites in MainWindow.xaml)
        Assert.DoesNotMatch(new Regex(@"\{x:Bind[^}]*Converter="), Xaml);
    }

    [Fact]
    public void X2_DataTemplates_UseOnlyPlainPathsOrStaticFunctionBindings_CS1503Guard()
    {
        var templates = DataTemplates(Xaml);
        Assert.True(templates.Count >= 40, $"Expected the 34 v1.8 DataTemplates plus at least 6 new ones, got {templates.Count}");

        var allowed = new Regex(@"^\{x:Bind\s+(?:[\w.]+|[\w:.]+\([^{}]*\))(?:\s*,\s*Mode=(?:OneTime|OneWay|TwoWay))?\s*\}$");
        var problems = new List<string>();
        foreach (var template in templates)
        {
            if (template.Contains("Converter={StaticResource", StringComparison.Ordinal) || template.Contains("Converter={ThemeResource", StringComparison.Ordinal))
            {
                problems.Add("converter resource in a DataTemplate");
            }
            if (Regex.IsMatch(template, @"\{Binding[^}]*Converter="))
            {
                problems.Add("{Binding … Converter=} in a DataTemplate");
            }
            foreach (Match binding in Regex.Matches(template, @"\{x:Bind[^}]*\}"))
            {
                if (!allowed.IsMatch(binding.Value)) problems.Add(binding.Value);
            }
        }

        Assert.True(problems.Count == 0,
            "x:Bind inside a MainWindow.xaml DataTemplate must be a plain path or a static function call: a converter makes the " +
            "XAML compiler generate a LookupConverter on the Window root, which fails CS1503 (cannot convert MainWindow to " +
            "FrameworkElement). Offending: " + string.Join(" | ", problems.Distinct()));
    }

    [Theory]
    [InlineData("viewmodels:PluginListItem")]
    [InlineData("viewmodels:PluginPermissionItem")]
    [InlineData("viewmodels:PluginContributionItem")]
    [InlineData("viewmodels:PluginDiagnosticItem")]
    [InlineData("viewmodels:PluginSecretItem")]
    [InlineData("viewmodels:CommandPaletteItem")]
    public void X2_NewItemTemplates_DeclareTheirDataType(string dataType)
    {
        Assert.Contains(DataTemplates(Xaml), t => t.Contains($"x:DataType=\"{dataType}\"", StringComparison.Ordinal));
    }

    [Fact]
    public void X2b_NoNewBindingConverters_OnlyTheLegacyBuilderPropertiesPanelKeepsItsFour()
    {
        var uses = Regex.Matches(Xaml, @"\{Binding[^}]*Converter=[^}]*\}+").Select(m => m.Value).ToList();
        Assert.True(uses.Count <= 4, "New {Binding … Converter} in MainWindow.xaml: " + string.Join(" | ", uses));
        Assert.All(uses, u => Assert.Matches(new Regex(@"^\{Binding Selected(Node|Edge)"), u));
    }

    [Fact]
    public void X3_V190Display_IsAPureStaticHelper()
    {
        var display = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Converters"), "V190Display.cs"));
        Assert.Contains("public static class V190Display", display);
        Assert.DoesNotContain("IValueConverter", display);
        foreach (var member in new[]
                 {
                     "PluginStateLabel(", "PluginStateTone(", "ChipVisibility(", "CanToggle(", "TierLabel(", "Monogram(", "ContributionSummary(",
                     "PluginAccessibleName(", "EditionLabel(", "MatchesFilter(", "MatchesSearch(", "ShortcutVisibility("
                 })
        {
            Assert.Matches(new Regex(@"public static [\w?<>(),\s]+ " + Regex.Escape(member)), display);
        }

        // WinUI only for Visibility: a single `using Microsoft.UI.Xaml;` and no other Microsoft.UI / Windows.* namespaces
        var usings = Regex.Matches(display, @"^using\s+([\w.]+)\s*;", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.All(usings.Where(u => u.StartsWith("Microsoft.UI", StringComparison.Ordinal)), u => Assert.Equal("Microsoft.UI.Xaml", u));
        Assert.DoesNotContain(usings, u => u.StartsWith("Windows.", StringComparison.Ordinal));
        var code = Regex.Replace(display, @"^\s*///.*$|//.*$", string.Empty, RegexOptions.Multiline);
        foreach (Match winUi in Regex.Matches(code, @"\b(DependencyObject|FrameworkElement|UIElement|Brush|SolidColorBrush|Thickness|GridLength)\b"))
        {
            Assert.Fail("V190Display uses a WinUI type other than Visibility: " + winUi.Value);
        }
        foreach (Match field in Regex.Matches(display, @"^\s*(private|internal|public)\s+(?!static|const)[\w<>?,\s]+\s+_?\w+\s*(=|;)", RegexOptions.Multiline))
        {
            Assert.Fail("Instance field in V190Display: " + field.Value.Trim());
        }

        // Any XAML use of V190Display is a function binding through a namespace prefix
        foreach (Match use in Regex.Matches(Xaml, @"[\w:]*V190Display\."))
        {
            Assert.True(use.Value.StartsWith("helpers:", StringComparison.Ordinal) || use.Value.StartsWith("converters:", StringComparison.Ordinal), use.Value);
        }
    }

    [Fact]
    public void X4_Xaml_HasNoHexColours()
    {
        var xaml = Xaml;
        Assert.DoesNotMatch(new Regex(@"=""#[0-9A-Fa-f]{3,8}"""), xaml);
        Assert.DoesNotMatch(new Regex(@"<Color[^>]*>\s*#"), xaml);
    }

    [Theory]
    [InlineData("PluginManagerDialog")]
    [InlineData("CommandPaletteCard")]
    [InlineData("DrawioBridgeInfoBar")]
    [InlineData("PluginManagerButton")]
    public void X4_NewXamlBlocks_UseThemeResourcesOnly(string name)
    {
        Assert.Contains(name, NewXamlBlocks);
        var block = ElementByName(Xaml, name);
        // Hex examples in user-facing text are fine; property values aren't
        var values = Regex.Replace(block, @"\s[\w.:]*(Text|Header|ToolTip|Name|Description|Content|Title|Message)=""[^""]*""", " ");
        Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{3,8}\b(?![;\w])"), Regex.Replace(values, @"&#x[0-9A-Fa-f]+;", string.Empty));
        foreach (Match brush in Regex.Matches(block, @"\b(Background|Foreground|Fill|BorderBrush|Stroke)=""([^""]+)"""))
        {
            var value = brush.Groups[2].Value;
            var ok = value.StartsWith("{ThemeResource ", StringComparison.Ordinal)
                     || value == "Transparent"
                     || Regex.IsMatch(value, @"^\{x:Bind\s+\w*Brush(\s*,\s*Mode=(OneTime|OneWay))?\}$");
            Assert.True(ok, $"{brush.Groups[1].Value}=\"{value}\" in {name} must be a ThemeResource token, Transparent or an item-VM Brush path");
        }
    }

    // ---------- X5–X8: names, handlers, menu placement, layout ----------

    [Theory]
    [MemberData(nameof(NewElementNames))]
    public void X5_Xaml_DeclaresV190Element(string name)
    {
        Assert.Equal(1, Regex.Matches(Xaml, $"x:Name=\"{name}\"").Count);
    }

    [Fact]
    public void X5_NewControls_HaveAutomationNames_AndLiveText()
    {
        var xaml = Xaml;
        var names = NewElementNames().Select(n => (string)n[0]).ToList();
        Assert.True(names.Count >= 45, $"spec §10.2 X5 lists at least 45 names, got {names.Count}");

        var missing = new List<string>();
        foreach (var name in names)
        {
            var tag = StartTag(xaml, name);
            var type = Regex.Match(tag, @"^<([\w:.]+)").Groups[1].Value;
            if (!NamedControlTypes.Contains(type)) continue;
            if (!tag.Contains("AutomationProperties.Name=", StringComparison.Ordinal)) missing.Add(name);
        }
        Assert.True(missing.Count == 0, "Missing AutomationProperties.Name: " + string.Join(", ", missing));

        foreach (var name in new[] { "PluginManagerStatusText", "CommandPaletteStatusText", "DrawioBridgeInfoBar", "DrawioStatusInfoBar", "PluginDetailsStateReasonText" })
        {
            Assert.Contains("AutomationProperties.LiveSetting=\"Polite\"", StartTag(xaml, name));
        }
    }

    [Fact]
    public void X6_Xaml_EveryEventHandler_IsImplemented()
    {
        var xaml = Xaml;
        var sources = AllMainWindowSources;
        var events = new[]
        {
            "Click", "Toggled", "SelectionChanged", "TextChanged", "ItemClick", "KeyDown", "PreviewKeyDown", "Closed", "Closing",
            "Opening", "Opened", "ValueChanged", "PrimaryButtonClick", "SecondaryButtonClick", "CloseButtonClick", "Checked",
            "Unchecked", "QuerySubmitted", "PasswordChanged", "LostFocus", "GotFocus", "DoubleTapped", "TextSubmitted",
            "ColorChanged", "PointerPressed", "PointerMoved", "PointerReleased", "ManipulationDelta", "SizeChanged", "DragOver",
            "Drop", "SuggestionChosen", "ContainerContentChanging", "ActionButtonClick"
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
    public void X6_V190Partials_Exist_AndNoStubFilesRemain()
    {
        foreach (var partial in V190Partials)
        {
            Assert.True(File.Exists(Path.Combine(AppFolder, partial)), partial);
        }
        Assert.Empty(Directory.GetFiles(AppFolder, "MainWindow.V190Stubs*.cs"));
        Assert.DoesNotContain("TODO-PASS2", string.Concat(V190Partials.Select(Source)));
    }

    [Fact]
    public void X7_FileMenu_ImportAndDrawioExport_ArePlacedAsSpecified()
    {
        var xaml = Regex.Replace(Xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var file = ExtractElement(xaml, "<MenuBarItem Title=\"File\"", "MenuBarItem");

        var openFolder = file.IndexOf("Text=\"Open Folder…\"", StringComparison.Ordinal);
        var import = file.IndexOf("x:Name=\"ImportMenuSubItem\"", StringComparison.Ordinal);
        var quickOpen = file.IndexOf("Text=\"Quick Open…\"", StringComparison.Ordinal);
        Assert.True(openFolder >= 0 && import > openFolder && quickOpen > import, $"open folder {openFolder}, import {import}, quick open {quickOpen}");

        var png = file.IndexOf("x:Name=\"ExportPngMenuItem\"", StringComparison.Ordinal);
        var drawio = file.IndexOf("x:Name=\"ExportDrawioMenuItem\"", StringComparison.Ordinal);
        var drawioSvg = file.IndexOf("x:Name=\"ExportDrawioSvgMenuItem\"", StringComparison.Ordinal);
        var word = file.IndexOf("Text=\"Word document…\"", StringComparison.Ordinal);
        Assert.True(png >= 0 && drawio > png && drawioSvg > drawio && word > drawioSvg, $"png {png}, drawio {drawio}, drawio.svg {drawioSvg}, word {word}");
        Assert.Contains("Visibility=\"Collapsed\"", StartTag(Xaml, "ImportMenuSubItem"));
        Assert.Contains("Visibility=\"Collapsed\"", StartTag(Xaml, "ExportDrawioMenuItem"));
        Assert.Contains("Click=\"ExportDrawio_Click\"", StartTag(Xaml, "ExportDrawioMenuItem"));
        Assert.Contains("Click=\"ExportDrawioSvg_Click\"", StartTag(Xaml, "ExportDrawioSvgMenuItem"));
        Assert.Contains("Click=\"ExportDrawio_Click\"", StartTag(Xaml, "ToolbarExportDrawioMenuItem"));
        Assert.Contains("Click=\"ExportDrawioSvg_Click\"", StartTag(Xaml, "ToolbarExportDrawioSvgMenuItem"));
    }

    [Fact]
    public void X7_CommandPalette_IsInTheViewMenu_WithCtrlShiftP()
    {
        var view = ExtractElement(Xaml, "<MenuBarItem Title=\"View\"", "MenuBarItem");
        Assert.Matches(new Regex(@"x:Name=""CommandPaletteMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+P"""), view);
        Assert.Contains("Click=\"CommandPaletteMenuItem_Click\"", StartTag(Xaml, "CommandPaletteMenuItem"));
    }

    [Fact]
    public void X7_ToolsMenu_EndsWithThePluginSection()
    {
        var tools = Regex.Replace(ExtractElement(Xaml, "<MenuBarItem x:Name=\"ToolsMenuBarItem\"", "MenuBarItem"), "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var manager = tools.IndexOf("x:Name=\"PluginManagerMenuItem\"", StringComparison.Ordinal);
        var separator = tools.LastIndexOf("<MenuFlyoutSeparator", StringComparison.Ordinal);
        var commands = tools.IndexOf("x:Name=\"PluginCommandsMenuSubItem\"", StringComparison.Ordinal);
        var drawio = tools.IndexOf("x:Name=\"DrawioMenuSubItem\"", StringComparison.Ordinal);
        Assert.True(separator >= 0 && manager > separator && commands > manager && drawio > commands, $"sep {separator}, manager {manager}, commands {commands}, drawio {drawio}");
        Assert.Matches(new Regex(@"x:Name=""PluginManagerMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+X"""), tools);

        // Nothing follows the draw.io submenu in the Tools menu
        var drawioElement = ExtractElement(tools.Substring(tools.LastIndexOf('<', drawio)), "<MenuFlyoutSubItem", "MenuFlyoutSubItem");
        var after = tools.Substring(tools.IndexOf(drawioElement, StringComparison.Ordinal) + drawioElement.Length);
        Assert.Equal("</MenuBarItem>", after.Trim());

        var texts = Regex.Matches(drawioElement, @"<MenuFlyoutItem\b[^>]*\bText=""([^""]+)""").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { "Open in draw.io", "Open in draw.io (web)", "Re-import from draw.io", "Copy as draw.io XML" }, texts);
        Assert.Contains("IsEnabled=\"False\"", StartTag(Xaml, "DrawioReimportMenuItem"));
        Assert.Contains("Visibility=\"Collapsed\"", StartTag(Xaml, "PluginCommandsMenuSubItem"));
        Assert.Contains("Visibility=\"Collapsed\"", StartTag(Xaml, "DrawioMenuSubItem"));
    }

    [Fact]
    public void X7_HelpMenu_StoreUpdatesSitsNextToCheckForAppUpdates()
    {
        var help = Regex.Replace(ExtractElement(Xaml, "<MenuBarItem Title=\"Help\"", "MenuBarItem"), "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var check = ExtractElement(help, "<MenuFlyoutItem x:Name=\"CheckAppUpdatesMenuItem\"", "MenuFlyoutItem");
        var afterCheck = help.Substring(help.IndexOf(check, StringComparison.Ordinal) + check.Length).TrimStart();
        Assert.StartsWith("<MenuFlyoutItem x:Name=\"StoreUpdatesMenuItem\"", afterCheck);

        var store = StartTag(Xaml, "StoreUpdatesMenuItem");
        Assert.Contains("Click=\"StoreUpdates_Click\"", store);
        Assert.Contains("Visibility=\"Collapsed\"", store);
        Assert.Contains("x:Name=\"PluginSdkDocsMenuItem\"", help);
        Assert.Contains("Text=\"About\"", help);
    }

    [Fact]
    public void X7_Toolbar_PluginManagerButton_ImmediatelyPrecedesTheToolDrawerToggle()
    {
        var xaml = Regex.Replace(Xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var button = ElementByName(xaml, "PluginManagerButton");
        var after = xaml.Substring(xaml.IndexOf(button, StringComparison.Ordinal) + button.Length).TrimStart();
        Assert.StartsWith("<ToggleButton x:Name=\"ToolDrawerToggleButton\"", after);
        Assert.Contains("ToolTipService.ToolTip=\"Plugins (Ctrl+Shift+X)\"", StartTag(Xaml, "PluginManagerButton"));
        Assert.Contains("Visibility=\"Collapsed\"", StartTag(Xaml, "PluginProblemsBadge"));
    }

    [Fact]
    public void X7_V180LabelsAndAccelerators_AreUnchanged()
    {
        var xaml = Xaml;
        Assert.Matches(new Regex(@"x:Name=""StyleInspectorMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+L"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""IconPacksMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+K"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""PublishSyncMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+U"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""CoEditMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+H"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""CanvasEditMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+M"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""AiCopilotMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+A"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""ModernDiagramStudioMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+N"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""DrillBackMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Alt\+Left"""), xaml);
        Assert.Contains("Text=\"Quick Open…\" KeyboardAcceleratorTextOverride=\"Ctrl+P\"", xaml);
        Assert.Contains("Text=\"Check for App Updates…\"", xaml);
    }

    [Fact]
    public void X8_Layout_StillSeventeenColumns_AndPasswordBoxNeverBound()
    {
        var xaml = Xaml;
        var mainGridStart = xaml.IndexOf("x:Name=\"MainGrid\"", StringComparison.Ordinal);
        Assert.True(mainGridStart >= 0, "MainGrid exists");
        var columns = ExtractElement(xaml.Substring(mainGridStart), "<Grid.ColumnDefinitions>", "Grid.ColumnDefinitions");
        Assert.Equal(17, Regex.Matches(columns, "<ColumnDefinition x:Name=\"(\\w+)\"").Count);
        Assert.Contains("<ColumnDefinition x:Name=\"EditorColumn\" Width=\"3*\"/>", columns);
        Assert.Contains("<ColumnDefinition x:Name=\"PreviewColumn\" Width=\"7*\"/>", columns);

        var password = StartTag(xaml, "PluginSecretPasswordBox");
        Assert.StartsWith("<PasswordBox", password);
        Assert.DoesNotContain("Password=\"{", password);
        Assert.DoesNotContain("Password=", Regex.Replace(password, @"AutomationProperties\.Name=""[^""]*""|x:Name=""[^""]*""|PlaceholderText=""[^""]*""", string.Empty));
        Assert.DoesNotContain("HelpText", password);
        Assert.Contains("AutomationProperties.Name=", password);
        Assert.DoesNotMatch(new Regex(@"_[a-zA-Z]*\s*=\s*PluginSecretPasswordBox\.Password"), AllMainWindowSources);
    }

    // ---------- S1–S10: security wiring ----------

    [Fact]
    public void S1_NoSecretTextInsideLoggerCalls()
    {
        var files = V190Partials.Select(p => Path.Combine(AppFolder, p))
            .Concat(V190Services.Select(s => Path.Combine(ServicesFolder, s)))
            .Concat(new[] { Path.Combine(AppFolder, "App.xaml.cs") });
        var offending = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (Match call in Regex.Matches(text, @"_logger\??\.Log\w*\("))
            {
                var args = StripStringLiterals(CallArguments(text, call.Index + call.Length - 1));
                if (Regex.IsMatch(args, @"secret|Secret|password|Password|token|Token|apiKey"))
                {
                    offending.Add($"{Path.GetFileName(file)}: {args.Trim()}");
                }
            }
        }
        Assert.True(offending.Count == 0, "Logger calls pass a secret-named value: " + string.Join(" | ", offending));
    }

    [Fact]
    public void S2_PluginSecretPasswordBox_IsReadOnSave_PassedOn_AndCleared()
    {
        var plugins = Source("MainWindow.Plugins.cs");
        var save = ExtractBody(plugins, "private void PluginSecretSave_Click(");
        var read = save.IndexOf("var secret = PluginSecretPasswordBox.Password;", StringComparison.Ordinal);
        var store = save.IndexOf("_pluginSecretStore.TrySetSecret(item.PluginId, item.Name, secret, out var error)", StringComparison.Ordinal);
        var @finally = save.IndexOf("finally", StringComparison.Ordinal);
        var clear = save.IndexOf("PluginSecretPasswordBox.Password = string.Empty;", @finally > 0 ? @finally : 0, StringComparison.Ordinal);
        Assert.True(read >= 0 && store > read && @finally > store && clear > @finally, $"read {read}, store {store}, finally {@finally}, clear {clear}");
        Assert.DoesNotMatch(new Regex(@"_[a-zA-Z]*\s*=\s*PluginSecretPasswordBox\.Password"), plugins);
        Assert.Contains("PluginSecretCancel_Click(object sender, RoutedEventArgs e) => HidePluginSecretEditor();", plugins);
        Assert.Contains("PluginSecretPasswordBox.Password = string.Empty", ExtractBody(plugins, "private void HidePluginSecretEditor("));
    }

    [Fact]
    public void S3_PluginSecrets_AreDpapiProtected_AndOnlyTheStoreNamesTheFile()
    {
        var store = Service("ProtectedFilePluginSecretStore.cs");
        Assert.Contains("MDPLGSEC1", store);
        Assert.Contains("IAiDataProtector", store);
        Assert.Contains("\"plugin-secrets.dat\"", store);

        foreach (var file in Directory.GetFiles(AppFolder, "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file) || Path.GetFileName(file) == "ProtectedFilePluginSecretStore.cs") continue;
            Assert.DoesNotContain("\"plugin-secrets.dat", File.ReadAllText(file));
        }

        foreach (var file in new[] { "PluginSettingsService.cs", "PluginStateStore.cs", "PluginStorageService.cs" })
        {
            Assert.DoesNotMatch(new Regex(@"""[^""\r\n]*(Secret|Token|Password)[^""\r\n]*"""), Service(file));
        }
    }

    [Fact]
    public void S4_ZipInstaller_ValidatesEveryEntry()
    {
        foreach (var file in Directory.GetFiles(ServicesFolder, "Plugin*.cs"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("ExtractToDirectory", text);
            Assert.DoesNotContain("ExtractToFile", text);
        }

        var zip = Service("PluginZipInstaller.cs");
        Assert.Contains("Path.GetFullPath(", zip);
        Assert.Contains("0xA000", zip);
        Assert.Contains("ExternalAttributes", zip);
        Assert.Contains("MaxCompressionRatio", zip);
        Assert.Matches(new Regex(@"StartsWith\([^;]*fullRoot|IsInside\w*\(|IsStrictlyInside\w*\("), zip);
    }

    [Fact]
    public void S5_Sidecar_NoShell_ArgumentList_ScrubbedEnv_JobObject()
    {
        var host = Service("SidecarProcessHost.cs");
        Assert.Contains("UseShellExecute = false", host);
        Assert.Contains("ArgumentList.Add(", host);
        Assert.Contains("Environment.Clear()", host);
        Assert.DoesNotMatch(new Regex(@"\.Arguments\s*="), host);
        Assert.DoesNotContain("UseShellExecute = true", host);
        Assert.Contains("JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE", Service("SidecarJobObject.cs"));
    }

    [Fact]
    public void S6_ProcessStart_OnlyInTwoFiles_AndLaunchUriIsGuarded()
    {
        // Services + the v1.9 partials; GitWorkspaceStatusService (v1.7 git status) predates v1.9
        var allowed = new[] { "SidecarProcessHost.cs", "DrawioDesktopLauncher.cs", "GitWorkspaceStatusService.cs" };
        var files = Directory.GetFiles(ServicesFolder, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildOutput(f))
            .Concat(V190Partials.Select(p => Path.Combine(AppFolder, p)));
        var starters = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            if (text.Contains("Process.Start(", StringComparison.Ordinal)) starters.Add(name);
            Assert.DoesNotContain("UseShellExecute = true", text);
            if (name != "DrawioDesktopLauncher.cs") Assert.DoesNotContain("LaunchUriAsync", text);
        }
        Assert.True(starters.All(allowed.Contains), "Process.Start outside the allowlist: " + string.Join(", ", starters.Except(allowed)));
        Assert.Contains("SidecarProcessHost.cs", starters);
        Assert.Contains("DrawioDesktopLauncher.cs", starters);

        var launcher = Service("DrawioDesktopLauncher.cs");
        Assert.Contains("UseShellExecute = false", launcher);
        Assert.Contains("ArgumentList.Add(", launcher);
        Assert.DoesNotMatch(new Regex(@"\.Arguments\s*="), launcher);

        foreach (var partial in V190Partials)
        {
            var text = Source(partial);
            Assert.DoesNotContain("LaunchUriAsync", text);
            var code = Regex.Replace(text, @"^\s*//.*$", string.Empty, RegexOptions.Multiline);
            var launchFile = Regex.Matches(code, @"Launcher\.LaunchFileAsync\(").Count;
            Assert.Equal(partial == "MainWindow.Drawio.cs" ? 1 : 0, launchFile);
        }
        // The one file launch: draw.io Desktop isn't installed, so the Windows app picker opens the bridge file
        var picker = ExtractBody(Source("MainWindow.Drawio.cs"), "private async Task LaunchDrawioWithPickerAsync(");
        Assert.Contains("Launcher.LaunchFileAsync(file, new Windows.System.LauncherOptions { DisplayApplicationPicker = true })", picker);

        // draw.io web links are gated by DrawioWebLink.IsAllowed; the Store link is ms-windows-store: only
        var launchWeb = ExtractBody(Source("MainWindow.Drawio.cs"), "public bool LaunchWeb(");
        var gate = launchWeb.IndexOf("DrawioWebLink.IsAllowed(uri)", StringComparison.Ordinal);
        var launch = launchWeb.IndexOf("LaunchUrlAsync(", StringComparison.Ordinal);
        Assert.True(gate >= 0 && launch > gate, $"gate {gate}, launch {launch}");

        var update = Source("MainWindow.AppUpdate.cs");
        Assert.Matches(new Regex(@"StoreUpdatesUri\s*=\s*""ms-windows-store:"), update);
        Assert.Contains("LaunchUriAsync(new Uri(StoreUpdatesUri))", update);
        foreach (var file in Directory.GetFiles(AppFolder, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildOutput(f)))
        {
            var name = Path.GetFileName(file);
            if (name is "MainWindow.AppUpdate.cs" or "DistributionPolicy.cs") continue;
            Assert.DoesNotContain("ms-windows-store:", File.ReadAllText(file));
        }
    }

    [Fact]
    public void S7_DrawioXml_ProhibitsDtd_AndResolver()
    {
        var reader = Service("DrawioXmlReader.cs");
        Assert.Contains("DtdProcessing.Prohibit", reader);
        Assert.Contains("XmlResolver = null", reader);
        foreach (var file in Directory.GetFiles(ServicesFolder, "Drawio*.cs"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("XDocument.Load(", text);
            Assert.DoesNotContain("XmlDocument.Load(", text);
            Assert.DoesNotContain(".LoadXml(", text);
            Assert.DoesNotContain("DtdProcessing.Parse", text);
        }
    }

    [Fact]
    public void S8_SidecarsAreGatedByDistributionPolicy()
    {
        var init = ExtractBody(Source("MainWindow.Plugins.cs"), "private void InitializePlugins(");
        Assert.Matches(new Regex(@"SidecarHostFactory\.Create\(\s*DistributionPolicy\.Current\s*,"), init);
        Assert.Contains("PluginTierPolicy", Service("PluginInstallService.cs"));
        Assert.Contains("DistributionPolicy", Service("SidecarHostFactory.cs"));
    }

    [Fact]
    public void S9_GitIgnore_CoversPluginStateAndSecrets()
    {
        var gitignore = File.ReadAllText(Path.Combine(RepoRoot, ".gitignore"));
        foreach (var entry in new[] { "**/plugin-secrets.dat", "**/plugin-secrets.dat.*", "**/plugins-state.json", "**/plugin-data/" })
        {
            Assert.Contains(entry, gitignore);
        }
        // v1.8 entries stay
        Assert.Contains("publish-secrets.dat", gitignore);
        Assert.Contains("publish-targets.json", gitignore);
    }

    [Fact]
    public void S10_WebMessages_FromOtherSources_AreDropped()
    {
        var webView = Source("MainWindow.WebView.cs");
        var received = ExtractBody(webView, "private void CoreWebView2_WebMessageReceived(");
        var check = received.IndexOf("IsRendererMessageSource(e)", StringComparison.Ordinal);
        var parse = received.IndexOf("WebMessageParser.TryParse", StringComparison.Ordinal);
        Assert.True(check >= 0 && parse > check, $"source check {check}, parse {parse}");
        Assert.Contains("e.Source", ExtractBody(webView, "private static bool IsRendererMessageSource("));

        Assert.Contains("FrameNavigationStarting += PreviewBrowser_FrameNavigationStarting", webView);
        var frame = ExtractBody(webView, "private void PreviewBrowser_FrameNavigationStarting(");
        var srcdoc = frame.IndexOf("\"about:srcdoc\"", StringComparison.Ordinal);
        var blank = frame.IndexOf("\"about:blank\"", StringComparison.Ordinal);
        var cancel = frame.IndexOf("Cancel = true", StringComparison.Ordinal);
        Assert.True(srcdoc >= 0 && blank >= 0 && cancel > srcdoc && cancel > blank, $"srcdoc {srcdoc}, blank {blank}, cancel {cancel}");
    }

    // ---------- W1–W15: C# wiring ----------

    [Theory]
    [InlineData("case WebMessageTypes.PluginRuntimeReady:")]
    [InlineData("case WebMessageTypes.PluginActivated:")]
    [InlineData("case WebMessageTypes.PluginActivationFailed:")]
    [InlineData("case WebMessageTypes.PluginResult:")]
    [InlineData("case WebMessageTypes.PluginHostRequest:")]
    [InlineData("case WebMessageTypes.PluginFault:")]
    [InlineData("case WebMessageTypes.PluginLog:")]
    [InlineData("case WebMessageTypes.PluginOverlayState:")]
    public void W1_WebView_DispatchesV190Messages(string fragment)
    {
        var webView = Source("MainWindow.WebView.cs");
        var at = webView.IndexOf(fragment, StringComparison.Ordinal);
        Assert.True(at >= 0, fragment);
        var handler = webView.IndexOf("HandlePluginWebMessage(message, _lastWebMessageJson);", at, StringComparison.Ordinal);
        var nextBreak = webView.IndexOf("break;", at, StringComparison.Ordinal);
        Assert.True(handler > at && nextBreak > handler, $"{fragment} falls through to HandlePluginWebMessage");
    }

    [Fact]
    public void W1_ReadyFlag_IsStillSetOnce_AndTheRawJsonIsKeptForThePluginReaders()
    {
        var webView = Source("MainWindow.WebView.cs");
        Assert.Equal(1, Regex.Matches(webView, @"_isWebViewReady = true").Count);
        Assert.Contains("if (_isWebViewReady) return;", webView);

        var received = ExtractBody(webView, "private void CoreWebView2_WebMessageReceived(");
        var keep = received.IndexOf("_lastWebMessageJson = json;", StringComparison.Ordinal);
        var handle = received.IndexOf("HandleWebMessage(message);", StringComparison.Ordinal);
        Assert.True(keep >= 0 && handle > keep, $"keep {keep}, handle {handle}");
    }

    [Fact]
    public void W1_WebView_UsesTheFactoryAndTheRuntimePolicy()
    {
        var webView = Source("MainWindow.WebView.cs");
        Assert.Contains("WebView2EnvironmentFactory.CreateAsync()", webView);
        Assert.Contains("ResolveMermaidScript(allowUserData: DistributionPolicy.Current.AllowsMermaidRuntimeUpdates)", webView);
    }

    [Fact]
    public void W2_PreviewKeyDown_CallsV190KeysAfterV180Keys()
    {
        var keyDown = ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_PreviewKeyDown(");
        var v180 = keyDown.IndexOf("TryHandleV180Key(e)", StringComparison.Ordinal);
        var v190 = keyDown.IndexOf("TryHandleV190Key(e)", StringComparison.Ordinal);
        var tabCycle = keyDown.IndexOf("TryHandleTabCycleKey(e)", StringComparison.Ordinal);
        Assert.True(v180 >= 0 && v190 > v180 && tabCycle > v190, $"V180 {v180}, V190 {v190}, tab cycle {tabCycle}");

        var v190Key = ExtractBody(Source("MainWindow.CommandPalette.cs"), "private bool TryHandleV190Key(");
        foreach (var fragment in new[] { "VirtualKey.P", "VirtualKey.X", "VirtualKey.Control", "VirtualKey.Shift", "IsContentDialogOpen()", "_presentation.IsActive", "OpenPluginManagerAsync()" })
        {
            Assert.Contains(fragment, v190Key);
        }
    }

    [Fact]
    public void W3_HostRequests_AreValidated_AndWritesAreOneUndoableEdit()
    {
        var plugins = Source("MainWindow.Plugins.cs");
        var execute = ExtractBody(plugins, "private async Task<PluginHostOutcome> ExecutePluginHostRequestAsync(");
        var validate = execute.IndexOf("PluginHostRequestValidator.Validate(", StringComparison.Ordinal);
        Assert.True(validate >= 0, "ExecutePluginHostRequestAsync validates the request");
        var dispatch = execute.IndexOf("switch", validate, StringComparison.Ordinal);
        Assert.True(dispatch > validate, "Validation comes before the dispatch");

        foreach (Match m in Regex.Matches(plugins, @"TryApplySourceEdit\("))
        {
            var line = plugins.Substring(plugins.LastIndexOf('\n', m.Index) + 1);
            line = line.Substring(0, line.IndexOf('\n'));
            Assert.Contains("MermaidSourceEditService.MatchesExpected(", line);
        }
        Assert.True(Regex.Matches(plugins, @"TryApplySourceEdit\(").Count >= 2, "Plugin writes go through TryApplySourceEdit(");
    }

    [Fact]
    public void W4_DrawioImport_OpensANewTab_AndReimportIsUndoable()
    {
        var drawio = Source("MainWindow.Drawio.cs");
        Assert.Contains("OpenDrawioResultInNewTabAsync(", ExtractBody(drawio, "private async Task ImportDrawioFileAsync("));
        Assert.Contains("OpenSourceInNewTabAsync(", ExtractBody(drawio, "private async Task OpenDrawioResultInNewTabAsync("));

        var replace = ExtractBody(drawio, "public bool TryReplaceBlock(");
        var matches = replace.IndexOf("MermaidSourceEditService.MatchesExpected(", StringComparison.Ordinal);
        var apply = replace.IndexOf("TryApplySourceEdit(", StringComparison.Ordinal);
        Assert.True(matches >= 0 && apply > matches, $"MatchesExpected {matches}, TryApplySourceEdit {apply}");

        var host = Service("DrawioHostService.cs");
        Assert.Contains("TryReplaceBlock(", ExtractBody(host, "private DrawioHostResponse Reimport("));
        Assert.DoesNotContain("File.WriteAllText", drawio.Substring(drawio.IndexOf("public bool TryReplaceBlock(", StringComparison.Ordinal)).Split("public void OpenNewTab(")[0]);
    }

    [Fact]
    public void W5_App_RegistersTheV190Services()
    {
        var app = Source("App.xaml.cs");
        foreach (var service in new[]
                 {
                     "PluginSettingsService", "PluginStateStore", "IPluginSecretStore", "PluginStorageService", "PluginRegistry",
                     "PluginRuntimeCoordinator", "CommandPaletteService"
                 })
        {
            Assert.Matches(new Regex(@"AddSingleton[^;]*\b" + service + @"\b"), app);
        }
        Assert.Contains("PackageIdentity.DescribeEdition(", app);
    }

    [Fact]
    public void W6_ShortcutCatalog_HasTheV190Gestures_WithoutConflicts()
    {
        Assert.Empty(ShortcutCatalog.FindWindowConflicts());
        Assert.Equal("Ctrl+Shift+P", ShortcutCatalog.FindWindowShortcut("View.CommandPalette")?.Gesture);
        Assert.Equal("Ctrl+Shift+X", ShortcutCatalog.FindWindowShortcut("Tools.PluginManager")?.Gesture);

        // v1.8 / v1.7 gestures unchanged
        Assert.Equal("Ctrl+Shift+L", ShortcutCatalog.FindWindowShortcut("View.StyleInspector")?.Gesture);
        Assert.Equal("Ctrl+Shift+K", ShortcutCatalog.FindWindowShortcut("View.IconPacks")?.Gesture);
        Assert.Equal("Ctrl+Shift+U", ShortcutCatalog.FindWindowShortcut("File.PublishSync")?.Gesture);
        Assert.Equal("Ctrl+Shift+H", ShortcutCatalog.FindWindowShortcut("Tools.LanCoEdit")?.Gesture);
        Assert.Equal("Ctrl+Shift+A", ShortcutCatalog.FindWindowShortcut("Tools.AiCopilot")?.Gesture);
        Assert.Equal("Ctrl+Shift+E", ShortcutCatalog.FindWindowShortcut("File.ExportPdf")?.Gesture);
    }

    [Fact]
    public void W7_SessionJson_GainsNothing()
    {
        var properties = typeof(SessionState).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        Assert.Equal(6, properties.Length);
        Assert.Equal(1, SessionState.CurrentVersion);
    }

    [Fact]
    public void W8_CleanupStopsPlugins_AfterCoEdit()
    {
        var cleanup = ExtractBody(Source("MainWindow.xaml.cs"), "private void CleanupOnClose(");
        var coEdit = cleanup.IndexOf("StopCoEditOnClose();", StringComparison.Ordinal);
        var plugins = cleanup.IndexOf("CleanupPlugins();", StringComparison.Ordinal);
        var drawio = cleanup.IndexOf("CleanupDrawio();", StringComparison.Ordinal);
        Assert.True(coEdit >= 0 && plugins > coEdit && drawio > plugins, $"co-edit {coEdit}, plugins {plugins}, drawio {drawio}");

        var body = ExtractBody(Source("MainWindow.Plugins.cs"), "private void CleanupPlugins(");
        var kill = body.IndexOf("_sidecarHost.KillAll()", StringComparison.Ordinal);
        var dispose = body.IndexOf("_sidecarHost.Dispose()", StringComparison.Ordinal);
        Assert.True(kill >= 0 && dispose > kill, $"KillAll {kill}, Dispose {dispose}");
        Assert.Contains("UnloadWebPlugin(", body);
    }

    [Fact]
    public void W9_StorePolicy_GatesUpdaters()
    {
        var update = Source("MainWindow.AppUpdate.cs");
        var startup = ExtractBody(update, "private async Task CheckForAppUpdatesOnStartupAsync(");
        var delay = startup.IndexOf("await Task.Delay(AppUpdateStartupDelay);", StringComparison.Ordinal);
        var gate = startup.IndexOf("AllowsInAppAppUpdates", StringComparison.Ordinal);
        Assert.True(delay >= 0 && gate > delay, $"delay {delay}, gate {gate}");

        var menus = ExtractBody(update, "private void ApplyDistributionPolicyToUpdateMenus(");
        Assert.Contains("StoreUpdatesMenuItem.Visibility", menus);
        Assert.Contains("CheckAppUpdatesMenuItem.Visibility", menus);
        Assert.Contains("AllowsInAppAppUpdates", menus);

        var export = Source("MainWindow.Export.cs");
        var mermaid = ExtractBody(export, "private async Task CheckForMermaidUpdatesAsync(");
        var mermaidDelay = mermaid.IndexOf("await Task.Delay(TimeSpan.FromSeconds(5));", StringComparison.Ordinal);
        var mermaidGate = mermaid.IndexOf("AllowsMermaidRuntimeUpdates", StringComparison.Ordinal);
        var check = mermaid.IndexOf("ThrottledCheckForUpdatesAsync", StringComparison.Ordinal);
        Assert.True(mermaidDelay >= 0 && mermaidGate > mermaidDelay && check > mermaidGate, $"delay {mermaidDelay}, gate {mermaidGate}, check {check}");
        // The v1.x source-scan contract: nothing before the delay mentions CheckForUpdatesAsync
        Assert.DoesNotContain("CheckForUpdatesAsync", mermaid.Substring(0, mermaidDelay));

        Assert.Contains("EditionLabel", ExtractBody(export, "private async Task ShowAboutDialogAsync("));
    }

    [Fact]
    public void W10_NoNewPackageReferences()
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
        foreach (var banned in new[] { "ProtectedData", "RateLimiting", "Jint", "ClearScript", "NJsonSchema", "SharpZipLib" })
        {
            Assert.DoesNotContain(banned, project);
        }

        var tests = File.ReadAllText(FindRepoFile("MermaidDiagramApp.Tests", "MermaidDiagramApp.Tests.csproj"));
        var testPackages = Regex.Matches(tests, @"<PackageReference Include=""([^""]+)""").Select(m => m.Groups[1].Value).OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "coverlet.collector", "FsCheck.Xunit", "Microsoft.NET.Test.Sdk", "Moq", "xunit", "xunit.runner.visualstudio" }
            .OrderBy(p => p, StringComparer.Ordinal), testPackages);
    }

    [Fact]
    public void W11_V140BatchLiteral_StillInRunCliExportAsync()
    {
        Assert.Contains("new BatchExportService(exporter).ExportAsync(request, progress)", Source("App.CliExport.cs"));
    }

    [Fact]
    public void W12_V190Services_UseSystemMath()
    {
        // A MermaidDiagramApp.Services.Math namespace shadows System.Math inside the Services namespace
        var offending = V190Services.Select(f => (Name: f, Text: Service(f)))
            .Concat(V190Partials.Select(p => (Name: p, Text: Source(p))))
            .Where(f => Regex.IsMatch(f.Text, @"[^.\w]Math\."))
            .Select(f => f.Name)
            .ToList();
        Assert.True(offending.Count == 0, "Use System.Math.* in: " + string.Join(", ", offending));
    }

    [Theory]
    [MemberData(nameof(V190ServiceFiles))]
    public void W13_V190Services_HaveNoWinRtOutsideTheSeams(string file)
    {
        Assert.True(File.Exists(Path.Combine(ServicesFolder, file)), file);
        if (WinRtSeams.Contains(file)) return;
        Assert.DoesNotMatch(new Regex(@"\b(Windows\.Storage|Windows\.ApplicationModel|Microsoft\.UI|Microsoft\.Web\.WebView2)\b"), Service(file));
    }

    public static IEnumerable<object[]> V190ServiceFiles() => V190Services.Select(f => new object[] { f });

    [Fact]
    public void W14_WebView2Environments_ComeFromTheFactory()
    {
        var creators = new List<string>();
        foreach (var file in Directory.GetFiles(AppFolder, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildOutput(f)))
        {
            if (Regex.IsMatch(File.ReadAllText(file), @"CoreWebView2Environment\.(CreateAsync|CreateWithOptionsAsync)\(")) creators.Add(Path.GetFileName(file));
        }
        Assert.Equal(new[] { "WebView2EnvironmentFactory.cs" }, creators);
    }

    [Fact]
    public void W15_BundledPlugins_AreCopiedToOutput()
    {
        var project = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        Assert.Matches(new Regex(@"<Content Include=""bundled-plugins\\\*\*"">\s*<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>"), project);
        Assert.Matches(new Regex(@"<Content Include=""Assets\\plugin-manifest\.schema\.json"">\s*<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>"), project);
        Assert.True(File.Exists(Path.Combine(AppFolder, "bundled-plugins", "drawio-interop", "plugin.json")));
        Assert.True(File.Exists(Path.Combine(AppFolder, "Assets", "plugin-manifest.schema.json")));
    }

    [Fact]
    public void Lifecycle_LoadedInitializesPlugins_AfterV180Features()
    {
        var loaded = ExtractBody(Source("MainWindow.xaml.cs"), "MainWindow_Loaded(");
        var coEdit = loaded.IndexOf("InitializeCoEditAndSnapshot();", StringComparison.Ordinal);
        var plugins = loaded.IndexOf("InitializePlugins();", StringComparison.Ordinal);
        var palette = loaded.IndexOf("InitializeCommandPaletteAndDrawio();", StringComparison.Ordinal);
        Assert.True(coEdit >= 0 && plugins > coEdit && palette > plugins, $"co-edit {coEdit}, plugins {plugins}, palette {palette}");
    }

    // ---------- R1–R5: renderer ----------

    [Theory]
    [InlineData("window.mddPlugins")]
    [InlineData("getDiagramLayoutAt")]
    [InlineData("pluginRuntimeReady")]
    [InlineData("'pluginHostRequest'")]
    [InlineData("mdd-plugin-hosts")]
    [InlineData("isCommandPalette")]
    [InlineData("isPluginManager")]
    [InlineData("mdd-plugin-overlay")]
    [InlineData("// v1.9 plugin runtime: BEGIN")]
    [InlineData("// v1.9 plugin runtime: END")]
    public void R1_Renderer_HasV190Hooks(string fragment)
    {
        Assert.Contains(fragment, Renderer);
    }

    [Fact]
    public void R2_EarlierRendererContracts_StillHold()
    {
        var renderer = Renderer;
        var loadLibraries = ExtractBody(renderer, "function loadLibraries");
        Assert.Contains("Promise.all", loadLibraries);
        Assert.DoesNotContain("await loadScript(", loadLibraries);
        foreach (var contract in new[]
                 {
                     "katex.min.js", "katex.min.css", "texmath.min.js", "markdown-it-texmath", "window.md.use(texmath", "engine: katex",
                     "copyPng", "copySvg", "jumpToLine", "diagramError", "workspaceNavigateLink", "aiFixRequest", "data-canvas-flowchart",
                     "window.setCanvasEdit", "window.canvasEditResult", "window.open = function", "window.setDrillTrail",
                     "window.setDrillBadgesVisible", "window.setStyleTarget", "window.setPeerCursors", "window.getDiagramSvgAt",
                     "applyIconOverlays", "'drillRequest'", "'createSubDiagramRequest'"
                 })
        {
            Assert.Contains(contract, renderer);
        }
        Assert.DoesNotContain("Markdig", renderer);
    }

    [Fact]
    public void R3_NewRendererCss_UsesTokensOnly_AndTokensExistForBothThemes()
    {
        var renderer = Renderer;
        var styleStart = renderer.IndexOf("<style>", StringComparison.Ordinal);
        var styleEnd = renderer.IndexOf("</style>", styleStart, StringComparison.Ordinal);
        var css = renderer.Substring(styleStart, styleEnd - styleStart);

        var prefixes = new[] { "#mdd-plugin-hosts", ".mdd-plugin-overlay", ".mdd-plugin-outline", ".mdd-plugin-badge" };
        var rules = Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}")
            .Where(m => m.Groups[1].Value.Contains("mdd-plugin", StringComparison.Ordinal))
            .ToList();
        foreach (var prefix in prefixes)
        {
            Assert.True(rules.Any(r => r.Groups[1].Value.Contains(prefix, StringComparison.Ordinal)), $"No CSS rule for {prefix}");
        }
        foreach (var rule in rules)
        {
            var declarations = rule.Groups[2].Value;
            Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{3,8}\b"), declarations);
            Assert.DoesNotMatch(new Regex(@"\b(rgba?|hsla?)\("), declarations);
            Assert.DoesNotMatch(new Regex(@":\s*(white|black|red|green|blue|gray|grey)\b", RegexOptions.IgnoreCase), declarations);
        }

        var body = ExtractCssBlock(renderer, "        body {");
        var light = ExtractCssBlock(renderer, "        body.light-theme {");
        foreach (var token in new[]
                 {
                     "--mdd-plugin-badge-info-bg:", "--mdd-plugin-badge-warn-bg:", "--mdd-plugin-badge-error-bg:",
                     "--mdd-plugin-badge-success-bg:", "--mdd-plugin-badge-fg:", "--mdd-plugin-outline:"
                 })
        {
            Assert.Contains(token, body);
            Assert.Contains(token, light);
        }
        // #bf8700 fails 4.5:1 with white text; the light warn badge is the darker #9a6700
        Assert.Contains("--mdd-plugin-badge-warn-bg: #9a6700;", light);
    }

    [Fact]
    public void R4_PluginRuntime_NeverUsesInnerHtml_AndCopiesStripOverlays()
    {
        var runtime = PluginRuntimeSection();
        foreach (var sink in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write" })
        {
            Assert.DoesNotContain(sink, runtime);
        }

        var strip = ExtractBody(Renderer, "function stripCanvasDecorations");
        Assert.Contains(".mdd-plugin-overlay", strip);
        Assert.Contains("mdd-drill-layer", strip);
    }

    [Fact]
    public void R5_PluginSandbox_Literals()
    {
        var renderer = Renderer;
        var runtime = PluginRuntimeSection();
        Assert.Contains("'sandbox', 'allow-scripts'", runtime);
        Assert.DoesNotContain("allow-same-origin", renderer);
        foreach (var csp in new[] { "default-src 'none'", "connect-src 'none'", "worker-src blob:" })
        {
            Assert.Contains(csp, runtime);
        }
        Assert.Contains("crypto.getRandomValues(", runtime);
        Assert.Contains("iframe.remove()", runtime);
        Assert.Contains("iframe.srcdoc", runtime);
    }

    // ---------- V1: version ----------

    [Fact]
    public void V1_VersionIs190_Everywhere()
    {
        var project = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        Assert.Contains("<Version>1.9.0</Version>", project);
        Assert.Contains("<AssemblyVersion>1.9.0.0</AssemblyVersion>", project);
        Assert.Contains("<FileVersion>1.9.0.0</FileVersion>", project);
        Assert.Matches(new Regex(@"<Identity\b[^>]*Version=""1\.9\.0\.0"""), File.ReadAllText(FindRepoFile("MermaidDiagramApp", "Package.appxmanifest")));
        Assert.Contains("#define MyAppVersion \"1.9.0\"", File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss")));
        Assert.Equal("1.9.0", AppUpdateService.FallbackCurrentVersion);
        Assert.Contains("private const string DefaultAppVersion = \"1.9.0\";", Service("CommentableHtmlSnapshotService.cs"));

        Assert.Contains("What's new in 1.9.0", File.ReadAllText(FindRepoFile(string.Empty, "readme.md")));
        var guide = File.ReadAllText(FindRepoFile("docs", "USER_GUIDE.md"));
        foreach (var literal in new[]
                 {
                     "## 19. New in Version 1.9.0", "`Ctrl+Shift+P`", "`Ctrl+Shift+X`", "plugins-state.json", "plugin-secrets.dat",
                     ".drawio.svg", "Microsoft Store edition"
                 })
        {
            Assert.Contains(literal, guide);
        }
    }

    // ---------- Helpers ----------

    private static string PluginRuntimeSection()
    {
        var renderer = Renderer;
        var begin = renderer.IndexOf("// v1.9 plugin runtime: BEGIN", StringComparison.Ordinal);
        var end = renderer.IndexOf("// v1.9 plugin runtime: END", StringComparison.Ordinal);
        Assert.True(begin >= 0 && end > begin, $"runtime markers: begin {begin}, end {end}");
        return renderer.Substring(begin, end - begin);
    }

    /// <summary>
    /// Replaces string literals by nothing, keeping the holes of interpolated strings, so a logger message may say
    /// "secret" while an argument may not pass a secret-named value.
    /// </summary>
    private static string StripStringLiterals(string code) =>
        Regex.Replace(code, @"\$?@?""(?:[^""\\\r\n]|\\.)*""", m => m.Value.StartsWith("$", StringComparison.Ordinal)
            ? string.Join(" ", Regex.Matches(m.Value, @"\{([^{}]*)\}").Select(h => h.Groups[1].Value))
            : string.Empty);

    private static bool IsBuildOutput(string file)
    {
        var sep = Path.DirectorySeparatorChar;
        return file.Contains($"{sep}obj{sep}", StringComparison.Ordinal) || file.Contains($"{sep}bin{sep}", StringComparison.Ordinal)
               || file.Contains("/obj/", StringComparison.Ordinal) || file.Contains("\\obj\\", StringComparison.Ordinal)
               || file.Contains("/bin/", StringComparison.Ordinal) || file.Contains("\\bin\\", StringComparison.Ordinal);
    }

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

    /// <summary>Start tag (from '&lt;' to '&gt;') of the element with the given x:Name.</summary>
    private static string StartTag(string xaml, string name)
    {
        var at = xaml.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
        Assert.True(at >= 0, $"x:Name=\"{name}\" not found");
        var open = xaml.LastIndexOf('<', at);
        var close = xaml.IndexOf('>', at);
        return xaml.Substring(open, close - open + 1);
    }

    /// <summary>Whole element (start tag through matching end tag) with the given x:Name.</summary>
    private static string ElementByName(string xaml, string name)
    {
        var tag = StartTag(xaml, name);
        if (tag.EndsWith("/>", StringComparison.Ordinal)) return tag;
        var tagName = Regex.Match(tag, @"^<([\w:.]+)").Groups[1].Value;
        var start = xaml.IndexOf(tag, StringComparison.Ordinal);
        return ExtractElement(xaml.Substring(start), tag, tagName);
    }

    /// <summary>Text between the parenthesis at <paramref name="openParen"/> and its matching close.</summary>
    private static string CallArguments(string text, int openParen)
    {
        var depth = 0;
        for (var i = openParen; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth == 0) return text.Substring(openParen + 1, i - openParen - 1);
        }
        return text.Substring(openParen + 1);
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
