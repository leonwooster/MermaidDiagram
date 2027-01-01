using System.Text.RegularExpressions;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// MainWindow can't be created in unit tests, so these read its source, XAML, App and the preview
/// page to check that the five v1.8.0 features are wired end to end: sub-diagram drill-down, the
/// Visual Style Inspector with Smart Layout presets, icon &amp; shape packs, Direct Publish Sync and
/// LAN co-editing with commentable HTML snapshots. They also guard the WinUI rules the Linux stub
/// build can't catch: no converters in MainWindow.xaml (CS1503: Window isn't a FrameworkElement),
/// especially inside DataTemplates, theme tokens only (no hex colours), and PasswordBoxes that are
/// never bound. Security wiring (no secrets in logs or fields, no shell, CSP, DPAPI, WebSocket
/// Origin check) is checked as text too.
/// </summary>
public class V180WiringTests
{
    private static string Source(string file) => File.ReadAllText(FindRepoFile("MermaidDiagramApp", file));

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

    private static readonly string[] V180Partials =
    {
        "MainWindow.SubDiagrams.cs", "MainWindow.ToolDrawer.cs", "MainWindow.StyleInspector.cs", "MainWindow.IconPacks.cs",
        "MainWindow.Publish.cs", "MainWindow.CoEdit.cs", "MainWindow.Snapshot.cs", "MainWindow.V180Shared.cs"
    };

    private static readonly string[] V180Services =
    {
        "BuiltInIconPacks.cs", "CoEditJoinTarget.cs", "CoEditMergeService.cs", "CoEditPeerColors.cs", "CoEditPinHasher.cs",
        "CoEditProtocol.cs", "CoEditRoomCode.cs", "CoEditSession.cs", "CoEditSettingsService.cs", "CommentableHtmlSnapshotService.cs",
        "ConfluencePublishClient.cs", "ConfluenceStorageBuilder.cs", "GitHubCommentBuilder.cs", "GitHubPrPublishClient.cs",
        "IPublishProviderClient.cs", "IPublishSecretStore.cs", "IconPackCatalogService.cs", "IconPackSettingsService.cs",
        "LanAddressProvider.cs", "LanCoEditClientService.cs", "LanCoEditServerService.cs", "LocalIconPackLoaderService.cs",
        "MermaidConfigBlockEditor.cs", "MermaidLayoutPresetService.cs", "MermaidStyleDirectiveParser.cs",
        "MermaidStyleInspectorService.cs", "MermaidStyleValueValidator.cs", "NotionPublishClient.cs",
        "ProtectedFilePublishSecretStore.cs", "PublishContentHasher.cs", "PublishHttpClientBase.cs", "PublishMetadataService.cs",
        "PublishSettingsService.cs", "PublishSyncService.cs", "PublishTargetValidator.cs", "SnapshotCrypto.cs",
        "SnapshotViewerAssets.cs", "StyleInspectorSettingsService.cs", "SubDiagramNavigationService.cs",
        "SubDiagramNavigationStack.cs", "SubDiagramSettingsService.cs", "SubDiagramTemplates.cs", "SvgSanitizer.cs",
        "TextPatch.cs", "TokenBucket.cs", "V180WebMessages.cs", "WebSocketHandshake.cs"
    };

    private static readonly string[] NewXamlBlocks =
    {
        "ToolDrawerPanel", "CreateSubDiagramDialog", "PublishProfileDialog", "SnapshotExportDialog", "CoEditFlyout",
        "InspectorV180ActionsPanel", "PublishSyncStatusButton", "CoEditGutter"
    };

    private static readonly string[] PasswordBoxes =
    {
        "PublishTokenPasswordBox", "CoEditPinPasswordBox", "SnapshotPassphraseBox", "SnapshotPassphraseConfirmBox"
    };

