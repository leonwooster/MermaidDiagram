using System.Text.RegularExpressions;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source, XAML, App and the preview page to check that
/// the v2.1.0 features are wired end to end (spec §11.3): the Insights Dock (Problems / Links / Changes), the visual git
/// diff with Local Versions and PR review export, the workspace link graph and workspace export, the architecture
/// linter with preview hotspots and safe fixes, walkthrough PowerPoint export and the wiki round-trip. They also keep the
/// WinUI rules the Linux stub build can't catch (no converters in MainWindow.xaml, typed DataTemplates, guard-first
/// state-change handlers, attached InfoBars, theme tokens only), the security wiring and the version sync points.
/// </summary>
public class V210WiringTests
{
    private static string Source(string file) => File.ReadAllText(FindRepoFile("MermaidDiagramApp", file));

    private static string Service(string file) => Source(Path.Combine("Services", file));

    private static string Xaml => Source("MainWindow.xaml");

    private static string Renderer => Source(Path.Combine("Assets", "UnifiedRenderer.html"));

    private static string AllMainWindowSources => string.Concat(
        Directory.GetFiles(AppFolder, "MainWindow*.cs").Select(File.ReadAllText));

    private static string AppFolder => Path.GetDirectoryName(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"))!;

    private static string ServicesFolder => Path.Combine(AppFolder, "Services");

    private static string EngineFolder => Path.Combine(ServicesFolder, "Engine");

    private static IEnumerable<string> EngineFiles =>
        Directory.GetFiles(EngineFolder, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildOutput(f));

    private static readonly string[] V210Partials =
    {
        "MainWindow.V210Insights.cs", "MainWindow.V210History.cs", "MainWindow.V210Workspace.cs", "MainWindow.V210Lint.cs",
        "MainWindow.V210Wiki.cs", "MainWindow.V210Pptx.cs"
    };

    private static string V210Sources => string.Concat(V210Partials.Select(Source));

    /// <summary>Element types that are interactive (or announce something) and so need an AutomationProperties.Name.</summary>
    private static readonly string[] NamedControlTypes =
    {
        "Button", "HyperlinkButton", "ToggleSwitch", "ToggleButton", "AppBarToggleButton", "AppBarButton", "DropDownButton", "SplitButton",
        "MenuFlyoutItem", "MenuFlyoutSubItem", "ToggleMenuFlyoutItem", "ListView", "TextBox", "AutoSuggestBox", "ComboBox", "CheckBox",
        "InfoBar", "ContentDialog", "NumberBox", "SelectorBar", "ProgressBar"
    };

    public static IEnumerable<object[]> NewElementNames() => NewNames.Select(name => new object[] { name });

    private static readonly string[] NewNames =
    {
        // Insights Dock (§7.2)
        "InsightsDockSplitter", "InsightsDock", "InsightsTabSelector", "InsightsDockPinButton", "InsightsDockCloseButton",
        "InsightsProblemsPanel", "InsightsLinksPanel", "InsightsChangesPanel",
        "DiffChangesSummaryText", "DiffChangesFilterCombo", "DiffChangesList", "DiffChangesExportButton", "DiffChangesEmptyText",
        // Problems (§4.8)
        "LintHealthGradeText", "LintHealthScoreText", "LintStructureBar", "LintComplexityBar", "LintReadabilityBar", "LintMetricsText",
        "LintSeverityFilterCombo", "LintScopeCombo", "LintRunButton", "LintFixAllButton", "LintConfigButton", "LintProblemsList",
        "LintFixPreviewText", "LintFixApplyButton", "LintFixCancelButton", "LintFixInfoBar",
        // Links (§3.5)
        "WorkspaceGraphSummaryText", "WorkspaceLinksRefreshButton", "WorkspaceLinksFilterBox", "WorkspaceLinksScopeCombo",
        "WorkspaceLinksList", "WorkspaceBatchExportButton", "WorkspaceExportInfoBar",
        "WorkspaceExportDialog", "WorkspaceExportSvgCheckBox", "WorkspaceExportPngCheckBox", "WorkspaceExportIndexCheckBox",
        "WorkspaceExportHtmlCheckBox", "WorkspaceExportPptxCheckBox", "WorkspaceExportOutputBox", "WorkspaceExportThemeCombo",
        "WorkspaceExportScaleNumberBox", "WorkspaceExportProgressBar", "WorkspaceExportStatusText", "WorkspaceExportCancelButton",
        // status bar (§7.5)
        "LintHealthStatusButton", "WorkspaceLinkStatusButton",
        // History bar (§2.8)
        "DiagramHistoryRefComboBox", "DiagramDiffSideBySideButton", "DiagramDiffOverlayButton", "DiagramHistorySaveVersionButton",
        "DiagramHistoryPrReviewMenuItem", "DiagramHistoryClearVersionsMenuItem", "DiffExportInfoBar",
        // wiki (§5.7)
        "PublishIssueKeyBox", "PublishJiraTargetCombo", "PublishRoundTripCheckBox", "WikiRoundTripButton", "WikiSyncInfoBar",
        "WikiSyncDialog", "WikiSyncStateText", "WikiSyncDetailsText",
        // menus (§7.3)
        "ExportWalkthroughPptxMenuItem", "ToolbarExportWalkthroughPptxMenuItem", "WorkspaceBatchExportMenuItem", "ExportPrReviewMenuItem",
        "WikiRoundTripMenuSubItem", "InsightsDockMenuItem", "LintHotspotsToggleMenuItem", "LintMenuSubItem", "LintRunMenuItem",
        "LintWorkspaceMenuItem", "LintFixAllMenuItem", "LintCreateConfigMenuItem", "CheckWorkspaceLinksMenuItem", "SaveLocalVersionMenuItem"
    };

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
        Assert.True(templates.Count >= 49, $"Expected the v2.0 DataTemplates (45) plus the v2.1 ones, got {templates.Count}");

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
            if (template.Contains("{x:Bind", StringComparison.Ordinal) && !template.Contains("x:DataType=", StringComparison.Ordinal))
            {
                problems.Add("x:Bind DataTemplate without x:DataType");
            }
        }
        Assert.True(problems.Count == 0, "x:Bind in a DataTemplate must be a plain path or a static function call: " + string.Join(" | ", problems.Distinct()));
    }

    [Theory]
    [InlineData("viewmodels:LintProblemItem")]
    [InlineData("viewmodels:WorkspaceLinkItem")]
    [InlineData("viewmodels:DiffChangeItem")]
    [InlineData("viewmodels:LocalVersionItem")]
    public void X2_V210ItemTemplates_DeclareTheirDataType(string dataType)
    {
        Assert.Contains($"x:DataType=\"{dataType}\"", Xaml);
    }

    [Fact]
    public void X2_SeverityAndChangeGlyphs_UseStaticDisplayFunctions()
    {
        var xaml = Xaml;
        Assert.Contains("V210Display.SeverityGlyph(Severity)", xaml);
        Assert.Contains("V210Display.ChangeGlyph(", xaml);
        Assert.Contains("V210Display.VisibleWhen(HasFix)", xaml);
    }

    [Fact]
    public void X3_V210Display_IsAPureStaticHelper()
    {
        var display = Source(Path.Combine("Converters", "V210Display.cs"));
        Assert.Contains("public static class V210Display", display);
        var usings = Regex.Matches(display, @"^using\s+([\w.]+);", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.All(usings.Where(u => u.StartsWith("Microsoft.UI", StringComparison.Ordinal)), u => Assert.Equal("Microsoft.UI.Xaml", u));
        Assert.DoesNotContain("IValueConverter", display);
        Assert.DoesNotMatch(new Regex(@"[^.\w]Math\."), display);
    }

    [Theory]
    [InlineData("LintProblemItem")]
    [InlineData("WorkspaceLinkItem")]
    [InlineData("DiffChangeItem")]
    [InlineData("LocalVersionItem")]
    [InlineData("WikiBlockItem")]
    public void X3_V210Items_ExtendTheObservableBase(string item)
    {
        Assert.Contains($"public sealed class {item} : V180ObservableItem", Source(Path.Combine("ViewModels", "V210Items.cs")));
    }

    [Fact]
    public void X4_Xaml_HasNoHexColours()
    {
        Assert.DoesNotMatch(new Regex(@"=""#[0-9A-Fa-f]{3,8}"""), Xaml);
    }

    [Theory]
    [InlineData("InsightsDock")]
    [InlineData("WorkspaceExportDialog")]
    [InlineData("WikiSyncDialog")]
    public void X4_NewXamlBlocks_UseThemeResourcesOnly(string name)
    {
        var block = ElementByName(Xaml, name);
        Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{6}\b"), block);
        Assert.DoesNotContain("{StaticResource SystemColor", block);
    }

    [Theory]
    [MemberData(nameof(NewElementNames))]
    public void X5_Xaml_DeclaresV210Element(string name)
    {
        Assert.Equal(1, Regex.Matches(Xaml, $"x:Name=\"{name}\"").Count);
    }

    [Fact]
    public void X5_NewControls_HaveAutomationNames_AndLiveText()
    {
        var xaml = Xaml;
        var missing = new List<string>();
        foreach (var name in NewNames)
        {
            var tag = StartTag(xaml, name);
            var type = Regex.Match(tag, @"^<([\w:.]+)").Groups[1].Value;
            if (type.Contains(':', StringComparison.Ordinal)) type = type[(type.IndexOf(':') + 1)..];
            if (!NamedControlTypes.Contains(type)) continue;
            if (!tag.Contains("AutomationProperties.Name=", StringComparison.Ordinal)) missing.Add(name);
        }
        Assert.True(missing.Count == 0, "Missing AutomationProperties.Name: " + string.Join(", ", missing));

        foreach (var name in new[] { "WorkspaceExportStatusText", "LintHealthScoreText", "WorkspaceGraphSummaryText", "DiffChangesSummaryText", "WikiSyncStateText" })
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
            "ColorChanged", "PointerPressed", "PointerMoved", "PointerReleased", "ManipulationDelta", "ManipulationCompleted",
            "SizeChanged", "DragOver", "Drop", "SuggestionChosen", "ContainerContentChanging", "ActionButtonClick", "PointerEntered",
            "PointerExited"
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
    [InlineData("ExportWalkthroughPptxMenuItem", "Click=\"ExportWalkthroughPptx_Click\"")]
    [InlineData("ToolbarExportWalkthroughPptxMenuItem", "Click=\"ExportWalkthroughPptx_Click\"")]
    [InlineData("WorkspaceBatchExportMenuItem", "Click=\"WorkspaceBatchExport_Click\"")]
    [InlineData("ExportPrReviewMenuItem", "Click=\"ExportPrReview_Click\"")]
    [InlineData("SaveLocalVersionMenuItem", "Click=\"SaveLocalVersion_Click\"")]
    [InlineData("InsightsDockMenuItem", "Click=")]
    [InlineData("LintHotspotsToggleMenuItem", "Click=")]
    [InlineData("DiagramDiffSideBySideButton", "Click=")]
    [InlineData("DiagramDiffOverlayButton", "Click=")]
    [InlineData("PublishRoundTripCheckBox", "Click=")]
    [InlineData("WorkspaceExportSvgCheckBox", "Click=")]
    [InlineData("InsightsDockSplitter", "ManipulationDelta=")]
    [InlineData("LintProblemsList", "ItemClick=")]
    [InlineData("WorkspaceLinksList", "ItemClick=")]
    [InlineData("DiffChangesList", "ItemClick=")]
    public void X6_V210Elements_UseTheSpecifiedHandlers(string name, string attribute)
    {
        Assert.Contains(attribute, StartTag(Xaml, name));
    }

    [Theory]
    [InlineData("InsightsDockMenuItem")]
    [InlineData("LintHotspotsToggleMenuItem")]
    [InlineData("DiagramDiffSideBySideButton")]
    [InlineData("DiagramDiffOverlayButton")]
    [InlineData("PublishRoundTripCheckBox")]
    [InlineData("WorkspaceExportSvgCheckBox")]
    [InlineData("WorkspaceExportPngCheckBox")]
    [InlineData("WorkspaceExportIndexCheckBox")]
    [InlineData("WorkspaceExportHtmlCheckBox")]
    [InlineData("WorkspaceExportPptxCheckBox")]
    public void X6_Toggles_UseClickNotStateEvents(string name)
    {
        var tag = StartTag(Xaml, name);
        Assert.DoesNotContain("Checked=", tag);
        Assert.DoesNotContain("Toggled=", tag);
        Assert.DoesNotContain("IsChecked=\"True\"", tag);
    }

    [Fact]
    public void X6_V210Partials_Exist_AndNoStubFilesRemain()
    {
        foreach (var partial in V210Partials)
        {
            Assert.True(File.Exists(Path.Combine(AppFolder, partial)), partial);
        }
        Assert.True(File.Exists(Path.Combine(ServicesFolder, "WorkspaceWebViewRendererAdapter.cs")));
        Assert.Empty(Directory.GetFiles(AppFolder, "*P2Stubs*", SearchOption.AllDirectories).Where(f => !IsBuildOutput(f)));
        Assert.DoesNotContain("TODO-PASS2", V210Sources);
    }

    [Fact]
    public void X7_FileMenu_V210Items_FollowTheirAnchors()
    {
        var xaml = Xaml;
        AssertAfter(xaml, "ExportWalkthroughPngMenuItem", "ExportWalkthroughPptxMenuItem");
        AssertAfter(xaml, "ToolbarExportWalkthroughPngMenuItem", "ToolbarExportWalkthroughPptxMenuItem");
        AssertAfter(xaml, "BatchExportMenuItem", "WorkspaceBatchExportMenuItem");
        AssertAfter(xaml, "ExportPrDiffMenuItem", "ExportPrReviewMenuItem");
        AssertAfter(xaml, "PublishSyncMenuItem", "WikiRoundTripMenuSubItem");
    }

    [Fact]
    public void X7_ViewAndToolsMenus_V210Items_FollowTheirAnchors_AndKeepCheckSyntax()
    {
        var xaml = Xaml;
        AssertAfter(xaml, "WorkspaceExplorerMenuItem", "InsightsDockMenuItem");
        AssertAfter(xaml, "InsightsDockMenuItem", "LintHotspotsToggleMenuItem");
        AssertAfter(xaml, "GitDiagramHistoryMenuItem", "LintMenuSubItem");
        AssertAfter(xaml, "LintMenuSubItem", "CheckWorkspaceLinksMenuItem");
        AssertAfter(xaml, "CheckWorkspaceLinksMenuItem", "SaveLocalVersionMenuItem");

        var sub = ElementByName(xaml, "LintMenuSubItem");
        foreach (var child in new[] { "LintRunMenuItem", "LintWorkspaceMenuItem", "LintFixAllMenuItem", "LintCreateConfigMenuItem" })
        {
            Assert.Contains($"x:Name=\"{child}\"", sub);
        }
        Assert.Contains("KeyboardAcceleratorTextOverride=\"Shift+F7\"", StartTag(xaml, "LintRunMenuItem"));
        Assert.Contains("KeyboardAcceleratorTextOverride=\"Alt+F7\"", StartTag(xaml, "CheckWorkspaceLinksMenuItem"));
        Assert.Contains("KeyboardAcceleratorTextOverride=\"Ctrl+Shift+Q\"", StartTag(xaml, "InsightsDockMenuItem"));
        // the F7 syntax checker keeps its original item; the submenu only adds a second reference to the same handler
        Assert.True(Regex.Matches(xaml, @"Click=""CheckSyntax_Click""").Count >= 2, "original Check Syntax item plus the Linter reference");
        Assert.Contains("KeyboardAcceleratorTextOverride=\"F7\"", StartTag(xaml, "LintCheckSyntaxMenuItem"));
    }

    [Fact]
    public void X7_ProviderCombo_EndsWithJiraCloud_AndWalkthroughRadioHasPptx()
    {
        var combo = ElementByName(Xaml, "PublishProviderCombo");
        var items = Regex.Matches(combo, @"<ComboBoxItem\b[^>]*>").Select(m => m.Value).ToList();
        Assert.Equal(5, items.Count);
        Assert.Contains("Jira Cloud", items[^1]);

        var radio = ElementByName(Xaml, "WalkthroughExportFormatRadio");
        Assert.Contains("PowerPoint (.pptx)", radio);
    }

    [Fact]
    public void X8_Layout_StillSeventeenColumns_AndPreviewRowsGainTheDock()
    {
        var xaml = Xaml;
        var mainGridStart = xaml.IndexOf("x:Name=\"MainGrid\"", StringComparison.Ordinal);
        Assert.True(mainGridStart >= 0, "MainGrid exists");
        var columns = ExtractElement(xaml.Substring(mainGridStart), "<Grid.ColumnDefinitions>", "Grid.ColumnDefinitions");
        Assert.Equal(17, Regex.Matches(columns, "<ColumnDefinition x:Name=\"(\\w+)\"").Count);
        Assert.Contains("<ColumnDefinition x:Name=\"EditorColumn\" Width=\"3*\"/>", columns);
        Assert.Contains("<ColumnDefinition x:Name=\"PreviewColumn\" Width=\"7*\"/>", columns);

        var grid = xaml.Substring(xaml.IndexOf("<Grid Grid.Column=\"6\"", StringComparison.Ordinal));
        var rows = ExtractElement(grid, "<Grid.RowDefinitions>", "Grid.RowDefinitions");
        var heights = Regex.Matches(rows, @"<RowDefinition\b[^>]*Height=""([^""]+)""").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { "Auto", "*", "Auto", "Auto" }, heights);
        Assert.Contains("Grid.Row=\"1\"", StartTag(xaml, "PreviewBrowser"));
        Assert.Contains("Grid.Row=\"2\"", StartTag(xaml, "InsightsDockSplitter"));
        Assert.Contains("Grid.Row=\"3\"", StartTag(xaml, "InsightsDock"));
        Assert.Contains("Visibility=\"Collapsed\"", StartTag(xaml, "InsightsDock"));
    }

    [Theory]
    [InlineData("LintHealthStatusButton")]
    [InlineData("WorkspaceLinkStatusButton")]
    public void X8_StatusChips_AreCollapsed_AndBeforeTheDiagnosticIndicator(string name)
    {
        var xaml = Xaml;
        Assert.Contains("Visibility=\"Collapsed\"", StartTag(xaml, name));
        AssertAfter(xaml, name, "DiagnosticIndicatorButton");
    }

    // ---------- S1–S8: security wiring ----------

    [Fact]
    public void S1_NoKeyTextInsideLoggerCalls()
    {
        var offending = new List<string>();
        foreach (var partial in V210Partials)
        {
            var text = Source(partial);
            foreach (Match call in Regex.Matches(text, @"_logger\??\.Log\w*\("))
            {
                var args = StripStringLiterals(CallArguments(text, call.Index + call.Length - 1));
                if (Regex.IsMatch(args, @"secret|Secret|password|Password|token|Token|apiKey|ApiKey|\.Text\b|Source\b"))
                {
                    offending.Add($"{partial}: {args.Trim()}");
                }
            }
        }
        Assert.True(offending.Count == 0, "Logger calls pass a key- or source-named value: " + string.Join(" | ", offending));
    }

    [Fact]
    public void S2_V210Partials_NeverStartProcessesOrLaunchUris()
    {
        foreach (var partial in V210Partials)
        {
            var code = Regex.Replace(Source(partial), @"^\s*///.*$|//.*$", string.Empty, RegexOptions.Multiline);
            Assert.DoesNotContain("Process.Start", code);
            Assert.DoesNotContain("ProcessStartInfo", code);
            Assert.DoesNotContain("LaunchUriAsync", code);
        }
    }

    [Fact]
    public void S3_Engine_HasNoNetworkCode()
    {
        var offending = EngineFiles
            .Where(f => Regex.IsMatch(Regex.Replace(File.ReadAllText(f), @"^\s*///.*$|//.*$", string.Empty, RegexOptions.Multiline),
                @"\bHttpClient\b|\bWebRequest\b|\bTcpClient\b|\bDns\.|\bSystem\.Net\.Sockets\b"))
            .Select(Path.GetFileName)
            .ToList();
        Assert.True(offending.Count == 0, "Network code in the engine: " + string.Join(", ", offending));
    }

    [Fact]
    public void S4_WikiRest_IsGatedBySecretAndPolicy()
    {
        Assert.True(DistributionPolicy.Standalone.AllowsWikiRestSync);
        Assert.Contains("WikiRestSyncGate.Check(", Source("MainWindow.V210Wiki.cs"));
        Assert.Contains("AllowsWikiRestSync", Service("IWikiPullClient.cs"));
    }

    [Fact]
    public void S5_ConfluenceAdapter_ProhibitsDtds()
    {
        var adapter = File.ReadAllText(Path.Combine(EngineFolder, "Wiki", "ConfluenceRoundTripAdapter.cs"));
        Assert.Contains("DtdProcessing.Prohibit", adapter);
        Assert.DoesNotContain("DtdProcessing.Parse", adapter);
    }

    [Fact]
    public void S6_HtmlBundle_HasTheStrictCsp()
    {
        var writer = File.ReadAllText(Path.Combine(EngineFolder, "Workspace", "WorkspaceHtmlBundleWriter.cs"));
        Assert.Contains("default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:", writer);
    }

    [Fact]
    public void S7_CliRenderer_BlocksDnsResolution()
    {
        var renderer = File.ReadAllText(Path.Combine(EngineFolder, "Cli", "HeadlessBrowserRenderer.cs"));
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND", renderer);
    }

    [Theory]
    [InlineData("// v2.1 visual diff: BEGIN", "// v2.1 visual diff: END")]
    [InlineData("// v2.1 lint hotspots: BEGIN", "// v2.1 lint hotspots: END")]
    [InlineData("// v2.1 workspace links: BEGIN", "// v2.1 workspace links: END")]
    public void S8_V210RendererCode_UsesSafeSinksOnly(string begin, string end)
    {
        var code = Between(Renderer, begin, end);
        foreach (var sink in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function(" })
        {
            Assert.DoesNotContain(sink, code);
        }
    }

    // ---------- W1–W14: host wiring ----------

    [Theory]
    [InlineData("DiagramDiffModeChanged")]
    [InlineData("DiagramDiffFilterChanged")]
    [InlineData("DiagramDiffElementClick")]
    [InlineData("LintHotspotClick")]
    public void W1_WebView_DispatchesV210Messages(string constant)
    {
        var dispatch = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleWebMessage(");
        Assert.Contains($"case WebMessageTypes.{constant}:", dispatch);
        Assert.Contains("'" + (typeof(WebMessageTypes).GetField(constant)!.GetValue(null) as string) + "'", Renderer);
    }

    [Fact]
    public void W1_DiffFilter_ReadsRawJson()
    {
        var dispatch = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleWebMessage(");
        var at = dispatch.IndexOf("case WebMessageTypes.DiagramDiffFilterChanged:", StringComparison.Ordinal);
        var end = dispatch.IndexOf("break;", at, StringComparison.Ordinal);
        var arm = dispatch.Substring(at, end - at);
        Assert.Contains("V210WebMessages.ReadDiagramDiffFilterChanged(", arm);
        Assert.Contains("_lastWebMessageJson", arm);
    }

    [Fact]
    public void W2_ReadyFlag_IsStillSetOnce()
    {
        Assert.Equal(1, Regex.Matches(Source("MainWindow.WebView.cs"), @"_isWebViewReady = true").Count);
    }

    [Fact]
    public void W3_V210Keys_AreDispatchedOnHostAndPage()
    {
        var ui = Source("MainWindow.UI.cs");
        var v180 = ui.IndexOf("TryHandleV180Key(e)", StringComparison.Ordinal);
        var v210 = ui.IndexOf("TryHandleV210Key(e)", StringComparison.Ordinal);
        Assert.True(v180 >= 0 && v210 > v180, $"v180 {v180}, v210 {v210}");
        Assert.Contains("private bool TryHandleV210Key(", Source("MainWindow.V210Insights.cs"));

        var forwarded = ExtractBody(Source("MainWindow.WebView.cs"), "private void HandleForwardedKey(");
        Assert.Matches(new Regex(@"case ""F7"" when [^:]*ShiftKey"), forwarded);
        Assert.Matches(new Regex(@"case ""F7"" when [^:]*AltKey"), forwarded);
        Assert.Matches(new Regex(@"case ""Q"" when [^:]*CtrlKey"), forwarded);
    }

    [Fact]
    public void W4_Escape_ClosesTheDock_AfterWalkthroughPresentationAndDiff()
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
        Order(ExtractBody(Source("MainWindow.UI.cs"), "private void MainWindow_KeyDown("),
            "TryExitWalkthroughOnEscape()", "TryExitPresentationOnEscape()", "TryExitDiagramHistoryOnEscape()", "TryCloseInsightsDockOnEscape()");
    }

    [Fact]
    public void W5_App_RegistersTheV210Services()
    {
        var app = Source("App.xaml.cs");
        foreach (var service in new[] { "GitRepositoryService", "LocalVersionStore", "WorkspaceLinkGraphService", "LintEngine", "InsightsSettingsService" })
        {
            Assert.Matches(new Regex(@"AddSingleton[^;]*\b" + service + @"\b"), app);
        }
    }

    [Fact]
    public void W6_ShortcutCatalog_HasTheV210Gestures_WithoutConflicts()
    {
        Assert.Empty(ShortcutCatalog.FindWindowConflicts());
        Assert.Equal("Shift+F7", ShortcutCatalog.FindWindowShortcut("Tools.LintDiagram")?.Gesture);
        Assert.Equal("Alt+F7", ShortcutCatalog.FindWindowShortcut("Tools.CheckWorkspaceLinks")?.Gesture);
        Assert.Equal("Ctrl+Shift+Q", ShortcutCatalog.FindWindowShortcut("View.InsightsDock")?.Gesture);
        Assert.Equal("Ctrl+Shift+G", ShortcutCatalog.FindWindowShortcut("Tools.GitDiagramHistory")?.Gesture);
        var page = ShortcutCatalog.InScope(ShortcutScope.Page).ToList();
        foreach (var (gesture, id) in new[] { ("S", "Diff.SideBySide"), ("O", "Diff.Overlay"), ("F", "Diff.Fit"), ("0", "Diff.Reset") })
        {
            Assert.Contains(page, s => s.CommandId == id && s.Gesture == gesture);
        }
    }

    [Theory]
    [InlineData("Tools.LintDiagram")]
    [InlineData("Tools.LintWorkspace")]
    [InlineData("Tools.LintFixAll")]
    [InlineData("Tools.CreateLintConfig")]
    [InlineData("Tools.CheckWorkspaceLinks")]
    [InlineData("Tools.SaveLocalVersion")]
    [InlineData("View.InsightsDock")]
    [InlineData("View.DiffSideBySide")]
    [InlineData("View.DiffOverlay")]
    [InlineData("File.ExportPrReview")]
    [InlineData("File.WorkspaceBatchExport")]
    [InlineData("File.ExportWalkthroughPptx")]
    [InlineData("File.ExportWiki")]
    [InlineData("File.ImportFromWiki")]
    [InlineData("File.WikiPullCompare")]
    public void W6_CommandPalette_HasTheV210Commands_AndDispatchesThem(string id)
    {
        Assert.Single(CommandPaletteService.BuiltInCatalog, e => e.Id == id);
        Assert.Contains($"[\"{id}\"]", Source("MainWindow.CommandPalette.cs"));
    }

    [Fact]
    public void W7_SessionJson_GainsNothing_DockStateUsesInsightsSettings()
    {
        var properties = typeof(SessionState).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        Assert.Equal(6, properties.Length);
        Assert.Contains("InsightsSettingsService", Source("MainWindow.V210Insights.cs"));
        Assert.Contains("SaveDockOpen(", Source("MainWindow.V210Insights.cs"));
        Assert.Contains("SaveDockHeight(", Source("MainWindow.V210Insights.cs"));
    }

    [Fact]
    public void W8_NoNewPackageReferences()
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
        var tests = File.ReadAllText(FindRepoFile("MermaidDiagramApp.Tests", "MermaidDiagramApp.Tests.csproj"));
        var testPackages = Regex.Matches(tests, @"<PackageReference Include=""([^""]+)""").Select(m => m.Groups[1].Value).OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "coverlet.collector", "FsCheck.Xunit", "Microsoft.NET.Test.Sdk", "Moq", "xunit", "xunit.runner.visualstudio" }
            .OrderBy(p => p, StringComparer.Ordinal), testPackages);
    }

    [Fact]
    public void W9_V210PartialsAndEngine_UseSystemMath()
    {
        var offending = V210Partials.Select(p => (Name: p, Text: Source(p)))
            .Concat(EngineFiles.Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))))
            .Concat(new[] { (Name: "WorkspaceWebViewRendererAdapter.cs", Text: Service("WorkspaceWebViewRendererAdapter.cs")) })
            .Where(f => Regex.IsMatch(f.Text, @"[^.\w]Math\."))
            .Select(f => f.Name)
            .ToList();
        Assert.True(offending.Count == 0, "Use System.Math.* in: " + string.Join(", ", offending));
    }

    [Fact]
    public void W10_Engine_HasNoWinRt()
    {
        var offending = EngineFiles
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\b(Windows\.Storage|Windows\.ApplicationModel|Windows\.UI|Microsoft\.UI|Microsoft\.Web\.WebView2)\b"))
            .Select(Path.GetFileName)
            .ToList();
        Assert.True(offending.Count == 0, "WinRT in the engine: " + string.Join(", ", offending));
    }

    [Theory]
    [InlineData("DiffExportInfoBar")]
    [InlineData("LintFixInfoBar")]
    [InlineData("WorkspaceExportInfoBar")]
    [InlineData("WikiSyncInfoBar")]
    public void W11_NewInfoBars_AreClosed_AndAttached(string name)
    {
        Assert.Contains("IsOpen=\"False\"", StartTag(Xaml, name));
        var attach = ExtractBody(Source("MainWindow.InfoBarLayout.cs"), "private void InitializeInfoBarLayoutSync(");
        Assert.Matches(new Regex(@"\b" + name + @"\b"), attach);
        Assert.DoesNotMatch(new Regex(@"\b" + name + @"\.Visibility\s*="), AllMainWindowSources);
    }

    public static IEnumerable<object[]> GuardedHandlers() => new[]
    {
        "InsightsTabSelector_SelectionChanged", "LintSeverityFilterCombo_SelectionChanged", "LintScopeCombo_SelectionChanged",
        "WorkspaceLinksFilterBox_TextChanged", "WorkspaceLinksScopeCombo_SelectionChanged", "DiffChangesFilterCombo_SelectionChanged",
        "DiagramHistoryRefComboBox_SelectionChanged", "PublishJiraTargetCombo_SelectionChanged"
    }.Select(h => new object[] { h });

    [Theory]
    [MemberData(nameof(GuardedHandlers))]
    public void W12_StateChangeHandlers_StartWithTheInitGuard(string handler)
    {
        Assert.Contains($"=\"{handler}\"", Xaml);
        var body = ExtractBody(AllMainWindowSources, $"void {handler}(").TrimStart();
        Assert.StartsWith("if (!_isWindowInitialized) return;", body);
    }

    [Fact]
    public void W13_LocalVersion_IsCapturedAfterSave_UnderTheDataFolder()
    {
        var fileOps = Source("MainWindow.FileOps.cs");
        Assert.Contains("CaptureLocalVersion(", fileOps);
        Assert.Contains("LocalVersionReason.Save", fileOps);
        Assert.Contains("UpdateWorkspaceGraphAfterSave(", fileOps);
        var all = AllMainWindowSources + Source("App.xaml.cs");
        Assert.Contains("GetDataFile(LocalVersionStore.FolderName)", all);
    }

    [Fact]
    public void W14_LintFixes_AreOneUndoableEdit_WithALocalVersionFirst()
    {
        var lint = Source("MainWindow.V210Lint.cs");
        Assert.Contains("LintAutoFixService.", lint);
        var capture = lint.IndexOf("LocalVersionReason.BeforeAutoFix", StringComparison.Ordinal);
        var apply = lint.IndexOf("TryApplySourceEdit(", StringComparison.Ordinal);
        var journal = lint.IndexOf("RecordSourceEditInJournal(", StringComparison.Ordinal);
        Assert.True(capture >= 0 && apply > capture && journal > apply, $"capture {capture}, apply {apply}, journal {journal}");
        Assert.DoesNotContain("CodeEditor.Text =", lint);
    }

    // ---------- R1–R5: renderer ----------

    [Theory]
    [InlineData("// v2.1 visual diff: BEGIN")]
    [InlineData("// v2.1 visual diff: END")]
    [InlineData("// v2.1 lint hotspots: BEGIN")]
    [InlineData("// v2.1 lint hotspots: END")]
    [InlineData("// v2.1 workspace links: BEGIN")]
    [InlineData("// v2.1 workspace links: END")]
    [InlineData("/* v2.1 visual diff */")]
    [InlineData("/* v2.1 lint hotspots */")]
    [InlineData("/* v2.1 workspace links */")]
    [InlineData("function createPanZoom(")]
    [InlineData("window.setDiagramDiffMode")]
    [InlineData("window.setDiagramDiffFilter")]
    [InlineData("window.focusDiagramDiffElement")]
    [InlineData("window.getDiagramDiffExportSvg")]
    [InlineData("window.setLintOverlays")]
    [InlineData("window.clearLintOverlays")]
    [InlineData("window.focusLintHotspot")]
    [InlineData("window.revealDiagramElement")]
    [InlineData("window.setBrokenLinkMarkers")]
    [InlineData("mddWikiLink")]
    [InlineData("mdd-wikilink")]
    [InlineData("mdd-lint-layer")]
    [InlineData("mdd-diff-pulse")]
    [InlineData("mdd-reveal-pulse")]
    [InlineData("mdd-diff-overlay-pane")]
    [InlineData("mdd-diff-toolbar")]
    [InlineData("DOMParser")]
    [InlineData("importNode")]
    public void R1_Renderer_HasV210Hooks(string fragment)
    {
        Assert.Contains(fragment, Renderer);
    }

    [Theory]
    [InlineData("--mdd-diff-hidden-opacity:")]
    [InlineData("--mdd-diff-removed-dash:")]
    [InlineData("--mdd-diff-pulse:")]
    [InlineData("--mdd-lint-error:")]
    [InlineData("--mdd-lint-warn:")]
    [InlineData("--mdd-lint-info:")]
    [InlineData("--mdd-lint-badge-fg:")]
    [InlineData("--mdd-reveal-pulse:")]
    [InlineData("--mdd-wikilink:")]
    [InlineData("--mdd-broken-link:")]
    public void R1_V210Tokens_ExistForBothThemes(string token)
    {
        var renderer = Renderer;
        Assert.Contains(token, ExtractCssBlock(renderer, "        body {"));
        Assert.Contains(token, ExtractCssBlock(renderer, "        body.light-theme {"));
    }

    [Fact]
    public void R1_LintTokenValues_FollowThePrimerPalette()
    {
        var renderer = Renderer;
        var dark = ExtractCssBlock(renderer, "        body {");
        var light = ExtractCssBlock(renderer, "        body.light-theme {");
        Assert.Contains("--mdd-lint-error: #f85149;", dark);
        Assert.Contains("--mdd-lint-warn: #d29922;", dark);
        Assert.Contains("--mdd-lint-info: #58a6ff;", dark);
        Assert.Contains("--mdd-lint-error: #cf222e;", light);
        Assert.Contains("--mdd-lint-warn: #9a6700;", light);
        Assert.Contains("--mdd-lint-info: #0969da;", light);
    }

    [Fact]
    public void R2_EarlierRendererContracts_StillHold()
    {
        var renderer = Renderer;
        foreach (var literal in new[]
                 {
                     "window.enterDiagramDiff", "window.updateDiagramDiff", "window.exitDiagramDiff", "window.getDiagramDiffSvgs",
                     "window.isDiagramDiffOpen", "id=\"mdd-diff-view\"", "'diagramDiffExit'", "'diagramDiffPreferences'", "data-edge-from",
                     "--mdd-diff-added: #3fb950;", "--mdd-diff-added: #1a7f37;", "stripCanvasDecorations", "window.getDiagramSvgAt",
                     "findDiagramNode", "findCluster", "'workspaceNavigateLink'", "// v2.0 walkthrough: BEGIN", "// v1.9 plugin runtime: BEGIN"
                 })
        {
            Assert.Contains(literal, renderer);
        }
        var load = ExtractBody(renderer, "function loadLibraries");
        Assert.Contains("Promise.all", load);
        Assert.DoesNotContain("await loadScript(", load);
        Assert.DoesNotContain("Markdig", renderer);
    }

    [Fact]
    public void R3_NewSelectors_UseTokensOnly()
    {
        var renderer = Renderer;
        var problems = new List<string>();
        foreach (var marker in new[] { "/* v2.1 visual diff */", "/* v2.1 lint hotspots */", "/* v2.1 workspace links */" })
        {
            var at = renderer.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(at >= 0, marker);
            var end = renderer.IndexOf("</style>", at, StringComparison.Ordinal);
            var next = new[] { "/* v2.1 visual diff */", "/* v2.1 lint hotspots */", "/* v2.1 workspace links */" }
                .Select(m => renderer.IndexOf(m, at + marker.Length, StringComparison.Ordinal)).Where(i => i > 0 && i < end).DefaultIfEmpty(end).Min();
            var css = renderer.Substring(at, next - at);
            foreach (Match rule in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
            {
                var selector = rule.Groups[1].Value;
                if (!Regex.IsMatch(selector, @"\.mdd-(lint-|wikilink|reveal-|diff-|broken-link)")) continue;
                var body = Regex.Replace(rule.Groups[2].Value, @"var\([^)]*\)", string.Empty);
                if (Regex.IsMatch(body, @"#[0-9A-Fa-f]{3,8}\b|\brgba?\(|\bhsla?\(|:\s*(red|green|blue|black|white|orange|yellow)\b"))
                {
                    problems.Add(selector.Trim());
                }
            }
        }
        Assert.True(problems.Count == 0, "Literal colours in v2.1 rules: " + string.Join(" | ", problems));
    }

    [Fact]
    public void R4_ReducedMotionAndForcedColors_CoverTheNewClasses()
    {
        var renderer = Renderer;
        var reduced = string.Concat(Regex.Matches(renderer, @"@media \(prefers-reduced-motion: reduce\)\s*\{").Select(m => MediaBlock(renderer, m.Index)));
        foreach (var cls in new[] { ".mdd-diff-pulse", ".mdd-reveal-pulse", ".mdd-lint-badge" })
        {
            Assert.Contains(cls, reduced);
        }
        var forced = string.Concat(Regex.Matches(renderer, @"@media \(forced-colors: active\)\s*\{").Select(m => MediaBlock(renderer, m.Index)));
        Assert.Contains(".mdd-lint-", forced);
        Assert.Contains(".mdd-diff-", forced);
    }

    [Fact]
    public void R5_StripCanvasDecorations_RemovesTheV210Layers()
    {
        var renderer = Renderer;
        var strip = renderer.Substring(renderer.IndexOf("function stripCanvasDecorations", StringComparison.Ordinal));
        strip = strip.Substring(0, System.Math.Min(strip.Length, 6000));
        foreach (var cls in new[] { "mdd-lint-layer", "mdd-reveal-pulse", "mdd-diff-pulse", "mdd-canvas-inline-editor", "mdd-canvas-context" })
        {
            Assert.Contains(cls, strip);
        }
    }

    // ---------- V1: version 2.1.0 everywhere ----------

    [Fact]
    public void V1_VersionIs210_Everywhere()
    {
        var project = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        Assert.Contains("<Version>2.1.0</Version>", project);
        Assert.Contains("<AssemblyVersion>2.1.0.0</AssemblyVersion>", project);
        Assert.Contains("<FileVersion>2.1.0.0</FileVersion>", project);
        Assert.Matches(new Regex(@"<Identity\b[^>]*Version=""2\.1\.0\.0"""), File.ReadAllText(FindRepoFile("MermaidDiagramApp", "Package.appxmanifest")));
        Assert.Contains("#define MyAppVersion \"2.1.0\"", File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss")));
        var cli = File.ReadAllText(FindRepoFile("MermaidDiagramCli", "MermaidDiagramCli.csproj"));
        Assert.Contains("<Version>2.1.0</Version>", cli);
        Assert.Contains("<AssemblyVersion>2.1.0.0</AssemblyVersion>", cli);
        Assert.Contains("<FileVersion>2.1.0.0</FileVersion>", cli);
        Assert.Equal("2.1.0", AppUpdateService.FallbackCurrentVersion);
        Assert.Equal("2.1.0", AppVersionInfo.FallbackVersion);
        Assert.Contains("private const string DefaultAppVersion = \"2.1.0\";", Service("CommentableHtmlSnapshotService.cs"));
        Assert.Contains("MermaidDiagram/2.1.0", Service("LanCoEditClientService.cs"));
        Assert.Contains("AppVersion { get; set; } = \"2.1.0\";", Service("DrawioXmlWriter.cs"));
        Assert.Contains("AppVersion { get; init; } = \"2.1.0\";", Service("DrawioInteropService.cs"));
        Assert.Contains("AppVersion { get; set; } = \"2.1.0\";", Source(Path.Combine("Models", "DrawioModels.cs")));

        var readme = File.ReadAllText(FindRepoFile(string.Empty, "readme.md"));
        Assert.Contains("What's new in 2.1.0", readme);
        Assert.Contains("What's new in 2.0.2", readme);
        var guide = File.ReadAllText(FindRepoFile("docs", "USER_GUIDE.md"));
        foreach (var literal in new[] { "## 21. New in Version 2.1.0", "`Shift+F7`", "`Alt+F7`", "`Ctrl+Shift+Q`", ".mermaidlint.json", "mermaid-diagram-cli" })
        {
            Assert.Contains(literal, guide);
        }
        Assert.Contains("What's new in 2.1.0", File.ReadAllText(FindRepoFile("store", "STORE_LISTING.md")));
    }

    // ---------- Helpers ----------

    private static void AssertAfter(string xaml, string anchorName, string name)
    {
        var anchor = xaml.IndexOf($"x:Name=\"{anchorName}\"", StringComparison.Ordinal);
        var item = xaml.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
        Assert.True(anchor >= 0 && item > anchor, $"{name} ({item}) must come after {anchorName} ({anchor})");
    }

    private static string Between(string text, string begin, string end)
    {
        var a = text.IndexOf(begin, StringComparison.Ordinal);
        var b = text.IndexOf(end, StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, $"markers {begin} {a}..{b}");
        return text.Substring(a, b - a);
    }

    private static string MediaBlock(string css, int start)
    {
        var open = css.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < css.Length; i++)
        {
            if (css[i] == '{') depth++;
            else if (css[i] == '}' && --depth == 0) return css.Substring(open, i - open + 1);
        }
        return css.Substring(open);
    }

    private static string StripStringLiterals(string code) =>
        Regex.Replace(code, @"\$?@?""(?:[^""\\\r\n]|\\.)*""", m => m.Value.StartsWith("$", StringComparison.Ordinal)
            ? string.Join(" ", Regex.Matches(m.Value, @"\{([^{}]*)\}").Select(h => h.Groups[1].Value))
            : string.Empty);

    private static bool IsBuildOutput(string file)
    {
        return file.Contains("/obj/", StringComparison.Ordinal) || file.Contains("\\obj\\", StringComparison.Ordinal)
               || file.Contains("/bin/", StringComparison.Ordinal) || file.Contains("\\bin\\", StringComparison.Ordinal);
    }

    private static List<string> DataTemplates(string xaml)
    {
        var templates = new List<string>();
        var index = 0;
        while ((index = xaml.IndexOf("<DataTemplate", index, StringComparison.Ordinal)) >= 0)
        {
            templates.Add(ExtractElement(xaml.Substring(index), "<DataTemplate", "DataTemplate"));
            index += "<DataTemplate".Length;
        }
        return templates;
    }

    private static string StartTag(string xaml, string name)
    {
        var at = xaml.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
        Assert.True(at >= 0, $"x:Name=\"{name}\" not found");
        var open = xaml.LastIndexOf('<', at);
        var close = xaml.IndexOf('>', at);
        return xaml.Substring(open, close - open + 1);
    }

    private static string ElementByName(string xaml, string name)
    {
        var tag = StartTag(xaml, name);
        if (tag.EndsWith("/>", StringComparison.Ordinal)) return tag;
        var tagName = Regex.Match(tag, @"^<([\w:.]+)").Groups[1].Value;
        var start = xaml.IndexOf(tag, StringComparison.Ordinal);
        return ExtractElement(xaml.Substring(start), tag, tagName);
    }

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
            if (File.Exists(candidate)) return candidate;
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
