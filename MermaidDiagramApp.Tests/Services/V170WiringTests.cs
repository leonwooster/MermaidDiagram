using System.Text.RegularExpressions;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source, XAML, App and the preview
/// page to check that the five v1.7.0 features are wired end to end: the AI Diagram Copilot &amp;
/// Error Auto-Fixer, the Workspace Explorer with cross-file links, sequence/ER/class canvas
/// editing, Modern Diagram Studio and the PR diff exporter (GUI and CLI --diff-pr). They also guard
/// the WinUI rules the Linux stub build can't catch: no converters in MainWindow.xaml (CS1503:
/// Window isn't a FrameworkElement), especially inside DataTemplates, and theme tokens only (no hex
/// colours) in the XAML and in the new renderer CSS. Security wiring (no key in logs or fields,
/// navigation guard, no shell) is checked as text too.
/// </summary>
public class V170WiringTests
{
    private static string Source(string file) => File.ReadAllText(FindRepoFile("MermaidDiagramApp", file));

    private static string Xaml => Source("MainWindow.xaml");

    private static string Renderer => Source(Path.Combine("Assets", "UnifiedRenderer.html"));

    private static string AllMainWindowSources => string.Concat(
        Directory.GetFiles(AppFolder, "MainWindow*.cs").Select(File.ReadAllText));

    private static string AppFolder => Path.GetDirectoryName(FindRepoFile("MermaidDiagramApp", "MainWindow.xaml.cs"))!;

    private static readonly string[] V170Partials =
    {
        "MainWindow.AiCopilot.cs", "MainWindow.WorkspaceExplorer.cs", "MainWindow.CanvasEditExtended.cs",
        "MainWindow.DiagramStudio.cs", "MainWindow.PrDiff.cs", "App.CliPrDiff.cs"
    };

    public static IEnumerable<object[]> ExtendedCanvasTypes() => new[]
    {
        "CanvasSeqAddParticipant", "CanvasSeqAddMessage", "CanvasSeqEditMessage", "CanvasSeqDeleteParticipant", "CanvasSeqDeleteMessage",
        "CanvasErAddEntity", "CanvasErAddAttribute", "CanvasErConnect", "CanvasErDeleteEntity", "CanvasErDeleteRelationship",
        "CanvasClassAdd", "CanvasClassAddMember", "CanvasClassConnect", "CanvasClassDelete", "CanvasClassDeleteRelationship"
    }.Select(name => new object[] { name });

    // ---------- X1–X4: XAML safety ----------

    [Fact]
    public void X1_Xaml_XBind_NeverUsesConverter()
    {
        Assert.DoesNotMatch(new Regex(@"\{x:Bind[^}]*Converter="), Xaml);
    }