    public static IEnumerable<object[]> NewElementNames() => new[]
    {
        // menus + toolbar
        "ExportCommentableSnapshotMenuItem", "PublishSyncMenuItem", "StyleInspectorMenuItem", "IconPacksMenuItem", "SubDiagramMenuSubItem",
        "DrillBackMenuItem", "DrillForwardMenuItem", "DrillUpMenuItem", "DrillBadgesMenuItem", "CloseDrillTabsMenuItem",
        "CreateLinkSubDiagramMenuItem", "LayoutPresetMenuSubItem", "LayoutPresetResetMenuItem", "CoEditMenuItem", "ToolDrawerToggleButton",
        "CoEditButton", "PublishSyncStatusButton", "CoEditStatusText", "StudioMoreIconPacksLink",
        // drawer
        "ToolDrawerSplitterColumn", "ToolDrawerColumn", "ToolDrawerSplitter", "ToolDrawerPanel", "ToolDrawerSelectorBar", "ToolDrawerCloseButton",
        // style
        "StyleInspectorPanel", "StyleTargetCombo", "StyleApplyModeNodeRadio", "StyleApplyModeClassRadio", "StyleClassCombo", "StyleNewClassButton",
        "StyleFillPickerButton", "StyleFillHexBox", "StyleStrokePickerButton", "StyleStrokeHexBox", "StyleStrokeWidthCombo", "StyleDashCombo",
        "StyleTextPickerButton", "StyleTextHexBox", "StyleFontWeightCombo", "StyleRadiusBox", "StyleIconText", "StyleChooseIconButton",
        "StyleSwatchList", "StylePreviewChip", "StyleDirectivePreviewText", "StyleResetButton", "StyleApplyButton", "StyleInspectorErrorText",
        "StyleInspectorStatusText",
        // icons
        "IconPacksPanel", "IconSearchBox", "IconPackFilterBar", "IconPackKindSelector", "IconGrid", "IconMacroList", "IconInsertModeRadios",
        "IconLabelBox", "IconNodeIdBox", "IconInsertButton", "LocalIconPackList", "AddLocalIconPackButton", "IconPackWarningsExpander",
        "IconPackWarningsList",
        // publish
        "PublishPanel", "PublishDiagramCombo", "PublishTargetCombo", "PublishManageButton", "PublishStatusBadge", "PublishLastPublishedText",
        "PublishRemoteLink", "PublishDryRunButton", "PublishDryRunList", "PublishBodyPreviewText", "PublishNowButton", "PublishCancelButton",
        "PublishProgressRing", "PublishStatusText", "PublishProfileDialog", "PublishProfileList", "PublishProviderCombo", "PublishProfileNameBox",
        "PublishBaseUrlBox", "PublishPageIdBox", "PublishEmailBox", "PublishRepositoryBox", "PublishPrNumberBox", "PublishImageTemplateBox",
        "PublishAttachmentFormatCombo", "PublishIncludeSourceCheckBox", "PublishIncludeMetadataCheckBox", "PublishTokenPasswordBox",
        "PublishTokenStatusText", "PublishSaveTokenButton", "PublishRemoveTokenButton", "PublishTestConnectionButton", "PublishTestInfoBar",
        "PublishDeleteProfileButton", "PublishValidationText",
        // drill
        "CreateSubDiagramDialog", "CreateSubDiagramNodeText", "CreateSubDiagramTitleBox", "CreateSubDiagramFileNameBox",
        "CreateSubDiagramFolderCombo", "CreateSubDiagramFolderBox", "CreateSubDiagramTemplateCombo", "CreateSubDiagramPathPreviewText",
        "CreateSubDiagramReplaceInfoBar", "CreateSubDiagramOpenCheckBox", "CreateSubDiagramErrorText", "InspectorV180ActionsPanel",
        "InspectorDrillInButton", "InspectorCreateLinkButton", "InspectorStyleButton",
        // co-edit
        "CoEditFlyout", "CoEditModeSelectorBar", "CoEditHostDocText", "CoEditNameBox", "CoEditBindCombo", "CoEditPortBox", "CoEditPinPasswordBox",
        "CoEditDefaultRoleCombo", "CoEditHostButton", "CoEditJoinAddressBox", "CoEditRoomCodeBox", "CoEditJoinViewerCheckBox", "CoEditJoinButton",
        "CoEditRoomCodeText", "CoEditUrlText", "CoEditCopyUrlButton", "CoEditPeerList", "CoEditReadOnlyToggle", "CoEditStopButton",
        "CoEditLeaveButton", "CoEditInfoBar", "CoEditGutter",
        // snapshot
        "SnapshotExportDialog", "SnapshotDiagramCombo", "SnapshotTitleBox", "SnapshotIncludeSourceCheckBox", "SnapshotThemeCombo",
        "SnapshotNoteBox", "SnapshotSeedButton", "SnapshotSeedText", "SnapshotEncryptCheckBox", "SnapshotPassphraseBox",
        "SnapshotPassphraseConfirmBox", "SnapshotPassphraseHintText", "SnapshotResultInfoBar"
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
        Assert.True(templates.Count >= 27, $"Expected the 23 v1.7 DataTemplates plus at least 4 new ones, got {templates.Count}");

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
    [InlineData("viewmodels:IconTileItem")]
    [InlineData("viewmodels:IconMacroItem")]
    [InlineData("viewmodels:LocalIconPackItem")]
    [InlineData("viewmodels:CoEditPeerItem")]
    [InlineData("viewmodels:StyleSwatchItem")]
    [InlineData("viewmodels:PublishStatusItem")]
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
    public void X3_V180Display_IsAPureStaticHelper_AndThePublishSelectorIsAResource()
    {
        var display = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Converters"), "V180Display.cs"));
        Assert.Contains("public static class V180Display", display);
        foreach (var member in new[]
                 {
                     "PublishStateLabel(", "PublishStateGlyph(", "ProviderLabel(", "RoleLabel(", "PeerCursorText(", "PeerInitials(",
                     "IconCountText(", "DepthText(", "VisibleIf(", "CollapsedIfEmpty(", "LayoutPresetCaption(", "RoomCodeDisplay("
                 })
        {
            Assert.Matches(new Regex(@"public static [\w?<>]+ " + Regex.Escape(member)), display);
        }
        Assert.DoesNotContain("IValueConverter", display);
        // No instance state: every field is static readonly (or const)
        foreach (Match field in Regex.Matches(display, @"^\s*(private|internal|public)\s+(?!static|const)[\w<>?,\s]+\s+_?\w+\s*(=|;)", RegexOptions.Multiline))
        {
            Assert.Fail("Instance field in V180Display: " + field.Value.Trim());
        }

        var selector = File.ReadAllText(FindRepoFile(Path.Combine("MermaidDiagramApp", "Converters"), "PublishStatusTemplateSelector.cs"));
        Assert.Contains("class PublishStatusTemplateSelector : DataTemplateSelector", selector);

        var xaml = Xaml;
        var resource = Regex.Match(xaml, @"<[\w:]*PublishStatusTemplateSelector\b[^>]*>");
        Assert.True(resource.Success, "MainWindow.xaml declares a PublishStatusTemplateSelector resource");
        Assert.Contains("x:Key=", resource.Value);
        foreach (var property in new[] { "UpToDateTemplate", "OutOfSyncTemplate", "NeverPublishedTemplate", "ErrorTemplate" })
        {
            Assert.Matches(new Regex(property + @"=""\{StaticResource \w+\}"""), resource.Value);
        }
        Assert.Contains("ContentTemplateSelector=\"{StaticResource PublishStatusTemplateSelector}\"", xaml);

        // Any XAML use of V180Display is a function binding through a namespace prefix
        foreach (Match use in Regex.Matches(xaml, @"[\w:]*V180Display\."))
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
    [InlineData("ToolDrawerPanel")]
    [InlineData("CreateSubDiagramDialog")]
    [InlineData("PublishProfileDialog")]
    [InlineData("SnapshotExportDialog")]
    [InlineData("CoEditFlyout")]
    [InlineData("InspectorV180ActionsPanel")]
    [InlineData("PublishSyncStatusButton")]
    [InlineData("CoEditGutter")]
    public void X4_NewXamlBlocks_UseThemeResourcesOnly(string name)
    {
        Assert.Contains(name, NewXamlBlocks);
        var block = ElementByName(Xaml, name);
        // Hex examples in user-facing text (PlaceholderText="e.g. #1f6feb") are fine; property values aren't
        var values = Regex.Replace(block, @"\s[\w.:]*(Text|Header|ToolTip|Name|Description|Content|Title)=""[^""]*""", " ");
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
    public void X5_Xaml_DeclaresV180Element(string name)
    {
        Assert.Equal(1, Regex.Matches(Xaml, $"x:Name=\"{name}\"").Count);
    }

    [Fact]
    public void X5_NewControls_HaveAutomationNames_AndLiveText()
    {
        var xaml = Xaml;
        var missing = new List<string>();
        foreach (var name in NewElementNames().Select(n => (string)n[0]))
        {
            var tag = StartTag(xaml, name);
            if (tag.StartsWith("<ColumnDefinition", StringComparison.Ordinal)) continue; // not a UI element
            if (!tag.Contains("AutomationProperties.Name=", StringComparison.Ordinal)) missing.Add(name);
        }
        Assert.True(missing.Count == 0, "Missing AutomationProperties.Name: " + string.Join(", ", missing));

        foreach (var name in new[] { "PublishStatusText", "CoEditStatusText", "StyleInspectorStatusText" })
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
            "ColorChanged", "PointerPressed", "PointerMoved", "PointerReleased", "ManipulationDelta", "SizeChanged"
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
    public void X6_V180StubFiles_AreGone()
    {
        Assert.Empty(Directory.GetFiles(AppFolder, "MainWindow.V180Stubs*.cs"));
        foreach (var partial in V180Partials)
        {
            Assert.True(File.Exists(Path.Combine(AppFolder, partial)), partial);
        }
    }

    [Fact]
    public void X7_Menus_ArePlacedAsSpecified_AndOldShortcutsKeepTheirLabels()
    {
        var xaml = Xaml;
        var tools = ExtractElement(xaml, "<MenuBarItem x:Name=\"ToolsMenuBarItem\"", "MenuBarItem");
        var studio = tools.IndexOf("x:Name=\"ModernDiagramStudioMenuItem\"", StringComparison.Ordinal);
        var create = tools.IndexOf("x:Name=\"CreateLinkSubDiagramMenuItem\"", StringComparison.Ordinal);
        var layout = tools.IndexOf("x:Name=\"LayoutPresetMenuSubItem\"", StringComparison.Ordinal);
        var coEdit = tools.IndexOf("x:Name=\"CoEditMenuItem\"", StringComparison.Ordinal);
        var generate = tools.IndexOf("x:Name=\"GenerateFromFolderMenuItem\"", StringComparison.Ordinal);
        Assert.True(studio >= 0 && create > studio && layout > studio && coEdit > studio, $"studio {studio}, create {create}, layout {layout}, co-edit {coEdit}");
        Assert.True(create < generate && layout < generate && coEdit < generate, $"generate {generate}");
        Assert.Matches(new Regex(@"x:Name=""CoEditMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+H"""), tools);

        var view = ExtractElement(xaml, "<MenuBarItem Title=\"View\"", "MenuBarItem");
        Assert.Matches(new Regex(@"x:Name=""StyleInspectorMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+L"""), view);
        Assert.Matches(new Regex(@"x:Name=""IconPacksMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+K"""), view);
        Assert.Contains("x:Name=\"SubDiagramMenuSubItem\"", view);
        Assert.Matches(new Regex(@"x:Name=""DrillBackMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Alt\+Left"""), view);
        Assert.Matches(new Regex(@"x:Name=""DrillForwardMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Alt\+Right"""), view);
        Assert.Matches(new Regex(@"x:Name=""DrillUpMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Alt\+Up"""), view);

        // File menu: batch < PR diff < commentable snapshot < publish
        var batch = xaml.IndexOf("x:Name=\"BatchExportMenuItem\"", StringComparison.Ordinal);
        var prDiff = xaml.IndexOf("x:Name=\"ExportPrDiffMenuItem\"", StringComparison.Ordinal);
        var snapshot = xaml.IndexOf("x:Name=\"ExportCommentableSnapshotMenuItem\"", StringComparison.Ordinal);
        var publish = xaml.IndexOf("x:Name=\"PublishSyncMenuItem\"", StringComparison.Ordinal);
        Assert.True(batch > 0 && prDiff > batch && snapshot > prDiff && publish > snapshot, $"{batch} {prDiff} {snapshot} {publish}");
        Assert.Matches(new Regex(@"x:Name=""PublishSyncMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+U"""), xaml);

        // Earlier labels unchanged: Ctrl+Shift+E only on PDF items, Canvas Edit Ctrl+Shift+M, Copilot A, Studio N
        foreach (Match m in Regex.Matches(Regex.Replace(xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline), @"<[^<>]*Ctrl\+Shift\+E[^<>]*>"))
        {
            Assert.Contains("PDF", m.Value, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Matches(new Regex(@"x:Name=""CanvasEditMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+M"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""AiCopilotMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+A"""), xaml);
        Assert.Matches(new Regex(@"x:Name=""ModernDiagramStudioMenuItem""[^>]*KeyboardAcceleratorTextOverride=""Ctrl\+Shift\+N"""), xaml);
    }

    [Fact]
    public void X7_LayoutPresetRadios_MatchTheServicePresets()
    {
        var layout = ExtractElement(Xaml, "<MenuFlyoutSubItem x:Name=\"LayoutPresetMenuSubItem\"", "MenuFlyoutSubItem");
        var radios = Regex.Matches(layout, @"<RadioMenuFlyoutItem\b[^>]*>").Select(m => m.Value).ToList();
        Assert.Equal(7, radios.Count);
        Assert.All(radios, r => Assert.Contains("GroupName=\"LayoutPresets\"", r));
        Assert.All(radios, r => Assert.Contains("Click=\"LayoutPresetMenuItem_Click\"", r));
        var tags = radios.Select(r => Regex.Match(r, @"Tag=""([^""]+)""").Groups[1].Value).ToList();
        Assert.Equal(MermaidLayoutPresetService.GetPresets().Select(p => p.Id).ToList(), tags);
        Assert.Equal(V180WebMessages.LayoutPresetIds.OrderBy(i => i, StringComparer.Ordinal), tags.OrderBy(i => i, StringComparer.Ordinal));
    }

    [Fact]
    public void X8_Layout_KeepsTheDefaultSplit_AppendsToolDrawerColumns_AndPasswordBoxesAreNeverBound()
    {
        var xaml = Xaml;
        Assert.Contains("<ColumnDefinition x:Name=\"EditorColumn\" Width=\"3*\"/>", xaml);
        Assert.Contains("<ColumnDefinition x:Name=\"PreviewColumn\" Width=\"7*\"/>", xaml);

        var ai = xaml.IndexOf("x:Name=\"AiCopilotColumn\"", StringComparison.Ordinal);
        var splitterColumn = xaml.IndexOf("x:Name=\"ToolDrawerSplitterColumn\"", StringComparison.Ordinal);
        var column = xaml.IndexOf("x:Name=\"ToolDrawerColumn\"", StringComparison.Ordinal);
        Assert.True(ai > 0 && splitterColumn > ai && column > splitterColumn, $"{ai} {splitterColumn} {column}");
        Assert.Matches(new Regex(@"<ColumnDefinition x:Name=""ToolDrawerColumn""[^>]*Width=""0"""), xaml);
        Assert.Contains("Visibility=\"Collapsed\"", StartTag(xaml, "ToolDrawerPanel"));

        foreach (var name in PasswordBoxes)
        {
            var password = StartTag(xaml, name);
            Assert.StartsWith("<PasswordBox", password);
            Assert.DoesNotContain("Password=\"{", password);
            Assert.DoesNotContain("HelpText", password);
            Assert.Contains("AutomationProperties.Name=", password);
        }
    }

    // ---------- S1–S9: security wiring ----------

    [Fact]
    public void S1_NoSecretTextInsideLoggerCalls()
    {
        var services = ServicesFolder;
        var files = Directory.GetFiles(AppFolder, "MainWindow*.cs")
            .Concat(Directory.GetFiles(AppFolder, "App*.cs"))
            .Concat(Directory.GetFiles(services, "Publish*.cs"))
            .Concat(Directory.GetFiles(services, "*Publish*Client*.cs"))
            .Concat(Directory.GetFiles(services, "CoEdit*.cs"))
            .Concat(Directory.GetFiles(services, "LanCoEdit*.cs"))
            .Concat(Directory.GetFiles(services, "*Snapshot*.cs"))
            .Distinct();
        var offending = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (Match call in Regex.Matches(text, @"_logger\??\.Log\w*\("))
            {
                var args = CallArguments(text, call.Index + call.Length - 1);
                if (Regex.IsMatch(args, @"ApiKey|apiKey|Password|Passphrase|GetSecret\(") || Regex.IsMatch(args, @"\b(token|pin|passphrase|secret)\b"))
                {
                    offending.Add($"{Path.GetFileName(file)}: {args.Trim()}");
                }
            }
        }
        Assert.True(offending.Count == 0, "Logger calls mention a secret: " + string.Join(" | ", offending));
    }

    [Fact]
    public void S2_PasswordBoxes_AreReadOnUse_PassedOn_AndCleared()
    {
        var publish = Source("MainWindow.Publish.cs");
        Assert.Contains("PublishTokenPasswordBox.Password = string.Empty", publish);
        Assert.Contains("TrySetSecret(", publish);
        Assert.DoesNotMatch(new Regex(@"_[a-zA-Z]*\s*=\s*PublishTokenPasswordBox\.Password"), publish);
        var set = publish.IndexOf("TrySetSecret(", StringComparison.Ordinal);
        Assert.True(publish.IndexOf("PublishTokenPasswordBox.Password = string.Empty", set, StringComparison.Ordinal) > set,
            "The token box is cleared after TrySetSecret(");

        var snapshot = Source("MainWindow.Snapshot.cs");
        var build = snapshot.IndexOf("Build(", StringComparison.Ordinal);
        Assert.True(build > 0, "MainWindow.Snapshot.cs calls Build(");
        Assert.True(snapshot.IndexOf("SnapshotPassphraseBox.Password = string.Empty", build, StringComparison.Ordinal) > build);
        Assert.True(snapshot.IndexOf("SnapshotPassphraseConfirmBox.Password = string.Empty", build, StringComparison.Ordinal) > build);
        Assert.DoesNotMatch(new Regex(@"_[a-zA-Z]*\s*=\s*SnapshotPassphrase(Confirm)?Box\.Password"), snapshot);

        var coEdit = Source("MainWindow.CoEdit.cs");
        Assert.DoesNotMatch(new Regex(@"_[a-zA-Z]*\s*=\s*CoEditPinPasswordBox\.Password"), coEdit);
        var host = ExtractBody(coEdit, "private async void CoEditHostButton_Click(");
        var start = host.IndexOf("StartAsync(", StringComparison.Ordinal);
        Assert.True(start > 0 && host.LastIndexOf("CoEditPinPasswordBox.Password = string.Empty", StringComparison.Ordinal) > start,
            "Hosting clears the PIN box after StartAsync(");
        var connect = coEdit.IndexOf("ConnectAsync(", StringComparison.Ordinal);
        Assert.True(connect > 0 && coEdit.IndexOf("CoEditPinPasswordBox.Password = string.Empty", connect, StringComparison.Ordinal) > connect,
            "Joining clears the PIN box after ConnectAsync(");
        Assert.Contains("CoEditPinPasswordBox.Password = string.Empty", ExtractBody(coEdit, "private async void CoEditJoinButton_Click("));
    }

    [Fact]
    public void S3_PublishSecrets_AreDpapiProtected_AndOnlyTheStoreNamesTheFile()
    {
        var store = Source(Path.Combine("Services", "ProtectedFilePublishSecretStore.cs"));
        Assert.Contains("MDPUBSEC1", store);
        Assert.Contains("IAiDataProtector", store);

        var declarations = 0;
        foreach (var file in Directory.GetFiles(AppFolder, "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file)) continue;
            var text = File.ReadAllText(file);
            if (Path.GetFileName(file) != "ProtectedFilePublishSecretStore.cs") Assert.DoesNotContain("\"publish-secrets", text);
            declarations += Regex.Matches(text, @"\bextern\b[^;]*\bCryptProtectData\s*\(").Count;
        }
        Assert.Equal(1, declarations);
        Assert.Matches(new Regex(@"\bextern\b[^;]*\bCryptProtectData\s*\("), Source(Path.Combine("Services", "DpapiAiDataProtector.cs")));

        foreach (var file in new[]
                 {
                     "PublishMetadataService.cs", "PublishSettingsService.cs", "CoEditSettingsService.cs", "IconPackSettingsService.cs",
                     "SubDiagramSettingsService.cs", "StyleInspectorSettingsService.cs"
                 })
        {
            Assert.DoesNotMatch(new Regex(@"""[^""\r\n]*(Secret|Token|Password)[^""\r\n]*"""), Source(Path.Combine("Services", file)));
        }
    }

    [Fact]
    public void S4_PublishHttp_RedactsSecrets_SendsProviderHeaders_AndNeverFollowsRedirects()
    {
        var baseClient = Source(Path.Combine("Services", "PublishHttpClientBase.cs"));
        Assert.Contains("AiSecretRedactor.Redact(", baseClient);
        Assert.Matches(new Regex(@"knownSecrets|KnownSecrets|secrets\s*\)|\btoken\b", RegexOptions.IgnoreCase), baseClient);
        Assert.DoesNotContain("new HttpClient()", baseClient);

        Assert.Contains("X-Atlassian-Token", Source(Path.Combine("Services", "ConfluencePublishClient.cs")));
        var github = Source(Path.Combine("Services", "GitHubPrPublishClient.cs")) + Source(Path.Combine("Services", "GitHubCommentBuilder.cs"));
        Assert.Contains("X-GitHub-Api-Version", github);
        Assert.Contains("mermaid-diagram-sync:", github);
        var notion = Source(Path.Combine("Services", "NotionPublishClient.cs"));
        Assert.Contains("Notion-Version", notion);
        Assert.Contains("https://api.notion.com/v1", notion);

        var publish = Source("MainWindow.Publish.cs");
        Assert.Contains("AllowAutoRedirect = false", publish);
        Assert.Contains("new SocketsHttpHandler", publish);
        Assert.DoesNotContain("new HttpClient()", publish);
        Assert.Contains("PublishProviderClientFactory", publish);
    }

    [Fact]
    public void S5_CoEditServer_ChecksOrigin_BindsLoopback_AndLimitsMessages()
    {
        var handshake = Source(Path.Combine("Services", "WebSocketHandshake.cs"));
        foreach (var literal in new[] { "Origin", "403", "258EAFA5-E914-47DA-95CA-C5AB0DC85B11", "mdd-coedit.v1" })
        {
            Assert.Contains(literal, handshake);
        }

        var server = Source(Path.Combine("Services", "LanCoEditServerService.cs"));
        Assert.Contains("IPAddress.Loopback", server);
        Assert.Contains("MaxMessageBytes", server);
        Assert.True(server.Contains("FixedTimeEquals", StringComparison.Ordinal) || server.Contains("CoEditPinHasher.Verify", StringComparison.Ordinal),
            "The PIN is compared in constant time");
        Assert.DoesNotContain("HttpListener", server);
        Assert.DoesNotContain("Pin", Source(Path.Combine("Services", "CoEditSettingsService.cs")));
    }

    [Fact]
    public void S6_NoShellLaunch_InV180Files_AndTheRemoteLinkIsHttpsOnly()
    {
        var files = V180Partials.Select(Source)
            .Concat(V180Services.Select(f => Source(Path.Combine("Services", f))));
        foreach (var text in files)
        {
            Assert.DoesNotContain("Process.Start", text);
            Assert.DoesNotContain("UseShellExecute = true", text);
            Assert.DoesNotContain("Launcher.LaunchFileAsync", text);
            Assert.DoesNotContain("LaunchUriAsync", text);
        }

        var publish = Source("MainWindow.Publish.cs");
        var navigate = publish.IndexOf("PublishRemoteLink.NavigateUri = uri", StringComparison.Ordinal);
        var https = publish.IndexOf("Uri.UriSchemeHttps", StringComparison.Ordinal);
        Assert.True(https > 0 && navigate > https, "PublishRemoteLink only navigates to https URLs");
    }

    [Fact]
    public void S7_IconSvgs_AreSanitized_BeforeReachingThePage()
    {
        var sanitizer = Source(Path.Combine("Services", "SvgSanitizer.cs"));
        Assert.Contains("DtdProcessing.Prohibit", sanitizer);
        Assert.Contains("XmlResolver = null", sanitizer);

        var loader = Source(Path.Combine("Services", "LocalIconPackLoaderService.cs"));
        Assert.Contains("SvgSanitizer.Sanitize(", loader);
        Assert.Contains("IsInsideRoot(", loader);

        // The Icons partial never reads SVG files itself: the page only gets catalog data
        var icons = Source("MainWindow.IconPacks.cs");
        Assert.DoesNotContain("File.ReadAllText", icons);
        Assert.DoesNotContain("File.ReadAllBytes", icons);
        Assert.Contains("BuildIconMapJson(", icons + Source("MainWindow.ScrollSync.cs"));
    }

    [Fact]
    public void S8_Snapshot_HasAStrictCsp_AndAuthenticatedEncryption()
    {
        var snapshot = Source(Path.Combine("Services", "CommentableHtmlSnapshotService.cs"));
        Assert.Contains("Content-Security-Policy", snapshot);
        Assert.Contains("script-src 'sha256-", snapshot);
        Assert.Contains("connect-src 'none'", snapshot);
        Assert.DoesNotMatch(new Regex(@"script-src[^;""]*unsafe-inline'"), snapshot);

        var crypto = Source(Path.Combine("Services", "SnapshotCrypto.cs"));
        foreach (var literal in new[] { "AesGcm", "Rfc2898DeriveBytes.Pbkdf2", "HashAlgorithmName.SHA256", "ZeroMemory" })
        {
            Assert.Contains(literal, crypto);
        }
        Assert.True(crypto.Contains("600_000", StringComparison.Ordinal) || crypto.Contains("600000", StringComparison.Ordinal), "PBKDF2 uses 600,000 iterations");
        Assert.DoesNotMatch(new Regex(@"new AesGcm\(\s*\w+\s*\)"), crypto);
    }

    [Fact]
    public void S9_GitIgnore_CoversPublishSecretsAndTargets()
    {
        var gitignore = File.ReadAllText(Path.Combine(RepoRoot, ".gitignore"));
        Assert.Contains("publish-secrets.dat", gitignore);
        Assert.Contains("publish-targets.json", gitignore);
    }

    // ---------- W1–W12: C# wiring ----------

    [Theory]
    [InlineData("case WebMessageTypes.DrillRequest")]
    [InlineData("case WebMessageTypes.DrillNavigate")]
    [InlineData("case WebMessageTypes.DrillBadgesVisibility")]
    [InlineData("case WebMessageTypes.StyleTargetSelected")]
    [InlineData("case WebMessageTypes.LayoutPresetRequest")]
    [InlineData("case WebMessageTypes.CreateSubDiagramRequest")]
    [InlineData("\"L\" when key.CtrlKey && key.ShiftKey")]
    [InlineData("\"K\" when key.CtrlKey && key.ShiftKey")]
    [InlineData("\"U\" when key.CtrlKey && key.ShiftKey")]
    [InlineData("\"H\" when key.CtrlKey && key.ShiftKey")]
    [InlineData("\"DrillBack\"")]
    [InlineData("\"DrillForward\"")]
    [InlineData("\"DrillUp\"")]
    public void W1_WebView_DispatchesV180MessagesAndKeys(string fragment)
    {
        Assert.Contains(fragment, Source("MainWindow.WebView.cs"));
    }

    [Fact]
    public void W1_ReadyFlag_IsStillSetOnce()
    {
        var webView = Source("MainWindow.WebView.cs");
        Assert.Equal(1, Regex.Matches(webView, @"_isWebViewReady = true").Count);
        Assert.Contains("if (_isWebViewReady) return;", webView);
    }

    [Fact]
    public void W2_PreviewKeyDown_CallsTheV180KeysAfterTheV170Keys()
    {
        var ui = Source("MainWindow.UI.cs");
        var keyDown = ExtractBody(ui, "private void MainWindow_PreviewKeyDown(");
        var v170 = keyDown.IndexOf("TryHandleV170Key(e)", StringComparison.Ordinal);
        var v180 = keyDown.IndexOf("TryHandleV180Key(e)", StringComparison.Ordinal);
        Assert.True(v170 >= 0 && v180 > v170, $"V170 {v170}, V180 {v180}");

        var v180Key = ExtractBody(ui, "private bool TryHandleV180Key(");
        foreach (var fragment in new[]
                 {
                     "VirtualKey.L", "VirtualKey.K", "VirtualKey.U", "VirtualKey.H", "VirtualKey.Left", "VirtualKey.Right", "VirtualKey.Up",
                     "IsContentDialogOpen()", "_presentation.IsActive"
                 })
        {
            Assert.Contains(fragment, v180Key);
        }
    }

    [Fact]
    public void W3_DrillRequests_CheckDocId_ReparseLinks_AndOpenTheChild()
    {
        var drill = Source("MainWindow.SubDiagrams.cs");
        var request = ExtractBody(drill, "private void HandleDrillRequest(");
        Assert.Contains("docId", request);
        Assert.Contains("ParseLinks(", request);
        Assert.Contains("DrillIntoAsync(", request);
        Assert.Contains("OpenWorkspaceFileAsync(", ExtractBody(drill, "private async Task DrillIntoAsync("));

        var explorer = Source("MainWindow.WorkspaceExplorer.cs");
        var handler = ExtractBody(explorer, "private async Task HandleExternalOrWorkspaceLinkAsync(");
        var localFile = handler.IndexOf("case CrossFileLinkKind.LocalFile", StringComparison.Ordinal);
        Assert.True(localFile >= 0, "HandleExternalOrWorkspaceLinkAsync has a LocalFile case");
        var nextCase = handler.IndexOf("case CrossFileLinkKind.", localFile + 1, StringComparison.Ordinal);
        var caseBody = nextCase > 0 ? handler.Substring(localFile, nextCase - localFile) : handler.Substring(localFile);
        Assert.Contains("DrillIntoAsync(", caseBody);
    }

    [Fact]
    public void W4_StyleLayoutIconAndCreateLink_AreOneUndoableEdit()
    {
        var style = Source("MainWindow.StyleInspector.cs");
        Assert.Contains("MermaidStyleInspectorService.ApplyStyle(", ExtractBody(style, "private void StyleApplyButton_Click("));
        Assert.Contains("MermaidStyleInspectorService.", style);
        Assert.Contains("ApplyCanvasEdit(", style);
        var layout = ExtractBody(style, "private void ApplyLayoutPresetCommand(");
        Assert.Contains("MermaidLayoutPresetService.ApplyPreset(", layout);
        Assert.Contains("ApplyCanvasEdit(", layout);

        var icons = Source("MainWindow.IconPacks.cs");
        Assert.Contains("PlanInsert(", icons);
        Assert.Contains("TryApplySourceEdit(", icons);

        var drill = Source("MainWindow.SubDiagrams.cs");
        Assert.Contains("PlanCreateAndLink(", drill);
        var matches = drill.IndexOf("MatchesExpected(", StringComparison.Ordinal);
        var createNew = drill.IndexOf("FileMode.CreateNew", StringComparison.Ordinal);
        Assert.True(matches > 0 && createNew > matches, $"MatchesExpected( {matches} comes before FileMode.CreateNew {createNew}");
        Assert.True(drill.IndexOf("TryApplySourceEdit(", createNew, StringComparison.Ordinal) > createNew, "The parent link is applied after the child file exists");

        var coEdit = Source("MainWindow.CoEdit.cs");
        var patch = ExtractBody(coEdit, "private bool TryApplyRemotePatch(");
        Assert.Contains("TextPatch.Compute(", patch);
        Assert.Contains("SetSelection(", patch);
    }

    [Fact]
    public void W5_App_RegistersTheV180Services()
    {
        var app = Source("App.xaml.cs");
        foreach (var service in new[]
                 {
                     "SubDiagramNavigationService", "SubDiagramSettingsService", "StyleInspectorSettingsService", "IconPackCatalogService",
                     "LocalIconPackLoaderService", "IconPackSettingsService", "IPublishSecretStore", "PublishMetadataService",
                     "PublishSettingsService", "CoEditSettingsService"
                 })
        {
            Assert.Matches(new Regex(@"AddSingleton[^;]*\b" + service + @"\b"), app);
        }
        Assert.Contains("PublishSecretStoreFactory.CreateDefault()", app);
        Assert.Matches(new Regex(@"new SubDiagramNavigationService\([^;]*CrossFileLinkResolverService"), app);
    }

    [Fact]
    public void W6_ShortcutCatalog_HasTheV180Gestures_WithoutConflicts()
    {
        Assert.Empty(ShortcutCatalog.FindWindowConflicts());
        Assert.Equal("Ctrl+Shift+L", ShortcutCatalog.FindWindowShortcut("View.StyleInspector")?.Gesture);
        Assert.Equal("Ctrl+Shift+K", ShortcutCatalog.FindWindowShortcut("View.IconPacks")?.Gesture);
        Assert.Equal("Ctrl+Shift+U", ShortcutCatalog.FindWindowShortcut("File.PublishSync")?.Gesture);
        Assert.Equal("Ctrl+Shift+H", ShortcutCatalog.FindWindowShortcut("Tools.LanCoEdit")?.Gesture);
        Assert.Equal("Alt+Left", ShortcutCatalog.FindWindowShortcut("View.DrillBack")?.Gesture);
        Assert.Equal("Alt+Right", ShortcutCatalog.FindWindowShortcut("View.DrillForward")?.Gesture);
        Assert.Equal("Alt+Up", ShortcutCatalog.FindWindowShortcut("View.DrillUp")?.Gesture);

        // v1.7 gestures unchanged
        Assert.Equal("Ctrl+Shift+A", ShortcutCatalog.FindWindowShortcut("Tools.AiCopilot")?.Gesture);
        Assert.Equal("Ctrl+Shift+B", ShortcutCatalog.FindWindowShortcut("View.WorkspaceExplorer")?.Gesture);
        Assert.Equal("Ctrl+Shift+N", ShortcutCatalog.FindWindowShortcut("Tools.ModernDiagramStudio")?.Gesture);
        Assert.Equal("Ctrl+Shift+E", ShortcutCatalog.FindWindowShortcut("File.ExportPdf")?.Gesture);
    }

    [Fact]
    public void W7_SessionJson_GainsNothing_AndTransientTabsAreSkipped()
    {
        var properties = typeof(SessionState).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        Assert.Equal(6, properties.Length);
        Assert.Equal(1, SessionState.CurrentVersion);
        Assert.Contains("IsTransient", Source("MainWindow.Session.cs"));
    }

    [Fact]
    public void W8_CleanupStopsCoEdit_AndTheCloseOrderStillHolds()
    {
        var window = Source("MainWindow.xaml.cs");
        Assert.Contains("StopCoEditOnClose()", ExtractBody(window, "private void CleanupOnClose("));

        var closed = ExtractBody(window, "MainWindow_Closed(");
        var save = closed.IndexOf("SaveSessionNow();", StringComparison.Ordinal);
        var cleanup = closed.IndexOf("CleanupOnClose()", StringComparison.Ordinal);
        Assert.True(save >= 0 && cleanup > save, $"SaveSessionNow {save}, CleanupOnClose {cleanup}");
    }

    [Fact]
    public void W9_FocusAndPresentation_HideTheToolDrawer_AndPresentationHidesDrillChrome()
    {
        Assert.Contains("ToolDrawer", Source("MainWindow.FocusMode.cs"));
        var presentation = Source("MainWindow.Presentation.cs");
        Assert.Contains("ToolDrawer", presentation);
        Assert.True(presentation.Contains("setDrillBadgesVisible", StringComparison.Ordinal)
                    || (presentation.Contains("SetDrillChromeVisible(false)", StringComparison.Ordinal)
                        && ExtractBody(Source("MainWindow.SubDiagrams.cs"), "private void SetDrillChromeVisible(").Contains("setDrillBadgesVisible", StringComparison.Ordinal)),
            "Presentation Mode hides the drill bar and badges (setDrillBadgesVisible)");
    }

    [Fact]
    public void W9b_HidingDrillBadges_KeepsTheTrailBar_OutsidePresentation()
    {
        var sub = Source("MainWindow.SubDiagrams.cs");
        // every host call goes through the helper that passes (false, true) for hidden badges
        foreach (var method in new[] { "private void SetDrillChromeVisible(", "private void PushDrillPageState(", "private void SetShowDrillBadges(" })
        {
            var body = ExtractBody(sub, method);
            Assert.Contains("V180Display.DrillBadgesPageArguments(", body);
        }
        Assert.DoesNotContain("\"setDrillBadgesVisible\", _showDrillBadges", sub);
        Assert.DoesNotContain("&& _showDrillBadges ? \"true\" : \"false\"", sub);
        Assert.Contains("SetShowDrillBadges(", ExtractBody(sub, "private void DrillBadgesMenuItem_Click("));

        // the page's "Hide badges" keeps the bar and tells the host, which updates the View menu check
        var page = ExtractBody(sub, "private void HandleDrillBadgesVisibility(");
        Assert.Contains("V180WebMessages.ReadDrillBadgesVisibility(", page);
        Assert.Contains("DrillBadgesMenuItem.IsChecked", page);
        Assert.Contains("SetShowDrillBadges(", page);
        Assert.Contains("window.setDrillBadgesVisible(visible, true)", Renderer);
        Assert.Contains("postToHost({ type: 'drillBadgesVisibility', visible: visible })", Renderer);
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
        Assert.DoesNotContain("RateLimiting", project);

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
    public void W12_V180Services_UseSystemMath()
    {
        // A MermaidDiagramApp.Services.Math namespace shadows System.Math inside the Services namespace
        var offending = V180Services
            .Where(f => Regex.IsMatch(Source(Path.Combine("Services", f)), @"[^.\w]Math\."))
            .ToList();
        Assert.True(offending.Count == 0, "Use System.Math.* in: " + string.Join(", ", offending));
    }

    [Fact]
    public void Lifecycle_LoadedInitializesTheV180Features_AfterTheCopilot()
    {
        var loaded = ExtractBody(Source("MainWindow.xaml.cs"), "MainWindow_Loaded(");
        var copilot = loaded.IndexOf("InitializeAiCopilot();", StringComparison.Ordinal);
        var drill = loaded.IndexOf("InitializeSubDiagramsAndStyle();", StringComparison.Ordinal);
        var icons = loaded.IndexOf("InitializeIconPacksAndPublish();", StringComparison.Ordinal);
        var coEdit = loaded.IndexOf("InitializeCoEditAndSnapshot();", StringComparison.Ordinal);
        Assert.True(copilot >= 0 && drill > copilot && icons > drill && coEdit > icons, $"{copilot} {drill} {icons} {coEdit}");

        var drawer = Source("MainWindow.ToolDrawer.cs");
        Assert.Contains("OnIconsTabShown()", drawer);
        Assert.Contains("OnPublishTabShown()", drawer);
        Assert.Contains("\\\"drillMap\\\":", Source("MainWindow.ScrollSync.cs"));
        Assert.Contains("\\\"iconMap\\\":", Source("MainWindow.ScrollSync.cs"));
        Assert.Contains("[\"subdiagram\"]", Source("MainWindow.CanvasEdit.cs"));
    }

    // ---------- R1–R4: renderer ----------

    [Theory]
    [InlineData("'drillRequest'")]
    [InlineData("'drillNavigate'")]
    [InlineData("'drillBadgesVisibility'")]
    [InlineData("'styleTargetSelected'")]
    [InlineData("'layoutPresetRequest'")]
    [InlineData("'createSubDiagramRequest'")]
    [InlineData("window.setDrillTrail")]
    [InlineData("window.cancelDrillTransition")]
    [InlineData("window.playDrillTransition")]
    [InlineData("window.setDrillBadgesVisible")]
    [InlineData("window.setStyleTarget")]
    [InlineData("window.setLayoutPresetState")]
    [InlineData("window.setPeerCursors")]
    [InlineData("window.getDiagramSvgAt")]
    [InlineData("applyDrillBadges")]
    [InlineData("applyIconOverlays")]
    [InlineData("inlineIconTileColors")]
    [InlineData("mdd-drill-bar")]
    [InlineData("mdd-layout-pill")]
    [InlineData("isStyleInspector")]
    [InlineData("isIconPacks")]
    [InlineData("isPublish")]
    [InlineData("isCoEdit")]
    [InlineData("DrillBack")]
    public void R1_Renderer_HasV180Hooks(string fragment)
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
                     "copyPng", "copySvg", "jumpToLine", "diagramError", "workspaceNavigateLink", "aiFixRequest", "data-canvas-flowchart",
                     "window.setCanvasEdit", "window.canvasEditResult", "window.open = function"
                 })
        {
            Assert.Contains(contract, renderer);
        }
        Assert.DoesNotContain("Markdig", renderer);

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

    [Fact]
    public void R3_NewRendererCss_UsesTokensOnly_AndTheTokensAreDefinedForBothThemes()
    {
        var renderer = Renderer;
        var styleStart = renderer.IndexOf("<style>", StringComparison.Ordinal);
        var styleEnd = renderer.IndexOf("</style>", styleStart, StringComparison.Ordinal);
        var css = renderer.Substring(styleStart, styleEnd - styleStart);

        var prefixes = new[] { ".mdd-drill-", "#mdd-drill-bar", ".mdd-icon", "#mdd-layout-pill", ".mdd-peer-" };
        var rules = Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}")
            .Where(m => prefixes.Any(p => m.Groups[1].Value.Contains(p, StringComparison.Ordinal)))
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
        foreach (var token in new[] { "--mdd-drill-accent:", "--mdd-icon-tile-bg:", "--mdd-peer-1:" })
        {
            Assert.Contains(token, body);
            Assert.Contains(token, light);
        }

        var reducedMotion = Regex.Matches(css, @"@media\s*\(prefers-reduced-motion:\s*reduce\)");
        Assert.True(reducedMotion.Count > 0, "A prefers-reduced-motion rule exists");
        Assert.Contains(reducedMotion, m => ExtractBody(css.Substring(m.Index), "@media").Contains("drill-", StringComparison.Ordinal));
    }

    [Fact]
    public void R4_CopiesStripDecorations_AndIconOverlaysAvoidInnerHtml()
    {
        var renderer = Renderer;
        var strip = ExtractBody(renderer, "function stripCanvasDecorations");
        Assert.Contains("mdd-drill-layer", strip);
        Assert.Contains("mdd-peer-outline", strip);
        Assert.Contains("data-drill", strip);
        Assert.Contains("inlineIconTileColors(", ExtractBody(renderer, "function serializeSvg"));
        var overlays = ExtractBody(renderer, "function applyIconOverlays");
        Assert.Contains("DOMParser", overlays);
        Assert.DoesNotContain("innerHTML", overlays);
    }

    // ---------- V1: version ----------

    [Fact]
    public void VersionIs180_Everywhere()
    {
        var project = File.ReadAllText(FindRepoFile("MermaidDiagramApp", "MermaidDiagramApp.csproj"));
        Assert.Contains("<Version>1.8.0</Version>", project);
        Assert.Contains("<AssemblyVersion>1.8.0.0</AssemblyVersion>", project);
        Assert.Contains("<FileVersion>1.8.0.0</FileVersion>", project);
        Assert.Matches(new Regex(@"<Identity\b[^>]*Version=""1\.8\.0\.0"""), File.ReadAllText(FindRepoFile("MermaidDiagramApp", "Package.appxmanifest")));
        Assert.Contains("#define MyAppVersion \"1.8.0\"", File.ReadAllText(FindRepoFile("installer", "MermaidDiagramApp.iss")));
        Assert.Equal("1.8.0", AppUpdateService.FallbackCurrentVersion);

        Assert.Contains("What's new in 1.8.0", File.ReadAllText(FindRepoFile(string.Empty, "readme.md")));
        var guide = File.ReadAllText(FindRepoFile("docs", "USER_GUIDE.md"));
        foreach (var literal in new[]
                 {
                     "## 18. New in Version 1.8.0", "`Ctrl+Shift+L`", "`Ctrl+Shift+K`", "`Ctrl+Shift+U`", "`Ctrl+Shift+H`", "`Alt+Left`",
                     "%% @link", "%% @icon", "publish-secrets.dat", "AES-GCM"
                 })
        {
            Assert.Contains(literal, guide);
        }
    }

    // ---------- Helpers ----------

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
