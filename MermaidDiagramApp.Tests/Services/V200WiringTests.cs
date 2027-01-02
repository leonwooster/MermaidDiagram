using System.Text.RegularExpressions;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source, XAML, App and the preview page to check that
/// the v2.0.0 features are wired end to end: AI Copilot v2 (streaming, LM Studio / Offline, per-hunk review, refactor
/// presets), the codebase &amp; OpenAPI importer with one-click refresh, animated walkthroughs (Alt+F5, exports,
/// presentation notes/fragments), the plugin marketplace with the PlantUML and cloud-icons bundled plugins, and hybrid
/// canvas editing (inline labels, context menu, drag to subgraph, per-tab journal). They also keep the WinUI rules the
/// Linux stub build can't catch (no converters in MainWindow.xaml, typed DataTemplates, theme tokens only), the
/// security wiring and the version sync points. Paths use Path.Combine, so the suite runs the same on Windows and Linux.
/// </summary>
public class V200WiringTests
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

    private static readonly string[] V200Partials =
    {
        "MainWindow.AiStreaming.cs", "MainWindow.CodeImport.cs", "MainWindow.Walkthrough.cs", "MainWindow.Marketplace.cs",
        "MainWindow.CanvasHybrid.cs", "MainWindow.PlantUml.cs"
    };

    /// <summary>Every Pass 1 service file of spec §9.2.</summary>
    private static readonly string[] V200Services =
    {
        "AiDiffHunkService.cs", "AiProviderUi.cs", "AiStreamParsers.cs", "CanvasEditJournal.cs", "CodebaseProjectParsers.cs",
        "CodebaseRefreshService.cs", "FlowchartSubgraphIndex.cs", "HybridCanvasWebMessages.cs", "IAiStreamingProviderClient.cs",
        "ImportMetadataService.cs", "MarketplaceCatalogService.cs", "MarketplaceInstallVerifier.cs", "MarketplacePackageDownloader.cs",
        "MarketplaceRegistryClient.cs", "MarketplaceRegistryParser.cs", "MermaidLabelEditService.cs", "MermaidLayoutCleanup.cs",
        "MermaidSourcePatcher.cs", "MermaidStateCanvasEditService.cs", "MermaidSubgraphEditService.cs", "MermaidToPlantUmlConverter.cs",
        "MiniYamlReader.cs", "OfflineAiProviderClient.cs", "OfflineDiagramSketcher.cs", "OpenApiMermaidEmitter.cs", "OpenApiModelReader.cs",
        "PlantUmlDetector.cs", "PlantUmlHostService.cs", "PlantUmlLexer.cs", "PlantUmlToMermaidConverter.cs",
        "SingleFileCodebaseFileSource.cs", "SlideNotesExtractor.cs", "WalkthroughAutoStepper.cs", "WalkthroughController.cs",
        "WalkthroughDirectiveParser.cs", "WalkthroughDirectiveWriter.cs", "WalkthroughHtmlBuilder.cs", "WalkthroughPlayerAssets.cs",
        "WalkthroughPngPlanner.cs", "WalkthroughWebMessages.cs"
    };

    /// <summary>Element types that are interactive (or announce something) and so need an AutomationProperties.Name.</summary>
    private static readonly string[] NamedControlTypes =
    {
        "Button", "HyperlinkButton", "ToggleSwitch", "ToggleButton", "DropDownButton", "MenuFlyoutItem", "MenuFlyoutSubItem",
        "ListView", "ItemsControl", "TextBox", "AutoSuggestBox", "PasswordBox", "ComboBox", "CheckBox", "RadioButton", "InfoBar",
        "ContentDialog", "Expander", "ScrollViewer", "NumberBox", "SelectorBar", "SelectorBarItem", "RadioButtons", "ProgressBar"
    };

    public static IEnumerable<object[]> NewElementNames() => new[]
    {
        // menus + toolbar (§2.2)
        "StartWalkthroughMenuItem", "RefreshImportedDiagramMenuItem", "GenerateWalkthroughStepsMenuItem", "AiActionsMenuSubItem",
        "AiGenerateMenuItem", "AiFixErrorMenuItem", "AiExplainMenuItem", "AiRefactorMenuItem", "AiCleanLayoutMenuItem",
        "ExportWalkthroughHtmlMenuItem", "ExportWalkthroughPngMenuItem", "ToolbarExportWalkthroughHtmlMenuItem",
        "ToolbarExportWalkthroughPngMenuItem",
        // AI Copilot v2 (§3.4–3.6)
        "AiStreamPreviewBorder", "AiStreamPreviewText", "AiUsageStatsText", "AiStreamToggle", "AiLocalServerHintText", "AiOfflineNoteText",
        "AiDiffViewSelector", "AiDiffUnifiedItem", "AiDiffSideBySideItem", "AiInlineSideBySideList", "AiHunkList",
        "AiApplySelectedHunksButton", "AiRefactorPresetComboBox",
        // importer (§4.6–4.7)
        "GenerateSourceFolderRadio", "GenerateSourceFileRadio", "GenerateEmbedMetadataCheckBox", "GenerateIncludeExternalCheckBox",
        "GenerateDetectedInputsText", "ImportRefreshInfoBar", "ImportRefreshInfoBarButton",
        // walkthrough export (§5.6)
        "WalkthroughExportDialog", "WalkthroughExportFormatRadio", "WalkthroughExportThemeComboBox", "WalkthroughExportIncludeNotesCheckBox",
        "WalkthroughExportScaleNumberBox", "WalkthroughExportProgressBar", "WalkthroughExportStatusText",
        // canvas (§6.8)
        "InspectorMoveToSubgraphDropDown", "InspectorMoveToSubgraphFlyout",
        // marketplace (§7.3)
        "PluginManagerTabSelector", "PluginManagerInstalledTab", "PluginManagerMarketplaceTab", "MarketplaceUpdatesBadge",
        "PluginInstalledPane", "PluginMarketplacePane", "MarketplaceSearchBox", "MarketplaceCategoryComboBox", "MarketplaceRefreshButton",
        "MarketplaceSourceText", "MarketplaceListView", "MarketplaceEmptyStateText", "MarketplaceDetailsPanel", "MarketplaceDetailsTitleText",
        "MarketplaceDetailsPublisherText", "MarketplaceVerifiedBadge", "MarketplaceDetailsDescriptionText", "MarketplacePermissionsList",
        "MarketplaceInstallButton", "MarketplaceUpdateButton", "MarketplaceHomepageButton", "MarketplaceInstallProgressBar",
        "MarketplaceStatusText", "MarketplaceStoreNoticeInfoBar"
    }.Select(name => new object[] { name });

    // ---------- X1–X8: XAML safety, names, handlers, menus, layout ----------

    [Fact]
    public void X1_Xaml_XBind_NeverUsesConverter()
    {
        Assert.DoesNotMatch(new Regex(@"\{x:Bind[^}]*Converter="), Xaml);
    }

    [Fact]
    public void X2_DataTemplates_UseOnlyPlainPathsOrStaticFunctionBindings_CS1503Guard()
    {
        var templates = DataTemplates(Xaml);
        Assert.True(templates.Count >= 43, $"Expected the v1.9 DataTemplates plus the v2.0 ones (≥ 43), got {templates.Count}");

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
            if (template.Contains("{x:Bind", StringComparison.Ordinal) && !template.Contains("x:DataType=", StringComparison.Ordinal))
            {
                problems.Add("x:Bind DataTemplate without x:DataType");
            }
        }

        Assert.True(problems.Count == 0,
            "x:Bind inside a MainWindow.xaml DataTemplate must be a plain path or a static function call with a declared x:DataType: " +
            string.Join(" | ", problems.Distinct()));
    }

    [Theory]
    [InlineData("viewmodels:MarketplaceListItem")]
    [InlineData("viewmodels:AiDiffHunkItem")]
    [InlineData("viewmodels:AiSideBySideRowItem")]
    [InlineData("viewmodels:PluginPermissionItem")]
    public void X2_V200ItemTemplates_DeclareTheirDataType(string dataType)
    {
        Assert.Contains(DataTemplates(Xaml), t => t.Contains($"x:DataType=\"{dataType}\"", StringComparison.Ordinal));
    }

    [Fact]
    public void X2_HunkCheckBox_IsTwoWay_AndMarketplaceTemplatesAreTyped()
    {
        var hunks = ElementByName(Xaml, "AiHunkList");
        Assert.Contains("x:DataType=\"viewmodels:AiDiffHunkItem\"", hunks);
        Assert.Matches(new Regex(@"IsChecked=""\{x:Bind IsAccepted, Mode=TwoWay\}"""), hunks);
        Assert.Contains("x:DataType=\"viewmodels:MarketplaceListItem\"", ElementByName(Xaml, "MarketplaceListView"));
        Assert.Contains("x:DataType=\"viewmodels:PluginPermissionItem\"", ElementByName(Xaml, "MarketplacePermissionsList"));
        Assert.Contains("x:DataType=\"viewmodels:AiSideBySideRowItem\"", ElementByName(Xaml, "AiInlineSideBySideList"));
    }

    [Fact]
    public void X3_V200Display_IsAPureStaticHelper()
    {
        var display = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Converters"), "V200Display.cs"));
        Assert.Contains("public static class V200Display", display);
        Assert.DoesNotContain("IValueConverter", display);
        foreach (var member in new[]
                 {
                     "MarketplaceStateLabel(", "MarketplaceActionText(", "CanInstall(", "CanUpdate(", "MatchesCategory(", "MatchesSearch(",
                     "UpdatesBadgeVisibility(", "SourceText("
                 })
        {
            Assert.Matches(new Regex(@"public static [\w?<>(),.\s]+ " + Regex.Escape(member)), display);
        }

        var usings = Regex.Matches(display, @"^using\s+([\w.]+)\s*;", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.All(usings.Where(u => u.StartsWith("Microsoft.UI", StringComparison.Ordinal)), u => Assert.Equal("Microsoft.UI.Xaml", u));
        Assert.DoesNotContain(usings, u => u.StartsWith("Windows.", StringComparison.Ordinal));
        var code = Regex.Replace(display, @"^\s*///.*$|//.*$", string.Empty, RegexOptions.Multiline);
        foreach (Match winUi in Regex.Matches(code, @"\b(DependencyObject|FrameworkElement|UIElement|Brush|SolidColorBrush|Thickness|GridLength)\b"))
        {
            Assert.Fail("V200Display uses a WinUI type other than Visibility: " + winUi.Value);
        }
        foreach (Match use in Regex.Matches(Xaml, @"[\w:]*V200Display\."))
        {
            Assert.True(use.Value.StartsWith("helpers:", StringComparison.Ordinal) || use.Value.StartsWith("converters:", StringComparison.Ordinal), use.Value);
        }
    }

    [Fact]
    public void X3_V200Items_ExtendTheObservableBase()
    {
        var items = Source(Path.Combine("ViewModels", "V200Items.cs"));
        Assert.Matches(new Regex(@"public (sealed )?class MarketplaceListItem\s*:\s*V180ObservableItem"), items);
        // AiDiffHunkItem came with Pass 1 (next to the other Copilot items)
        var ai = Source(Path.Combine("ViewModels", "AiCopilotItems.cs"));
        Assert.Matches(new Regex(@"public (sealed )?class AiDiffHunkItem\b"), ai);
        Assert.Matches(new Regex(@"public bool IsAccepted\b"), ai);
        foreach (var member in new[] { "Name", "Publisher", "Description", "VersionText", "StateLabel", "Monogram", "AccessibleName", "Listing" })
        {
            Assert.Matches(new Regex(@"public [\w?<>.]+ " + member + @"\b"), items);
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
    [InlineData("PluginMarketplacePane")]
    [InlineData("WalkthroughExportDialog")]
    [InlineData("AiStreamPreviewBorder")]
    [InlineData("ImportRefreshInfoBar")]
    [InlineData("PluginManagerTabSelector")]
    public void X4_NewXamlBlocks_UseThemeResourcesOnly(string name)
    {
        var block = ElementByName(Xaml, name);
        foreach (Match brush in Regex.Matches(block, @"\b(Background|Foreground|Fill|BorderBrush|Stroke)=""([^""]+)"""))
        {
            var value = brush.Groups[2].Value;
            var ok = value.StartsWith("{ThemeResource ", StringComparison.Ordinal)
                     || value.StartsWith("{StaticResource ", StringComparison.Ordinal) && value.Contains("Brush", StringComparison.Ordinal)
                     || value == "Transparent"
                     || Regex.IsMatch(value, @"^\{x:Bind\s+\w*Brush(\s*,\s*Mode=(OneTime|OneWay))?\}$");
            Assert.True(ok, $"{brush.Groups[1].Value}=\"{value}\" in {name} must be a ThemeResource token, Transparent or an item-VM Brush path");
        }
    }

    [Theory]
    [MemberData(nameof(NewElementNames))]
    public void X5_Xaml_DeclaresV200Element(string name)
    {
        Assert.Equal(1, Regex.Matches(Xaml, $"x:Name=\"{name}\"").Count);
    }

    [Fact]
    public void X5_NewControls_HaveAutomationNames_AndLiveText()
    {
        var xaml = Xaml;
        var names = NewElementNames().Select(n => (string)n[0]).ToList();
        Assert.True(names.Count >= 60, $"expected at least 60 v2.0 names, got {names.Count}");

        var missing = new List<string>();
        foreach (var name in names)
        {
            var tag = StartTag(xaml, name);
            var type = Regex.Match(tag, @"^<([\w:.]+)").Groups[1].Value;
            if (type.Contains(':', StringComparison.Ordinal)) type = type[(type.IndexOf(':') + 1)..];
            if (!NamedControlTypes.Contains(type)) continue;
            if (!tag.Contains("AutomationProperties.Name=", StringComparison.Ordinal)) missing.Add(name);
        }
        Assert.True(missing.Count == 0, "Missing AutomationProperties.Name: " + string.Join(", ", missing));

        foreach (var name in new[] { "AiUsageStatsText", "GenerateDetectedInputsText", "WalkthroughExportStatusText", "MarketplaceStatusText", "MarketplaceSourceText" })
        {
            Assert.Contains("AutomationProperties.LiveSetting=\"Polite\"", StartTag(xaml, name));
        }
        // The stream preview changes every chunk: it must not flood the screen reader (a polite summary goes to AiStatusText)
        Assert.Contains("AutomationProperties.LiveSetting=\"Off\"", StartTag(xaml, "AiStreamPreviewText"));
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
            "Drop", "SuggestionChosen", "ContainerContentChanging", "ActionButtonClick", "Click"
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
    [InlineData("StartWalkthroughMenuItem", "StartWalkthrough_Click")]
    [InlineData("RefreshImportedDiagramMenuItem", "RefreshImportedDiagram_Click")]
    [InlineData("GenerateWalkthroughStepsMenuItem", "GenerateWalkthroughSteps_Click")]
    [InlineData("ExportWalkthroughHtmlMenuItem", "ExportWalkthroughHtml_Click")]
    [InlineData("ExportWalkthroughPngMenuItem", "ExportWalkthroughPng_Click")]
    [InlineData("ToolbarExportWalkthroughHtmlMenuItem", "ExportWalkthroughHtml_Click")]
    [InlineData("ToolbarExportWalkthroughPngMenuItem", "ExportWalkthroughPng_Click")]
    [InlineData("AiApplySelectedHunksButton", "AiApplySelectedHunks_Click")]
    [InlineData("MarketplaceRefreshButton", "MarketplaceRefresh_Click")]
    [InlineData("MarketplaceInstallButton", "MarketplaceInstall_Click")]
    [InlineData("MarketplaceUpdateButton", "MarketplaceUpdate_Click")]
    [InlineData("MarketplaceHomepageButton", "MarketplaceHomepage_Click")]
    public void X6_V200Elements_UseTheSpecifiedClickHandlers(string name, string handler)
    {
        Assert.Contains($"Click=\"{handler}\"", StartTag(Xaml, name));
    }

    [Theory]
    [InlineData("PluginManagerTabSelector", "SelectionChanged=\"PluginManagerTabSelector_SelectionChanged\"")]
    [InlineData("MarketplaceSearchBox", "TextChanged=\"MarketplaceSearchBox_TextChanged\"")]
    [InlineData("MarketplaceCategoryComboBox", "SelectionChanged=\"MarketplaceCategory_SelectionChanged\"")]
    [InlineData("MarketplaceListView", "SelectionChanged=\"MarketplaceListView_SelectionChanged\"")]
    public void X6_MarketplaceEvents_AreWired(string name, string attribute)
    {
        Assert.Contains(attribute, StartTag(Xaml, name));
    }

    [Fact]
    public void X6_V200Partials_Exist_AndNoStubFilesRemain()
    {
        foreach (var partial in V200Partials)
        {
            Assert.True(File.Exists(Path.Combine(AppFolder, partial)), partial);
        }
        Assert.Empty(Directory.GetFiles(AppFolder, "*P2Stubs*", SearchOption.AllDirectories).Where(f => !IsBuildOutput(f)));
        Assert.DoesNotContain("TODO-PASS2", string.Concat(V200Partials.Select(Source)));
    }

    [Fact]
    public void X7_ViewMenu_StartWalkthrough_FollowsPresentFromCurrentSlide_WithAltF5()
    {
        var xaml = Regex.Replace(Xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var present = xaml.IndexOf("x:Name=\"PresentFromCurrentSlideMenuItem\"", StringComparison.Ordinal);
        var walk = xaml.IndexOf("x:Name=\"StartWalkthroughMenuItem\"", StringComparison.Ordinal);
        Assert.True(present >= 0 && walk > present, $"present {present}, walkthrough {walk}");
        // Directly after: the only item start between the two names is StartWalkthroughMenuItem's own tag
        Assert.Equal(1, Regex.Matches(xaml.Substring(present, walk - present), "<MenuFlyout(Item|SubItem|Separator)[\\s/>]").Count);
        var tag = StartTag(Xaml, "StartWalkthroughMenuItem");
        Assert.Contains("Text=\"Start Walkthrough\"", tag);
        Assert.Contains("KeyboardAcceleratorTextOverride=\"Alt+F5\"", tag);
    }

    [Fact]
    public void X7_ToolsMenu_V200Items_SitAfterGenerateFromFolder_BeforeThePluginSection()
    {
        var xaml = Regex.Replace(Xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var tools = ExtractElement(xaml, "<MenuBarItem x:Name=\"ToolsMenuBarItem\" Title=\"Tools\"", "MenuBarItem");
        var generate = tools.IndexOf("x:Name=\"GenerateFromFolderMenuItem\"", StringComparison.Ordinal);
        var refresh = tools.IndexOf("x:Name=\"RefreshImportedDiagramMenuItem\"", StringComparison.Ordinal);
        var steps = tools.IndexOf("x:Name=\"GenerateWalkthroughStepsMenuItem\"", StringComparison.Ordinal);
        var ai = tools.IndexOf("x:Name=\"AiActionsMenuSubItem\"", StringComparison.Ordinal);
        var lastSeparator = tools.LastIndexOf("<MenuFlyoutSeparator", StringComparison.Ordinal);
        var drawio = tools.IndexOf("x:Name=\"DrawioMenuSubItem\"", StringComparison.Ordinal);
        Assert.True(generate >= 0 && refresh > generate && steps > refresh && ai > steps && lastSeparator > ai && drawio > lastSeparator,
            $"generate {generate}, refresh {refresh}, steps {steps}, ai {ai}, last separator {lastSeparator}, drawio {drawio}");
        // Nothing follows the draw.io submenu (V190 X7 / C16)
        var afterDrawio = tools.Substring(drawio);
        Assert.DoesNotContain("x:Name=\"RefreshImportedDiagramMenuItem\"", afterDrawio);
    }

    [Theory]
    [InlineData("AiGenerateMenuItem", "Ai.Generate")]
    [InlineData("AiFixErrorMenuItem", "Ai.FixError")]
    [InlineData("AiExplainMenuItem", "Ai.Explain")]
    [InlineData("AiRefactorMenuItem", "Ai.Refactor")]
    [InlineData("AiCleanLayoutMenuItem", "Ai.CleanLayout")]
    public void X7_AiActions_AreTaggedWithTheirPaletteIds(string name, string id)
    {
        var tag = StartTag(Xaml, name);
        Assert.Contains("Click=\"AiAction_Click\"", tag);
        Assert.Contains($"Tag=\"{id}\"", tag);
        Assert.Contains($"x:Name=\"{name}\"", ElementByName(Xaml, "AiActionsMenuSubItem"));
        Assert.Contains(CommandPaletteService.BuiltInCatalog, e => e.Id == id);
    }

    [Fact]
    public void X7_FileAndToolbarExport_WalkthroughItemsFollowPptx()
    {
        var xaml = Regex.Replace(Xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        static void Order(string text, params string[] names)
        {
            var last = -1;
            foreach (var name in names)
            {
                var at = text.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
                Assert.True(at > last, $"{name} at {at}, previous at {last}");
                last = at;
            }
        }
        Order(xaml, "ExportPptxMenuItem", "ExportWalkthroughHtmlMenuItem", "ExportWalkthroughPngMenuItem");
        Order(xaml, "ToolbarExportPptxMenuItem", "ToolbarExportWalkthroughHtmlMenuItem", "ToolbarExportWalkthroughPngMenuItem");

        // Directly after: no other menu item sits between PPTX and the walkthrough items
        foreach (var (pptx, html) in new[] { ("ExportPptxMenuItem", "ExportWalkthroughHtmlMenuItem"), ("ToolbarExportPptxMenuItem", "ToolbarExportWalkthroughHtmlMenuItem") })
        {
            var a = xaml.IndexOf($"x:Name=\"{pptx}\"", StringComparison.Ordinal);
            var b = xaml.IndexOf($"x:Name=\"{html}\"", StringComparison.Ordinal);
            Assert.Equal(1, Regex.Matches(xaml.Substring(a, b - a), "<MenuFlyout(Item|SubItem|Separator)[\\s/>]").Count);
        }
    }

    [Fact]
    public void X8_Layout_StillSeventeenColumns()
    {
        var xaml = Xaml;
        var mainGridStart = xaml.IndexOf("x:Name=\"MainGrid\"", StringComparison.Ordinal);
        Assert.True(mainGridStart >= 0, "MainGrid exists");
        var columns = ExtractElement(xaml.Substring(mainGridStart), "<Grid.ColumnDefinitions>", "Grid.ColumnDefinitions");
        Assert.Equal(17, Regex.Matches(columns, "<ColumnDefinition x:Name=\"(\\w+)\"").Count);
        Assert.Contains("<ColumnDefinition x:Name=\"EditorColumn\" Width=\"3*\"/>", columns);
        Assert.Contains("<ColumnDefinition x:Name=\"PreviewColumn\" Width=\"7*\"/>", columns);
    }

    [Fact]
    public void X8_ProviderItems_AreTagged_AndCodeMapsByTag()
    {
        var xaml = Xaml;
        foreach (var kind in Enum.GetNames<MermaidDiagramApp.Models.AiProviderKind>())
        {
            Assert.Contains($"Tag=\"{kind}\"", xaml);
        }
        var ai = Source("MainWindow.AiCopilot.cs") + Source("MainWindow.AiStreaming.cs");
        Assert.Contains("AiProviderUi.", ai);
        Assert.DoesNotMatch(new Regex(@"\(AiProviderKind\)\s*\w+\.SelectedIndex"), ai);
        Assert.Contains("IsConsentExempt", ai);
    }

    // ---------- S1–S8: security wiring ----------

    [Fact]
    public void S1_NoKeyTextInsideLoggerCalls()
    {
        var files = V200Partials.Select(p => Path.Combine(AppFolder, p))
            .Concat(V200Services.Select(s => Path.Combine(ServicesFolder, s)))
            .Concat(new[] { Path.Combine(AppFolder, "MainWindow.AiCopilot.cs"), Path.Combine(AppFolder, "App.xaml.cs") });
        var offending = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (Match call in Regex.Matches(text, @"_logger\??\.Log\w*\("))
            {
                var args = StripStringLiterals(CallArguments(text, call.Index + call.Length - 1));
                if (Regex.IsMatch(args, @"secret|Secret|password|Password|token|Token|apiKey|ApiKey"))
                {
                    offending.Add($"{Path.GetFileName(file)}: {args.Trim()}");
                }
            }
        }
        Assert.True(offending.Count == 0, "Logger calls pass a key-named value: " + string.Join(" | ", offending));
    }

    [Fact]
    public void S2_V200Partials_NeverStartProcessesOrLaunchUris()
    {
        foreach (var partial in V200Partials)
        {
            var code = Regex.Replace(Source(partial), @"^\s*///.*$|//.*$", string.Empty, RegexOptions.Multiline);
            Assert.DoesNotContain("Process.Start", code);
            Assert.DoesNotContain("LaunchUriAsync", code);
        }
    }

    [Fact]
    public void S3_Marketplace_AllowlistsHosts_ChecksHashInFixedTime_AndReusesTheZipPipeline()
    {
        var client = Service("MarketplaceRegistryClient.cs");
        Assert.Contains("\"raw.githubusercontent.com\", \"github.com\", \"objects.githubusercontent.com\", \"release-assets.githubusercontent.com\"", client);
        Assert.Contains("CryptographicOperations.FixedTimeEquals(", Service("MarketplacePackageDownloader.cs"));
        Assert.Contains("PrepareFromZipAsync(", Source("MainWindow.Marketplace.cs"));
        Assert.Contains("MarketplaceInstallVerifier.TryVerify(", Source("MainWindow.Marketplace.cs"));
    }

    [Fact]
    public void S4_MarketplaceInstall_IsGatedByTheStorePolicy()
    {
        Assert.Contains("public bool AllowsMarketplaceInstall => !IsPackaged;", Service("DistributionPolicy.cs"));
        var market = Source("MainWindow.Marketplace.cs");
        Assert.Contains("private void MarketplaceInstall_Click(object sender, RoutedEventArgs e) => _ = InstallOrGetMarketplaceListingAsync(", market);
        Assert.Contains("DistributionPolicy.Current.AllowsMarketplaceInstall", ExtractBody(market, "private async Task InstallOrGetMarketplaceListingAsync("));
    }

    [Fact]
    public void S5_ProjectParsers_ProhibitDtds()
    {
        var parsers = Service("CodebaseProjectParsers.cs");
        Assert.Contains("DtdProcessing = DtdProcessing.Prohibit", parsers);
        Assert.Contains("XmlResolver = null", parsers);
    }

    [Fact]
    public void S6_WalkthroughHtml_HasTheStrictCsp()
    {
        Assert.Contains(
            "\"default-src 'none'; script-src 'sha256-\" + ScriptDigest + \"'; style-src 'unsafe-inline'; img-src data:; connect-src 'none'; base-uri 'none'; form-action 'none'\"",
            Service("WalkthroughHtmlBuilder.cs"));
    }

    [Fact]
    public void S7_GeminiStreaming_KeepsTheKeyInAHeader()
    {
        var gemini = Service("GeminiProviderClient.cs");
        Assert.Contains(":streamGenerateContent?alt=sse", gemini);
        Assert.DoesNotMatch(new Regex(@"[?&]key="), gemini);
        Assert.Contains("x-goog-api-key", gemini);
    }

    [Fact]
    public void S8_GitIgnore_CoversTheMarketplaceCache()
    {
        var gitignore = File.ReadAllText(Path.Combine(RepoRoot, ".gitignore"));
        Assert.Contains("marketplace-cache.json", gitignore);
        Assert.Contains("**/ai-secrets.dat", gitignore);
        Assert.Contains("**/plugins-state.json", gitignore);
    }

    // ---------- W1–W14: C# wiring ----------

    [Theory]
    [InlineData("WalkthroughState")]
    [InlineData("WalkthroughExit")]
    [InlineData("WalkthroughNotesVisibility")]
    [InlineData("PresentationNotesVisibility")]
    [InlineData("CanvasRenameLabel")]
    [InlineData("CanvasAddConnectedNode")]
    [InlineData("CanvasMoveToSubgraph")]
    [InlineData("CanvasAddSubgraph")]
    [InlineData("CanvasSetEdgeStyle")]
    [InlineData("CanvasStateAdd")]
    [InlineData("CanvasStateConnect")]
    [InlineData("CanvasStateDelete")]
    [InlineData("CanvasStateDeleteTransition")]
    public void W1_WebView_DispatchesV200Messages(string constant)
    {
        var dispatch = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleWebMessage(");
        Assert.Contains($"case WebMessageTypes.{constant}:", dispatch);
        Assert.Contains(typeof(WebMessageTypes).GetField(constant)!.GetValue(null) as string, Renderer);
    }

    [Fact]
    public void W1_ReadyFlag_IsStillSetOnce()
    {
        var webView = Source("MainWindow.WebView.cs");
        Assert.Equal(1, Regex.Matches(webView, @"_isWebViewReady = true").Count);
    }

    [Fact]
    public void W2_AltF5_IsMatchedAfterCtrlF5_AndBeforePlainF5()
    {
        var forwarded = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleForwardedKey(");
        var ctrlF5 = forwarded.IndexOf("case \"F5\" when key.CtrlKey", StringComparison.Ordinal);
        var altF5 = forwarded.IndexOf("case \"F5\" when key.AltKey", StringComparison.Ordinal);
        var f5 = forwarded.IndexOf("case \"F5\" when noModifiers:", StringComparison.Ordinal);
        var shiftF5 = forwarded.IndexOf("case \"F5\" when key.ShiftKey && !key.CtrlKey && !key.AltKey:", StringComparison.Ordinal);
        Assert.True(ctrlF5 >= 0 && altF5 > ctrlF5 && f5 > altF5 && shiftF5 > f5, $"ctrl {ctrlF5}, alt {altF5}, plain {f5}, shift {shiftF5}");
        Assert.Contains("Walkthrough(", forwarded.Substring(altF5, f5 - altF5));
        Assert.Equal("Alt+F5", ShortcutCatalog.FindWindowShortcut("View.StartWalkthrough")?.Gesture);
    }

    [Fact]
    public void W3_Escape_ExitsWalkthrough_BeforePresentation_Everywhere()
    {
        static void Order(string body, params string[] calls)
        {
            var last = -1;
            foreach (var call in calls)
            {
                var at = body.IndexOf(call, StringComparison.Ordinal);
                Assert.True(at > last, $"'{call}' at {at}, previous at {last}");
                last = at;
            }
        }
        var chain = new[] { "TryExitWalkthroughOnEscape()", "TryExitPresentationOnEscape()", "TryExitDiagramHistoryOnEscape()", "TryExitFocusModeOnEscape()" };
        Order(ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_KeyDown("), chain);
        Order(ExtractBody(Source("MainWindow.WebView.cs"), "private void ExitFullScreenOrPresentation("), chain);
        Order(ExtractBody(Source("MainWindow.RenderMode.cs"), "private void PreviewBrowser_KeyDown("), chain);
    }

    [Theory]
    [InlineData("CanvasRenameLabel")]
    [InlineData("CanvasAddConnectedNode")]
    [InlineData("CanvasMoveToSubgraph")]
    [InlineData("CanvasAddSubgraph")]
    [InlineData("CanvasSetEdgeStyle")]
    [InlineData("CanvasStateAdd")]
    [InlineData("CanvasStateConnect")]
    [InlineData("CanvasStateDelete")]
    [InlineData("CanvasStateDeleteTransition")]
    public void W4_HybridCanvasMessages_ReadRawJson_AndGoThroughTheGuards(string constant)
    {
        var dispatch = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleWebMessage(");
        var at = dispatch.IndexOf($"case WebMessageTypes.{constant}:", StringComparison.Ordinal);
        var end = dispatch.IndexOf("break;", at, StringComparison.Ordinal);
        Assert.Contains("_lastWebMessageJson", dispatch.Substring(at, end - at));

        var hybrid = Source("MainWindow.CanvasHybrid.cs");
        Assert.Contains("HybridCanvasWebMessages.", hybrid);
        Assert.Contains("IsCanvasMessageForActiveTab(", hybrid);
        Assert.Contains("CodeEditor.IsReadonly", hybrid);
        Assert.Contains("This document is read-only while co-editing.", hybrid);
        Assert.Contains("TryApplySourceEdit(", hybrid);
    }

    [Fact]
    public void W5_CanvasUndoRedo_UseTheJournalFirst_AndKeepTheEditorFallback()
    {
        var canvas = Source("MainWindow.CanvasEdit.cs");
        var undo = ExtractBody(canvas, "private void CanvasUndo(");
        var redo = ExtractBody(canvas, "private void CanvasRedo(");
        var journalUndo = undo.IndexOf("TryCanvasJournalStep(undo: true)", StringComparison.Ordinal);
        var editorUndo = undo.IndexOf("CodeEditor.Undo()", StringComparison.Ordinal);
        Assert.True(journalUndo >= 0 && editorUndo > journalUndo, $"journal {journalUndo}, editor {editorUndo}");
        Assert.Contains("Press Ctrl+Z in the editor to undo", undo);
        var journalRedo = redo.IndexOf("TryCanvasJournalStep(undo: false)", StringComparison.Ordinal);
        var editorRedo = redo.IndexOf("CodeEditor.Redo()", StringComparison.Ordinal);
        Assert.True(journalRedo >= 0 && editorRedo > journalRedo, $"journal {journalRedo}, editor {editorRedo}");

        var hybrid = Source("MainWindow.CanvasHybrid.cs");
        Assert.Contains("private void RecordSourceEditInJournal(", hybrid);
        Assert.Contains(".TryUndo(", hybrid);
        Assert.Contains(".TryRedo(", hybrid);
        Assert.Contains("RecordSourceEditInJournal(", Source("MainWindow.AiCopilot.cs") + Source("MainWindow.AiStreaming.cs"));
        Assert.Contains("RecordSourceEditInJournal(", Source("MainWindow.CodeImport.cs"));
        Assert.Contains(".RemoveTab(", AllMainWindowSources);
    }

    [Fact]
    public void W6_App_RegistersTheV200Services()
    {
        var app = Source("App.xaml.cs");
        foreach (var service in new[] { "MarketplaceCatalogService", "CanvasEditJournal", "WalkthroughController", "PlantUmlHostService" })
        {
            Assert.Matches(new Regex(@"AddSingleton[^;]*\b" + service + @"\b"), app);
        }
    }

    [Fact]
    public void W7_ShortcutCatalog_HasTheV200Gestures_WithoutConflicts()
    {
        Assert.Empty(ShortcutCatalog.FindWindowConflicts());
        Assert.Equal("Alt+F5", ShortcutCatalog.FindWindowShortcut("View.StartWalkthrough")?.Gesture);
        var presentation = ShortcutCatalog.InScope(ShortcutScope.Presentation).ToList();
        Assert.Contains(presentation, s => s.CommandId == "Presentation.ToggleNotes" && s.Gesture == "N");
        Assert.Contains(presentation, s => s.CommandId == "Presentation.FitDiagram" && s.Gesture == "F");

        // earlier gestures unchanged
        Assert.Equal("Ctrl+Shift+P", ShortcutCatalog.FindWindowShortcut("View.CommandPalette")?.Gesture);
        Assert.Equal("Ctrl+Shift+X", ShortcutCatalog.FindWindowShortcut("Tools.PluginManager")?.Gesture);
        Assert.Equal("Ctrl+Shift+A", ShortcutCatalog.FindWindowShortcut("Tools.AiCopilot")?.Gesture);
        Assert.Equal("F5", ShortcutCatalog.FindWindowShortcut("View.PresentationMode")?.Gesture);
    }

    [Theory]
    [InlineData("Ai.Generate")]
    [InlineData("Ai.FixError")]
    [InlineData("Ai.Explain")]
    [InlineData("Ai.Refactor")]
    [InlineData("Ai.CleanLayout")]
    [InlineData("Tools.RefreshImportedDiagram")]
    [InlineData("View.StartWalkthrough")]
    [InlineData("Tools.GenerateWalkthroughSteps")]
    [InlineData("File.ExportWalkthroughHtml")]
    [InlineData("File.ExportWalkthroughPng")]
    [InlineData("Plugins.Marketplace")]
    public void W7_CommandPalette_HasTheV200Commands_AndDispatchesThem(string id)
    {
        Assert.Single(CommandPaletteService.BuiltInCatalog, e => e.Id == id);
        Assert.Contains($"\"{id}\"", Source("MainWindow.CommandPalette.cs"));
    }

    [Fact]
    public void W8_SessionJson_GainsNothing()
    {
        var properties = typeof(SessionState).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        Assert.Equal(6, properties.Length);
        Assert.Equal(1, SessionState.CurrentVersion);
    }

    [Fact]
    public void W9_NoNewPackageReferences()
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
        foreach (var banned in new[] { "YamlDotNet", "Microsoft.CodeAnalysis", "ProtectedData", "Jint", "ClearScript", "NJsonSchema", "SharpZipLib" })
        {
            Assert.DoesNotContain(banned, project);
        }

        var tests = File.ReadAllText(FindRepoFile("MermaidDiagramApp.Tests", "MermaidDiagramApp.Tests.csproj"));
        var testPackages = Regex.Matches(tests, @"<PackageReference Include=""([^""]+)""").Select(m => m.Groups[1].Value).OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "coverlet.collector", "FsCheck.Xunit", "Microsoft.NET.Test.Sdk", "Moq", "xunit", "xunit.runner.visualstudio" }
            .OrderBy(p => p, StringComparer.Ordinal), testPackages);
    }

    [Fact]
    public void W10_V200Services_UseSystemMath()
    {
        var offending = V200Services.Select(f => (Name: f, Text: Service(f)))
            .Concat(V200Partials.Select(p => (Name: p, Text: Source(p))))
            .Where(f => Regex.IsMatch(f.Text, @"[^.\w]Math\."))
            .Select(f => f.Name)
            .ToList();
        Assert.True(offending.Count == 0, "Use System.Math.* in: " + string.Join(", ", offending));
    }

    public static IEnumerable<object[]> V200ServiceFiles() => V200Services.Select(f => new object[] { f });

    [Theory]
    [MemberData(nameof(V200ServiceFiles))]
    public void W11_V200Services_HaveNoWinRt(string file)
    {
        Assert.True(File.Exists(Path.Combine(ServicesFolder, file)), file);
        Assert.DoesNotMatch(new Regex(@"\b(Windows\.Storage|Windows\.ApplicationModel|Windows\.UI|Microsoft\.UI|Microsoft\.Web\.WebView2)\b"), Service(file));
    }

    [Theory]
    [InlineData("drawio-interop")]
    [InlineData("plantuml-interop")]
    [InlineData("cloud-icons")]
    public void W12_BundledPlugins_Exist_AndThePinnedWildcardStillCopiesThem(string folder)
    {
        Assert.True(File.Exists(Path.Combine(AppFolder, "bundled-plugins", folder, "plugin.json")), folder);
        var project = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        Assert.Matches(new Regex(@"<Content Include=""bundled-plugins\\\*\*"">\s*<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>"), project);
        Assert.DoesNotContain($"bundled-plugins\\{folder}", project);
    }

    [Fact]
    public void W12_Packaging_NamesAllThreeBundledPlugins()
    {
        Assert.Contains("; bundled-plugins: drawio-interop, plantuml-interop, cloud-icons", File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss")));
        var msix = File.ReadAllText(Path.Combine(RepoRoot, "scripts", "build-msix.ps1"));
        Assert.Contains("plugin.json", msix);
        Assert.Contains("$ExpectedBundledPluginCount = 3", msix);
        Assert.Contains("Assert-BundledPlugins $msix.FullName", msix);
    }

    [Fact]
    public void W13_MarketplaceCatalog_IsCopiedToOutput()
    {
        var project = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        Assert.Matches(new Regex(@"<Content Include=""Assets\\marketplace-catalog\.json"">\s*<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>"), project);
        Assert.True(File.Exists(Path.Combine(AppFolder, "Assets", "marketplace-catalog.json")));
        Assert.Contains("MarketplaceRegistryClient.DefaultCachePath", Source("MainWindow.Marketplace.cs"));
        Assert.Contains("public static string DefaultCachePath => AppStoragePaths.Current.GetDataFile(CacheFileName);", Service("MarketplaceRegistryClient.cs"));
        Assert.Contains("public const string CacheFileName = \"marketplace-cache.json\";", Service("MarketplaceRegistryClient.cs"));
    }

    [Fact]
    public void W14_PluginHostService_RoutesPlantUml_AndKeepsDrawio()
    {
        var plugins = Source("MainWindow.Plugins.cs");
        var invoke = ExtractBody(plugins, "private PluginHostOutcome InvokePluginHostService(");
        Assert.Contains("InvokePlantUmlHostService(", invoke);
        Assert.Contains("DrawioHostService.ServiceName", invoke);
        Assert.Contains("PlantUmlHostService.ServiceName", invoke);
        Assert.Contains("InvokeDrawioHostService(", invoke);
        Assert.Contains("partial void InvokePlantUmlHostService(", plugins);
        Assert.Contains("PlantUmlHostService", AllMainWindowSources);
        Assert.Contains("\"plantuml\"", Service("PluginHostRequestValidator.cs"));
    }

    [Fact]
    public void W15_IconPackSites_RegisterPluginPacks()
    {
        var plugins = Source("MainWindow.Plugins.cs");
        Assert.True(Regex.Matches(plugins, @"AddOrReplacePluginPack\(").Count >= 2, "both icon-pack sites call AddOrReplacePluginPack");
        Assert.DoesNotMatch(new Regex(@"AddOrReplaceLocalPack\([^)]*IconPackId"), plugins);
    }

    [Fact]
    public void W16_WalkthroughHost_UsesTheControllerPayload_AndThePresentationGuards()
    {
        var walk = Source("MainWindow.Walkthrough.cs");
        Assert.Contains("WalkthroughController.BuildEnterPayloadJson(", walk);
        Assert.Contains("enterWalkthrough", walk);
        Assert.Contains("WalkthroughAutoStepper", walk);
        Assert.Contains("EnterFocusMode()", walk);
        Assert.Contains("private bool IsPresentingOrWalkingThrough()", walk);
        Assert.Contains("private bool TryExitWalkthroughOnEscape()", walk);
        Assert.Contains("Walkthrough.NotesVisible", AllMainWindowSources);
        Assert.Contains("WalkthroughHtmlBuilder", walk);
        Assert.Contains("WalkthroughPngPlanner", walk);
        Assert.Contains("getWalkthroughFrameSvg", walk);
    }

    [Fact]
    public void W17_AiStreaming_UsesRunAsyncWithProgress_AndTheStreamSetting()
    {
        var ai = Source("MainWindow.AiStreaming.cs") + Source("MainWindow.AiCopilot.cs");
        Assert.Contains("StreamResponses", ai);
        Assert.Contains(".RunAsync(", ai);
        Assert.Contains("AiDiffHunkService", ai);
        Assert.Contains("ApplyAiResult(", ExtractBody(ai, "AiApplySelectedHunks_Click("));
    }

    [Fact]
    public void W18_ImportRefresh_IsOneUndoableEdit_AndNeverAutoApplies()
    {
        var import = Source("MainWindow.CodeImport.cs");
        Assert.Contains("CodebaseRefreshService", import);
        Assert.Contains("TryApplySourceEdit(", import);
        Assert.Contains("ImportRefreshInfoBar", import);
        var generator = Source("MainWindow.CodebaseGenerator.cs") + import;
        Assert.Contains("EmbedImportMetadata", generator);
        Assert.Contains("IncludeExternalDependencies", generator);
    }

    // ---------- R1–R4: renderer ----------

    [Theory]
    [InlineData("window.enterWalkthrough = function")]
    [InlineData("window.exitWalkthrough")]
    [InlineData("window.walkthroughGoTo")]
    [InlineData("window.walkthroughStep")]
    [InlineData("window.setWalkthroughNotesVisible")]
    [InlineData("window.getWalkthroughFrameSvg")]
    [InlineData("id=\"walkthrough-root\"")]
    [InlineData("id=\"walkthrough-notes\"")]
    [InlineData("id=\"walkthrough-caption\"")]
    [InlineData("id=\"walkthrough-progress\"")]
    [InlineData("mdd-canvas-inline-editor")]
    [InlineData("mdd-canvas-context")]
    [InlineData("mdd-canvas-drop-target")]
    [InlineData("'canvasRenameLabel'")]
    [InlineData("'canvasMoveToSubgraph'")]
    [InlineData("'canvasAddConnectedNode'")]
    [InlineData("'walkthroughState'")]
    [InlineData("'walkthroughExit'")]
    [InlineData("'walkthroughNotesVisibility'")]
    [InlineData("'presentationNotesVisibility'")]
    [InlineData("presentation-notes")]
    [InlineData(".mdd-wt-hidden")]
    [InlineData(".mdd-wt-dim")]
    [InlineData(".mdd-wt-focus")]
    public void R1_Renderer_HasV200Hooks(string fragment)
    {
        Assert.Contains(fragment, Renderer);
    }

    [Fact]
    public void R2_EarlierRendererContracts_StillHold()
    {
        var renderer = Renderer;
        foreach (var literal in new[]
                 {
                     "window.enterPresentation", "id=\"presentation-root\"", "isCanvasUndo", "id=\"mdd-canvas-bar\"", "'canvasSeqAddParticipant'",
                     "stripCanvasDecorations", "Promise.all", "window.getDiagramSvgAt", "findDiagramNode",
                     "findEdgeElement", "findCluster", "// v1.9 plugin runtime: BEGIN", "// v1.9 plugin runtime: END"
                 })
        {
            Assert.Contains(literal, renderer);
        }
        // the legacy key literals live on the host side
        Assert.Contains("\"F11_PRESSED\"", Source("MainWindow.WebView.cs"));
        Assert.Contains("\"ESCAPE_PRESSED\"", Source("MainWindow.WebView.cs"));

        // the inline editor, context menu and drop target never reach an export
        var strip = renderer.Substring(renderer.IndexOf("function stripCanvasDecorations", StringComparison.Ordinal));
        strip = strip.Substring(0, System.Math.Min(strip.Length, 4000));
        Assert.Contains("mdd-canvas-inline-editor", strip);
        Assert.Contains("mdd-canvas-context", strip);
        Assert.Contains("mdd-canvas-drop-target", strip);
    }

    [Fact]
    public void R3_WalkthroughTokens_ExistForBothThemes()
    {
        var renderer = Renderer;
        foreach (var token in new[] { "--mdd-wt-focus:", "--mdd-wt-dim-opacity:", "--mdd-wt-notes-bg:", "--mdd-wt-notes-fg:" })
        {
            Assert.True(Regex.Matches(renderer, Regex.Escape(token)).Count >= 2, $"{token} is defined for light and dark");
        }
    }

    [Theory]
    [InlineData("// v2.0 walkthrough: BEGIN", "// v2.0 walkthrough: END")]
    [InlineData("// v2.0 hybrid canvas: BEGIN", "// v2.0 hybrid canvas: END")]
    public void R4_NewRendererCode_NeverUsesInnerHtml(string begin, string end)
    {
        var renderer = Renderer;
        var a = renderer.IndexOf(begin, StringComparison.Ordinal);
        var b = renderer.IndexOf(end, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, $"markers {a}..{b}");
        var code = renderer.Substring(a, b - a);
        Assert.DoesNotContain("innerHTML", code);
        Assert.DoesNotContain("insertAdjacentHTML", code);
        Assert.DoesNotContain("eval(", code);
    }

    // ---------- V1: version 2.0.2 everywhere (v2.0.2 closed-InfoBar layout patch; the 2.0.0/2.0.1 history stays documented) ----------

    [Fact]
    public void V1_VersionIs202_Everywhere()
    {
        var project = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        Assert.Contains("<Version>2.0.2</Version>", project);
        Assert.Contains("<AssemblyVersion>2.0.2.0</AssemblyVersion>", project);
        Assert.Contains("<FileVersion>2.0.2.0</FileVersion>", project);
        Assert.Matches(new Regex(@"<Identity\b[^>]*Version=""2\.0\.2\.0"""), File.ReadAllText(FindRepoFile("MermaidDiagramApp", "Package.appxmanifest")));
        Assert.Contains("#define MyAppVersion \"2.0.2\"", File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss")));
        Assert.Equal("2.0.2", AppUpdateService.FallbackCurrentVersion);
        Assert.Contains("private const string DefaultAppVersion = \"2.0.2\";", Service("CommentableHtmlSnapshotService.cs"));
        Assert.Contains("MermaidDiagram/2.0.2", Service("LanCoEditClientService.cs"));
        Assert.Contains("AppVersion { get; set; } = \"2.0.2\";", Service("DrawioXmlWriter.cs"));
        Assert.Contains("AppVersion { get; init; } = \"2.0.2\";", Service("DrawioInteropService.cs"));
        Assert.Contains("AppVersion { get; set; } = \"2.0.2\";", Source(Path.Combine("Models", "DrawioModels.cs")));

        var readme = File.ReadAllText(FindRepoFile(string.Empty, "readme.md"));
        Assert.Contains("What's new in 2.0.2", readme);
        Assert.Contains("What's new in 2.0.1", readme);
        Assert.Contains("What's new in 2.0.0", readme);
        var guide = File.ReadAllText(FindRepoFile("docs", "USER_GUIDE.md"));
        foreach (var literal in new[] { "## 20. New in Version 2.0.0", "`Alt+F5`", "marketplace-cache.json", "plantuml-interop", "cloud-icons", "LM Studio" })
        {
            Assert.Contains(literal, guide);
        }
        Assert.Contains("host.plantuml", File.ReadAllText(FindRepoFile("docs", "PLUGIN_SDK.md")));
        Assert.Contains("LM Studio", File.ReadAllText(FindRepoFile("docs", "PRIVACY.md")));
        Assert.Contains("AllowsMarketplaceInstall", File.ReadAllText(FindRepoFile("docs", "MICROSOFT-STORE-SUBMISSION.md")));
    }

    private static string ExtractBodyOrEmpty(string source, string signatureStart) =>
        source.Contains(signatureStart, StringComparison.Ordinal) ? ExtractBody(source, signatureStart) : string.Empty;

    // ---------- Helpers ----------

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