    [Fact]
    public void X2_DataTemplates_UseOnlyPlainPathsOrStaticFunctionBindings_CS1503Guard()
    {
        var templates = DataTemplates(Xaml);
        Assert.True(templates.Count >= 20, $"Expected the 14 v1.6 DataTemplates plus at least 6 new ones, got {templates.Count}");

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

    [Fact]
    public void X2_NoNewBindingConverters_OnlyTheLegacyBuilderPropertiesPanelKeepsItsFour()
    {
        // The four v1.0 {Binding … Converter} lines of the Builder properties panel are outside any
        // DataTemplate and resolve resources on a FrameworkElement (they build on Windows). v1.7 adds none.
        var uses = Regex.Matches(Xaml, @"\{Binding[^}]*Converter=[^}]*\}+").Select(m => m.Value).ToList();
        Assert.True(uses.Count <= 4, "New {Binding … Converter} in MainWindow.xaml: " + string.Join(" | ", uses));
        Assert.All(uses, u => Assert.Matches(new Regex(@"^\{Binding Selected(Node|Edge)"), u));
    }

    [Fact]
    public void X3_V170Display_IsAPureStaticHelper_AndTheDiffSelectorIsAResource()
    {
        var display = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Converters"), "V170Display.cs"));
        Assert.Contains("public static class V170Display", display);
        foreach (var member in new[]
                 {
                     "DiagramBadge(", "DiagramBadgeName(", "VisibleIf(", "ProviderLabel(", "DiffPrefix(", "LineNumber(",
                     "BrokenLinkReasonText(", "ChangeBadges(", "StudioKindLabel("
                 })
        {
            Assert.Contains(member, display);
        }
        Assert.DoesNotContain("IValueConverter", display);

        var selector = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Converters"), "AiDiffLineTemplateSelector.cs"));
        Assert.Contains("class AiDiffLineTemplateSelector : DataTemplateSelector", selector);

        var xaml = Xaml;
        var resource = Regex.Match(xaml, @"<[\w:]*AiDiffLineTemplateSelector\b[^>]*>");
        Assert.True(resource.Success, "MainWindow.xaml declares an AiDiffLineTemplateSelector resource");
        Assert.Contains("x:Key=", resource.Value);
        Assert.Contains("AddedTemplate=\"{StaticResource AiDiffAddedTemplate}\"", resource.Value);
        Assert.Contains("RemovedTemplate=\"{StaticResource AiDiffRemovedTemplate}\"", resource.Value);
        Assert.Contains("ContextTemplate=\"{StaticResource AiDiffContextTemplate}\"", resource.Value);

        // Any XAML use of V170Display is a function binding through a namespace prefix
        foreach (Match use in Regex.Matches(xaml, @"[\w:]*V170Display\."))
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
    [InlineData("AiCopilotPanel")]
    [InlineData("AiSettingsFlyout")]
    [InlineData("AiDiffReviewDialog")]
    [InlineData("ExternalLinkDialog")]
    [InlineData("ModernDiagramStudioDialog")]
    [InlineData("PrDiffExportDialog")]
    [InlineData("WorkspaceBrokenLinksExpander")]
    [InlineData("DiagramHistoryPrSummaryButton")]
    [InlineData("StatusFixWithAiButton")]
    public void X4_NewXamlBlocks_UseThemeResourcesOnly(string name)
    {
        var block = ElementByName(Xaml, name);
        Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{3,8}\b(?![;\w])"), Regex.Replace(block, @"&#x[0-9A-Fa-f]+;", string.Empty));
        Assert.DoesNotMatch(new Regex(@"(Background|Foreground|Fill|BorderBrush)=""(White|Black|Red|Green|Blue|Gray|Grey)"""), block);
        foreach (Match brush in Regex.Matches(block, @"(Background|Foreground|Fill|BorderBrush)=""([^""]+)"""))
        {
            var value = brush.Groups[2].Value;
            Assert.True(value.StartsWith("{ThemeResource ", StringComparison.Ordinal) || value == "Transparent",
                $"{brush.Groups[1].Value}=\"{value}\" in {name} must be a ThemeResource token");
        }
    }

    // ---------- X5–X8: names, handlers, menu placement, layout ----------

    [Theory]
    // menus + toolbar
    [InlineData("AiCopilotMenuItem")]
    [InlineData("ModernDiagramStudioMenuItem")]
    [InlineData("WorkspaceExplorerMenuItem")]
    [InlineData("ExportPrDiffMenuItem")]
    [InlineData("AiSettingsMenuItem")]
    [InlineData("AiPanelTool")]
    [InlineData("AiCopilotToggleButton")]
    // Copilot
    [InlineData("AiCopilotSplitterColumn")]
    [InlineData("AiCopilotColumn")]
    [InlineData("AiCopilotSplitter")]
    [InlineData("AiCopilotPanel")]
    [InlineData("AiProviderComboBox")]
    [InlineData("AiModelComboBox")]
    [InlineData("AiSettingsButton")]
    [InlineData("AiSettingsFlyout")]
    [InlineData("AiEndpointTextBox")]
    [InlineData("AiApiKeyPasswordBox")]
    [InlineData("AiSaveKeyButton")]
    [InlineData("AiRemoveKeyButton")]
    [InlineData("AiKeyStatusText")]
    [InlineData("AiTestConnectionButton")]
    [InlineData("AiTestConnectionInfoBar")]
    [InlineData("AiShowFixButtonToggle")]
    [InlineData("AiConsentInfoBar")]
    [InlineData("AiModeSelectorBar")]
    [InlineData("AiContextText")]
    [InlineData("AiPromptTextBox")]
    [InlineData("AiQuickChipsPanel")]
    [InlineData("AiRunButton")]
    [InlineData("AiCancelButton")]
    [InlineData("AiProgressRing")]
    [InlineData("AiStatusText")]
    [InlineData("AiStatusInfoBar")]
    [InlineData("AiExplanationText")]
    [InlineData("AiDiffSummaryText")]
    [InlineData("AiValidationBadge")]
    [InlineData("AiSafetyWarningsText")]
    [InlineData("AiDiffList")]
    [InlineData("AiSideBySideButton")]
    [InlineData("AiApplyButton")]
    [InlineData("AiInsertNewTabButton")]
    [InlineData("AiCopyButton")]
    [InlineData("AiDiscardButton")]
    [InlineData("AiCopilotCloseButton")]
    [InlineData("AiDiffReviewDialog")]
    [InlineData("StatusFixWithAiButton")]
    // Explorer
    [InlineData("WorkspaceExplorerFilterBox")]
    [InlineData("WorkspaceExplorerCollapseAllButton")]
    [InlineData("WorkspaceExplorerStatusText")]
    [InlineData("WorkspaceBrokenLinksExpander")]
    [InlineData("WorkspaceBrokenLinksCountText")]
    [InlineData("WorkspaceBrokenLinksList")]
    [InlineData("ExternalLinkDialog")]
    [InlineData("ExternalLinkUrlText")]
    [InlineData("ExternalLinkTrustSessionCheckBox")]
    // Studio
    [InlineData("ModernDiagramStudioDialog")]
    [InlineData("StudioSelectorBar")]
    [InlineData("StudioCategoryList")]
    [InlineData("StudioSearchBox")]
    [InlineData("StudioTemplateList")]
    [InlineData("StudioCodeTextBox")]
    [InlineData("StudioPreviewBrowser")]
    [InlineData("StudioIconList")]
    [InlineData("StudioIconCategoryComboBox")]
    [InlineData("StudioSnippetList")]
    [InlineData("StudioSnippetFieldsPanel")]
    [InlineData("StudioSnippetErrorText")]
    [InlineData("StudioInsertModeText")]
    // PR diff
    [InlineData("PrDiffExportDialog")]
    [InlineData("PrDiffCompareRefsRadio")]
    [InlineData("PrDiffDriftRadio")]
    [InlineData("PrDiffBaseComboBox")]
    [InlineData("PrDiffHeadComboBox")]
    [InlineData("PrDiffScopeComboBox")]
    [InlineData("PrDiffIncludeSvgCheckBox")]
    [InlineData("PrDiffOutputFolderTextBox")]
    [InlineData("PrDiffBrowseButton")]
    [InlineData("PrDiffProgressRing")]
    [InlineData("PrDiffResultInfoBar")]
    [InlineData("PrDiffCopyMarkdownButton")]
    [InlineData("DiagramHistoryPrSummaryButton")]
    [InlineData("GenerateAddDriftMarkerCheckBox")]
    public void X5_Xaml_DeclaresV170Element(string name)
    {
        Assert.Equal(1, Regex.Matches(Xaml, $"x:Name=\"{name}\"").Count);
    }

    [Fact]
    public void X5_NewControls_HaveAutomationNames_AndLiveText()
    {
        var xaml = Xaml;
        foreach (var name in new[]
                 {
                     "AiCopilotToggleButton", "AiProviderComboBox", "AiModelComboBox", "AiSettingsButton", "AiApiKeyPasswordBox",
                     "AiPromptTextBox", "AiRunButton", "AiApplyButton", "AiCopilotCloseButton", "StatusFixWithAiButton",
                     "WorkspaceExplorerFilterBox", "WorkspaceExplorerCollapseAllButton", "StudioSearchBox", "StudioCodeTextBox",
                     "PrDiffBaseComboBox", "PrDiffCopyMarkdownButton", "DiagramHistoryPrSummaryButton", "GenerateAddDriftMarkerCheckBox"
                 })
        {
            Assert.Contains("AutomationProperties.Name=", StartTag(xaml, name));
        }
        foreach (var name in new[] { "AiStatusText", "WorkspaceBrokenLinksCountText", "PrDiffResultInfoBar" })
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
            "Unchecked", "QuerySubmitted", "PasswordChanged", "LostFocus", "GotFocus"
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
    [InlineData("AiPanelTool", "AiCopilotMenuItem_Click")]
    [InlineData("AiCopilotMenuItem", "AiCopilotMenuItem_Click")]
    [InlineData("AiSettingsMenuItem", "AiSettings_Click")]
    [InlineData("ModernDiagramStudioMenuItem", "ModernDiagramStudioMenuItem_Click")]
    [InlineData("WorkspaceExplorerMenuItem", "WorkspaceExplorerMenuItem_Click")]
    [InlineData("ExportPrDiffMenuItem", "ExportPrDiffMenuItem_Click")]
    [InlineData("StatusFixWithAiButton", "StatusFixWithAi_Click")]
    public void X6_MenuItemsAndButtons_UseTheirHandlers(string name, string handler)
    {
        Assert.Matches(new Regex($@"x:Name=""{name}""[^>]*Click=""{handler}"""), Xaml);
    }

    [Fact]
    public void X6_OldAiStubs_AreGone_AndTheirReplacementsLiveInTheCopilotPartial()
    {
        var ui = Source("MainWindow.UI.cs");
        Assert.DoesNotContain("void AiPanelTool_Click(", ui);
        Assert.DoesNotContain("void AiSettings_Click(", ui);
        Assert.DoesNotContain("AiPanelTool_Click", Xaml);
        var copilot = Source("MainWindow.AiCopilot.cs");
        Assert.Contains("void AiSettings_Click(", copilot);
        Assert.Contains("void AiCopilotMenuItem_Click(", copilot);
        Assert.Contains("void StatusFixWithAi_Click(", copilot);
        Assert.Contains("void ToggleAiCopilot(", copilot);
    }

    [Fact]
    public void X7_Menus_ArePlacedAsSpecified_AndOldShortcutsKeepTheirLabels()
    {
        var xaml = Xaml;
        var tools = ExtractElement(xaml, "<MenuBarItem x:Name=\"ToolsMenuBarItem\"", "MenuBarItem");
        Assert.Matches(new Regex(@"x:Name=""AiCopilotMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+A"""), tools);
        Assert.Matches(new Regex(@"x:Name=""ModernDiagramStudioMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+N"""), tools);
        Assert.True(tools.IndexOf("AiCopilotMenuItem", StringComparison.Ordinal) < tools.IndexOf("GenerateFromFolderMenuItem", StringComparison.Ordinal),
            "The v1.7 Tools items come before the v1.6 items");

        var viewStart = xaml.IndexOf("<MenuBarItem Title=\"View\"", StringComparison.Ordinal);
        var view = ExtractElement(xaml.Substring(viewStart), "<MenuBarItem Title=\"View\"", "MenuBarItem");
        Assert.Matches(new Regex(@"x:Name=""WorkspaceExplorerMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+B"""), view);
        Assert.Matches(new Regex(@"x:Name=""AiPanelTool""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+A"""), view);
        Assert.True(view.IndexOf("x:Name=\"OutlineMenuItem\"", StringComparison.Ordinal) < view.IndexOf("x:Name=\"WorkspaceExplorerMenuItem\"", StringComparison.Ordinal));

        // File menu: deck < pptx < pack < batch < PR diff
        var deck = xaml.IndexOf("x:Name=\"ExportSlideDeckMenuItem\"", StringComparison.Ordinal);
        var pptx = xaml.IndexOf("x:Name=\"ExportPptxMenuItem\"", StringComparison.Ordinal);
        var pack = xaml.IndexOf("x:Name=\"ExportPortablePackMenuItem\"", StringComparison.Ordinal);
        var batch = xaml.IndexOf("x:Name=\"BatchExportMenuItem\"", StringComparison.Ordinal);
        var prDiff = xaml.IndexOf("x:Name=\"ExportPrDiffMenuItem\"", StringComparison.Ordinal);
        Assert.True(deck < pptx && pptx < pack && pack < batch && batch < prDiff, $"{deck} {pptx} {pack} {batch} {prDiff}");

        // C1/C2: Ctrl+Shift+E labels only PDF items; Canvas Edit keeps Ctrl+Shift+M
        foreach (Match m in Regex.Matches(Regex.Replace(xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline), @"<[^<>]*Ctrl\+Shift\+E[^<>]*>"))
        {
            Assert.Contains("PDF", m.Value, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Matches(new Regex(@"x:Name=""CanvasEditMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+M"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""AiSettingsMenuItem""[^>]*Text=""AI Copilot Settings…""|Text=""AI Copilot Settings…""[^>]*x:Name=""AiSettingsMenuItem"""), xaml);
    }

    [Fact]
    public void X8_Layout_KeepsTheDefaultSplit_AppendsCopilotColumns_AndPasswordBoxIsNeverBound()
    {
        var xaml = Xaml;
        Assert.Contains("<ColumnDefinition x:Name=\"EditorColumn\" Width=\"3*\"/>", xaml);
        Assert.Contains("<ColumnDefinition x:Name=\"PreviewColumn\" Width=\"7*\"/>", xaml);

        var compare = xaml.IndexOf("x:Name=\"CompareColumn\"", StringComparison.Ordinal);
        var splitterColumn = xaml.IndexOf("x:Name=\"AiCopilotSplitterColumn\"", StringComparison.Ordinal);
        var column = xaml.IndexOf("x:Name=\"AiCopilotColumn\"", StringComparison.Ordinal);
        Assert.True(compare > 0 && splitterColumn > compare && column > splitterColumn, $"{compare} {splitterColumn} {column}");
        Assert.Matches(new Regex(@"<ColumnDefinition x:Name=""AiCopilotColumn""[^>]*Width=""0"""), xaml);
        Assert.Contains("Visibility=\"Collapsed\"", StartTag(xaml, "AiCopilotPanel"));

        var password = StartTag(xaml, "AiApiKeyPasswordBox");
        Assert.StartsWith("<PasswordBox", password);
        Assert.DoesNotContain("Password=\"{", password);
        Assert.Contains("AutomationProperties.Name=\"API key\"", password);
        Assert.DoesNotContain("HelpText", password);
    }

    // ---------- S1–S8: security wiring ----------

    [Fact]
    public void S1_NoKeyOrPasswordTextInsideLoggerCalls()
    {
        var files = Directory.GetFiles(AppFolder, "MainWindow*.cs")
            .Concat(Directory.GetFiles(AppFolder, "App*.cs"))
            .Concat(Directory.GetFiles(Path.Combine(AppFolder, "Services"), "Ai*.cs"));
        var offending = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (Match call in Regex.Matches(text, @"_logger\??\.Log\w*\("))
            {
                var args = CallArguments(text, call.Index + call.Length - 1);
                if (Regex.IsMatch(args, @"ApiKey|apiKey|Password")) offending.Add($"{Path.GetFileName(file)}: {args.Trim()}");
            }
        }
        Assert.True(offending.Count == 0, "Logger calls mention a key/password: " + string.Join(" | ", offending));
    }

    [Fact]
    public void S2_PasswordIsReadOnSave_PassedToTheStore_AndCleared()
    {
        var copilot = Source("MainWindow.AiCopilot.cs");
        Assert.Contains("AiApiKeyPasswordBox.Password = string.Empty", copilot);
        Assert.Contains("TrySetSecret(", copilot);
        Assert.DoesNotMatch(new Regex(@"_[a-zA-Z]*\s*=\s*AiApiKeyPasswordBox\.Password"), copilot);
        // The key reaches the redactor of the copilot service and the legacy key is migrated at startup
        Assert.Contains("knownSecrets", copilot);
        Assert.Contains("AiLegacyConfigMigrator.Migrate(", copilot);
        Assert.Contains("AiProviderClientFactory.Create(", copilot);
    }

    [Fact]
    public void S3_ProviderClients_KeepKeysOutOfUrls_AndRedactErrors()
    {
        var gemini = Source(Path.Combine("Services", "GeminiProviderClient.cs"));
        Assert.Contains("x-goog-api-key", gemini);
        Assert.DoesNotContain("?key=", gemini);
        Assert.DoesNotContain("&key=", gemini);
        Assert.Contains("anthropic-version", Source(Path.Combine("Services", "AnthropicProviderClient.cs")));
        Assert.Contains("AiSecretRedactor.Redact(", Source(Path.Combine("Services", "AiHttpProviderClientBase.cs")));
    }

    [Fact]
    public void S4_Dpapi_IsCurrentUserOnly_AndOnlyTheStoreNamesTheSecretFile()
    {
        var dpapi = Source(Path.Combine("Services", "DpapiAiDataProtector.cs"));
        Assert.Contains("CryptProtectData", dpapi);
        Assert.Contains("CryptUnprotectData", dpapi);
        Assert.Contains("CRYPTPROTECT_UI_FORBIDDEN", dpapi);
        Assert.DoesNotContain("CRYPTPROTECT_LOCAL_MACHINE", dpapi);

        foreach (var file in Directory.GetFiles(AppFolder, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) continue;
            if (Path.GetFileName(file) == "ProtectedFileAiSecretStore.cs") continue;
            Assert.DoesNotContain("\"ai-secrets", File.ReadAllText(file));
        }

        var settings = Source(Path.Combine("Services", "AiCopilotSettingsService.cs"));
        Assert.DoesNotMatch(new Regex(@"""[^""\r\n]*(Secret|ApiKey)[^""\r\n]*"""), settings);
    }

    [Fact]
    public void S5_S6_LogSinkRedacts_AndGitIgnoreCoversSecrets()
    {
        Assert.Contains("RedactSecrets(", Source(Path.Combine("Services", "Logging", "RollingFileLogSink.cs")));
        var gitignore = File.ReadAllText(FindRepoFile(string.Empty, ".gitignore"));
        Assert.Contains("ai-secrets.dat", gitignore);
        Assert.Contains("ai-config.json", gitignore);
    }

    [Fact]
    public void S7_PreviewNeverNavigates_LinksGoThroughTheResolver()
    {
        var webView = Source("MainWindow.WebView.cs");
        Assert.Matches(new Regex(@"NavigationStarting\s*\+=\s*PreviewBrowser_NavigationStarting"), webView);
        Assert.Matches(new Regex(@"NewWindowRequested\s*\+=\s*PreviewBrowser_NewWindowRequested"), webView);
        Assert.Equal(1, Regex.Matches(webView, @"_isWebViewReady = true").Count);

        var explorer = Source("MainWindow.WorkspaceExplorer.cs");
        var guard = ExtractBody(explorer, "private void PreviewBrowser_NavigationStarting(");
        Assert.Contains("Cancel = true", guard);
        Assert.Contains("UnifiedRenderer.html", guard);
        Assert.DoesNotContain("_isWebViewReady", guard);

        Assert.Contains("CrossFileLinkResolverService", explorer);
        Assert.Contains("docId", ExtractBody(explorer, "private void HandleWorkspaceNavigateLink("));
        Assert.Contains("WorkspaceWebMessages.ReadNavigateLink(", explorer);

        foreach (var file in V170Partials)
        {
            var text = Source(file);
            Assert.DoesNotContain("Launcher.LaunchFileAsync", text);
            if (file != "MainWindow.WorkspaceExplorer.cs") Assert.DoesNotContain("LaunchUriAsync", text);
        }
        var external = explorer.IndexOf("CrossFileLinkKind.ExternalUrl", StringComparison.Ordinal);
        var launch = explorer.IndexOf("LaunchUriAsync", StringComparison.Ordinal);
        Assert.True(external >= 0 && launch > external, "LaunchUriAsync is only reached behind CrossFileLinkKind.ExternalUrl");
    }

    [Fact]
    public void S8_GitRuns_WithArgumentListsOnly_AndValidatedRefs()
    {
        foreach (var file in new[] { "PrDiagramDiffService.cs", "IGitCommandRunner.cs" })
        {
            var text = Source(Path.Combine("Services", file));
            Assert.DoesNotContain(".Arguments =", text);
            Assert.DoesNotContain("UseShellExecute = true", text);
            Assert.DoesNotContain("cmd.exe", text);
            Assert.DoesNotContain("powershell", text, StringComparison.OrdinalIgnoreCase);
        }
        var diff = Source(Path.Combine("Services", "PrDiagramDiffService.cs"));
        Assert.Contains("\"--\"", diff);
        Assert.Contains("--literal-pathspecs", diff);
        Assert.Contains("^{commit}", diff);
        Assert.Contains("IsSafeRefName(", diff);

        foreach (var file in V170Partials)
        {
            var text = Source(file);
            Assert.DoesNotContain(".Arguments =", text);
            Assert.DoesNotContain("UseShellExecute = true", text);
        }
    }

    // ---------- W1–W10: C# wiring ----------

    [Theory]
    [InlineData("case WebMessageTypes.WorkspaceNavigateLink")]
    [InlineData("case WebMessageTypes.AiFixRequest")]
    [InlineData("case WebMessageTypes.MermaidValidation")]
    [InlineData("\"A\" when key.CtrlKey && key.ShiftKey")]
    [InlineData("\"B\" when key.CtrlKey && key.ShiftKey")]
    [InlineData("\"N\" when key.CtrlKey && key.ShiftKey")]
    public void W1_WebView_DispatchesV170MessagesAndKeys(string fragment)
    {
        Assert.Contains(fragment, Source("MainWindow.WebView.cs"));
    }

    [Theory]
    [MemberData(nameof(ExtendedCanvasTypes))]
    public void W1_WebView_DispatchesEveryExtendedCanvasMessage(string constant)
    {
        Assert.Contains($"case WebMessageTypes.{constant}", Source("MainWindow.WebView.cs"));
    }

    [Fact]
    public void W1_ForwardedKeys_CallTheV170Actions_AndTheReadyFlagIsSetOnce()
    {
        var webView = Source("MainWindow.WebView.cs");
        var keys = ExtractBody(webView, "private void HandleForwardedKey(");
        Assert.Contains("ToggleAiCopilot", keys);
        Assert.Contains("ToggleWorkspaceExplorer", keys);
        Assert.Contains("ShowModernDiagramStudioAsync()", keys);
        Assert.Equal(1, Regex.Matches(webView, @"_isWebViewReady = true").Count);
        Assert.Contains("if (_isWebViewReady) return;", webView);
    }

    [Fact]
    public void W2_PreviewKeyDown_CallsTheV170KeysAfterTheV160Keys()
    {
        var ui = Source("MainWindow.UI.cs");
        var keyDown = ExtractBody(ui, "private void MainWindow_PreviewKeyDown(");
        var v160 = keyDown.IndexOf("TryHandleV160Key(e)", StringComparison.Ordinal);
        var v170 = keyDown.IndexOf("TryHandleV170Key(e)", StringComparison.Ordinal);
        Assert.True(v160 >= 0 && v170 > v160, $"V160 {v160}, V170 {v170}");

        var v170Key = ExtractBody(ui, "private bool TryHandleV170Key(");
        Assert.Contains("VirtualKey.A", v170Key);
        Assert.Contains("VirtualKey.B", v170Key);
        Assert.Contains("VirtualKey.N", v170Key);
        Assert.Contains("IsContentDialogOpen()", v170Key);
        Assert.Contains("ToggleAiCopilot()", v170Key);
        Assert.Contains("ToggleWorkspaceExplorer()", v170Key);
        Assert.Contains("ShowModernDiagramStudioAsync()", v170Key);
    }

    [Theory]
    [MemberData(nameof(ExtendedCanvasTypes))]
    public void W3_ExtendedCanvasHandlers_CheckDocId_UseTheService_AndApplyOneEdit(string constant)
    {
        var body = ExtractBody(Source("MainWindow.CanvasEditExtended.cs"), $"private void Handle{constant}(");
        Assert.Contains("docId", body);
        Assert.Contains("MermaidExtendedCanvasEditService.", body);
        Assert.Contains("ApplyCanvasEdit(", body);
        Assert.Contains("IsCanvasMessageForActiveTab(", body);
    }

    [Fact]
    public void W3_CanvasMap_TravelsWithTheRender_AndPreferencesReadBothReaders()
    {
        Assert.Contains("\\\"canvasMap\\\":", Source("MainWindow.ScrollSync.cs"));
        Assert.Contains("\\\"edgeMap\\\":", Source("MainWindow.ScrollSync.cs"));
        Assert.Contains("MermaidExtendedCanvasEditService.SerializeCanvasMap(", Source("MainWindow.CanvasEditExtended.cs") + Source("MainWindow.CanvasEdit.cs"));
        var all = AllMainWindowSources;
        Assert.Contains("CanvasWebMessages.ReadPreferences(", all);
        Assert.Contains("ExtendedCanvasWebMessages.ReadPreferences(", all);
        Assert.Contains("Press Ctrl+Z to undo", Source("MainWindow.CanvasEditExtended.cs"));
    }

    [Fact]
    public void W4_AiApplyAndStudioInsert_AreOneUndoableEdit()
    {
        var copilot = Source("MainWindow.AiCopilot.cs");
        Assert.Contains("TryApplySourceEdit(", ExtractBody(copilot, "private void ApplyAiResult("));
        Assert.Contains("MermaidInsertionPlanner.PlanInsert(", copilot);
        Assert.Contains("The diagram changed since you asked. Run again.", copilot);
        Assert.Contains("mddValidateMermaid", copilot);
        Assert.Contains("setAiFixAvailable", copilot);
        Assert.Contains("OpenSourceInNewTabAsync(", copilot);

        var studio = Source("MainWindow.DiagramStudio.cs");
        Assert.Contains("MermaidInsertionPlanner.PlanInsert(", studio);
        Assert.Contains("TryApplySourceEdit(", studio);
        Assert.Contains("OpenSourceInNewTabAsync(", studio);
        Assert.Matches(new Regex(@"private (async )?Task OpenSourceInNewTabAsync\(string source, ContentType contentType"), Source("MainWindow.CodebaseGenerator.cs"));
    }

    [Fact]
    public void W5_App_RunsPrDiffBeforeExport_AndRegistersTheV170Services()
    {
        var app = Source("App.xaml.cs");
        var launched = ExtractBody(app, "protected override void OnLaunched(");
        var prDiff = launched.IndexOf("TryRunCliPrDiff()", StringComparison.Ordinal);
        var export = launched.IndexOf("TryRunCliExport()", StringComparison.Ordinal);
        Assert.True(prDiff >= 0 && export > prDiff, $"TryRunCliPrDiff {prDiff}, TryRunCliExport {export}");

        foreach (var service in new[]
                 {
                     "IAiSecretStore", "AiCopilotSettingsService", "WorkspaceExplorerService", "CrossFileLinkResolverService",
                     "WorkspaceExplorerSettingsService", "StudioSettingsService", "PrDiffSettingsService"
                 })
        {
            Assert.Contains(service, app);
        }
        Assert.Contains("AiSecretStoreFactory.CreateDefault()", app);
    }

    [Fact]
    public void W6_CliPrDiff_UsesTheParser_TheConsole_AndTheDriftExitCodes()
    {
        var cli = Source("App.CliPrDiff.cs");
        Assert.Contains("PrDiffExitCodes", cli);
        Assert.Contains("AttachToParentConsole", cli);
        Assert.Contains("CliPrDiffOptionsParser.Parse", cli);
        Assert.Contains("GetExitCode(", cli);
        Assert.Contains("CliExportOptionsParser.IsPrDiffCommand(", cli);
        Assert.Contains("UsageText", cli);

        foreach (var option in new[] { "--base", "--head", "--source-dir", "--mode", "--output", "--fail-on-drift", "--format", "0", "1", "2" })
        {
            Assert.Contains(option, CliPrDiffOptionsParser.UsageText);
        }
    }

    [Fact]
    public void W7_V140BatchLiteral_StillInRunCliExportAsync()
    {
        Assert.Contains("new BatchExportService(exporter).ExportAsync(request, progress)", Source("App.CliExport.cs"));
    }

    [Fact]
    public void W8_ShortcutCatalog_HasTheV170Gestures_WithoutConflicts()
    {
        Assert.Empty(ShortcutCatalog.FindWindowConflicts());
        Assert.Equal("Ctrl+Shift+A", ShortcutCatalog.FindWindowShortcut("Tools.AiCopilot")?.Gesture);
        Assert.Equal("Ctrl+Shift+B", ShortcutCatalog.FindWindowShortcut("View.WorkspaceExplorer")?.Gesture);
        Assert.Equal("Ctrl+Shift+N", ShortcutCatalog.FindWindowShortcut("Tools.ModernDiagramStudio")?.Gesture);
        Assert.Equal("Ctrl+Shift+E", ShortcutCatalog.FindWindowShortcut("File.ExportPdf")?.Gesture);
    }

    [Fact]
    public void W9_SessionJson_GainsNothingInV170()
    {
        // v1.6 SessionState: Version, Tabs, ActiveIndex (positional) + SplitCompare, RecentlyClosed (init) + IsEmpty
        var properties = typeof(SessionState).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        Assert.Equal(6, properties.Length);
        Assert.Equal(1, SessionState.CurrentVersion);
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
        Assert.DoesNotContain("ProtectedData", project);
    }

    [Fact]
    public void Lifecycle_FocusAndPresentationHideTheCopilot_AndDiagnosticsToggleTheFixButton()
    {
        Assert.Contains("AiCopilot", Source("MainWindow.FocusMode.cs"));
        Assert.Contains("AiCopilot", Source("MainWindow.Presentation.cs"));
        Assert.Contains("StatusFixWithAiButton", ExtractBody(Source("MainWindow.Diagnostics.cs"), "private void UpdateDiagnosticIndicator("));
        Assert.Contains("ReadAiFixRequest(", Source("MainWindow.AiCopilot.cs"));
        Assert.Contains("ReadMermaidValidation(", Source("MainWindow.AiCopilot.cs"));
    }

    [Fact]
    public void Generator_DriftMarker_AndHistoryPrSummary_AreWired()
    {
        Assert.Contains("GenerateAddDriftMarkerCheckBox", Source("MainWindow.CodebaseGenerator.cs"));
        var history = Source("MainWindow.DiagramHistory.cs") + Source("MainWindow.PrDiff.cs");
        Assert.Contains("DiagramHistoryPrSummaryButton", Xaml);
        Assert.Contains("PrDiffReportBuilder", history);
        var xaml = Xaml;
        Assert.True(xaml.IndexOf("x:Name=\"DiagramHistoryPrSummaryButton\"", StringComparison.Ordinal) < xaml.IndexOf("x:Name=\"DiagramHistoryExportButton\"", StringComparison.Ordinal),
            "PR Summary sits before Export in the Diagram History bar");
        Assert.Contains("args.Cancel = true", Source("MainWindow.PrDiff.cs"));
    }

    // ---------- R1–R4: renderer ----------

    [Theory]
    [InlineData("'workspaceNavigateLink'")]
    [InlineData("'aiFixRequest'")]
    [InlineData("'mermaidValidation'")]
    [InlineData("'canvasSeqAddParticipant'")]
    [InlineData("'canvasSeqAddMessage'")]
    [InlineData("'canvasSeqEditMessage'")]
    [InlineData("'canvasSeqDeleteParticipant'")]
    [InlineData("'canvasSeqDeleteMessage'")]
    [InlineData("'canvasErAddEntity'")]
    [InlineData("'canvasErAddAttribute'")]
    [InlineData("'canvasErConnect'")]
    [InlineData("'canvasErDeleteEntity'")]
    [InlineData("'canvasErDeleteRelationship'")]
    [InlineData("'canvasClassAdd'")]
    [InlineData("'canvasClassAddMember'")]
    [InlineData("'canvasClassConnect'")]
    [InlineData("'canvasClassDelete'")]
    [InlineData("'canvasClassDeleteRelationship'")]
    [InlineData("window.setAiFixAvailable")]
    [InlineData("window.mddValidateMermaid")]
    [InlineData("diagram-error-ai-fix")]
    [InlineData("applyExtendedCanvasMap")]
    [InlineData("data-canvas-family")]
    [InlineData("openCanvasForm")]
    [InlineData("isAiCopilot")]
    [InlineData("isExplorer")]
    [InlineData("isStudio")]
    [InlineData("window.open = function")]
    [InlineData("canvasMap")]
    [InlineData("Canvas editing supports flowchart, sequence, ER and class diagrams")]
    public void R1_Renderer_HasV170Hooks(string fragment)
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
        foreach (var contract in new[] { "copyPng", "copySvg", "jumpToLine", "diagramError", "data-canvas-flowchart", "window.setCanvasEdit", "window.canvasEditResult" })
        {
            Assert.Contains(contract, renderer);
        }
        Assert.DoesNotContain("Markdig", renderer);
    }

    [Fact]
    public void R3_NewRendererCss_UsesTokensOnly_AndTheAiAccentIsDefinedForBothThemes()
    {
        var renderer = Renderer;
        var styleStart = renderer.IndexOf("<style>", StringComparison.Ordinal);
        var styleEnd = renderer.IndexOf("</style>", styleStart, StringComparison.Ordinal);
        var css = renderer.Substring(styleStart, styleEnd - styleStart);

        var rules = Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}")
            .Where(m => m.Groups[1].Value.Contains(".diagram-error-ai-fix", StringComparison.Ordinal)
                        || m.Groups[1].Value.Contains(".mdd-canvas-form", StringComparison.Ordinal)
                        || m.Groups[1].Value.Contains(".mdd-canvas-bar[data-family", StringComparison.Ordinal))
            .ToList();
        Assert.True(rules.Count >= 3, $"Expected the .diagram-error-ai-fix / .mdd-canvas-form / .mdd-canvas-bar[data-family] rules, found {rules.Count}");
        foreach (var rule in rules)
        {
            var declarations = rule.Groups[2].Value;
            Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{3,8}\b"), declarations);
            Assert.DoesNotMatch(new Regex(@"\b(rgba?|hsla?)\("), declarations);
            Assert.DoesNotMatch(new Regex(@":\s*(white|black|red|green|blue|gray|grey)\b", RegexOptions.IgnoreCase), declarations);
        }

        var body = ExtractCssBlock(renderer, "        body {");
        var light = ExtractCssBlock(renderer, "        body.light-theme {");
        foreach (var token in new[] { "--mdd-ai-accent:", "--mdd-ai-accent-fill:", "--mdd-link-broken:" })
        {
            Assert.Contains(token, body);
            Assert.Contains(token, light);
        }
    }

    [Fact]
    public void R4_LinkInterceptor_PreventsDefaultBeforePosting_AndAiFixIsCheckedBeforeTheBanner()
    {
        var renderer = Renderer;
        var post = renderer.IndexOf("postToHost({ type: 'workspaceNavigateLink'", StringComparison.Ordinal);
        Assert.True(post > 0, "The interceptor posts workspaceNavigateLink");
        var handlerStart = System.Math.Max(renderer.LastIndexOf("function ", post, StringComparison.Ordinal),
                                           renderer.LastIndexOf("addEventListener(", post, StringComparison.Ordinal));
        var prevent = renderer.IndexOf("preventDefault()", handlerStart, StringComparison.Ordinal);
        Assert.True(prevent > handlerStart && prevent < post, "preventDefault comes before the workspaceNavigateLink post in the same handler");

        var aiFix = renderer.IndexOf("closest('.diagram-error-ai-fix')", StringComparison.Ordinal);
        var banner = renderer.IndexOf("closest('.diagram-error-banner')", StringComparison.Ordinal);
        Assert.True(aiFix > 0 && banner > aiFix, $"ai-fix {aiFix} must be checked before the banner {banner}");
    }

    // ---------- V1: version ----------

    [Fact]
    public void VersionIs170_Everywhere()
    {
        Assert.Contains("<Version>1.7.0</Version>", File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj")));
        Assert.Contains("Version=\"1.7.0.0\"", File.ReadAllText(FindRepoFile("MermaidDiagramApp", "Package.appxmanifest")));
        Assert.Contains("#define MyAppVersion \"1.7.0\"", File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss")));
        Assert.Equal("1.7.0", AppUpdateService.FallbackCurrentVersion);
        Assert.Contains("What's new in 1.7.0", File.ReadAllText(FindRepoFile(string.Empty, "readme.md")));
        var guide = File.ReadAllText(FindRepoFile("docs", "USER_GUIDE.md"));
        Assert.Contains("## 17. New in Version 1.7.0", guide);
        Assert.Contains("`Ctrl+Shift+A`", guide);
        Assert.Contains("`Ctrl+Shift+B`", guide);
        Assert.Contains("`Ctrl+Shift+N`", guide);
        Assert.Contains("--diff-pr", guide);
        Assert.Contains("ai-secrets.dat", guide);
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
