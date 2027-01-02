// MainWindow.DiagramStudio.cs
// Partial class for MainWindow containing Tools > Modern Diagram Studio… (Ctrl+Shift+N, v1.7): templates,
// an icon and badge picker and a snippet builder for the newer Mermaid diagram kinds (architecture,
// kanban, packet, block, sankey, timeline; catalog in ModernDiagramStudioService), with a live preview
// in a secondary renderer (created on first open, theme-matched, 300 ms debounce). Insert into Editor
// goes through MermaidInsertionPlanner and TryApplySourceEdit (one undo step); Open in New Tab opens an
// untitled dirty tab. The last tab and kind are remembered (StudioSettingsService).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Modern Diagram Studio

        private static readonly TimeSpan StudioPreviewDelay = TimeSpan.FromMilliseconds(300);

        private readonly StudioSettingsService _studioSettings = ResolveAppService<StudioSettingsService>() ?? new StudioSettingsService();
        private IReadOnlyList<StudioCategoryItem>? _studioCategories;
        private string _studioTab = StudioSettingsService.DefaultTab;
        private StudioDiagramKind? _studioKind;
        private bool _isPopulatingStudio;
        private bool _studioCodeIsSnippet;
        private bool _studioPreviewInitStarted;
        private bool _isStudioPreviewReady;
        private int _studioPreviewRenderId;
        private DispatcherTimer? _studioPreviewTimer;
        private string? _studioPendingNewTabCode;
        private readonly Dictionary<string, FrameworkElement> _studioSnippetFields = new(StringComparer.Ordinal);

        /// <summary>Tools > Modern Diagram Studio… (U1 declares the menu item).</summary>
        private void ModernDiagramStudioMenuItem_Click(object sender, RoutedEventArgs e) => _ = ShowModernDiagramStudioAsync();

        /// <summary>
        /// v1.8 (C28) Icons tab footer "More icon packs…": closes the Studio and opens the Tool Drawer's
        /// Icons tab (AWS, GCP, Azure, Kubernetes, System and local folder packs).
        /// </summary>
        private void StudioMoreIconPacksLink_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ModernDiagramStudioDialog.Hide();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Studio not closed: {ex.Message}");
            }
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_isClosed) ShowToolDrawer(ToolDrawerTab.Icons);
            });
        }

        /// <summary>Ctrl+Shift+N / Tools > Modern Diagram Studio…: opens the Studio on the last tab and kind.</summary>
        private async Task ShowModernDiagramStudioAsync()
        {
            if (IsContentDialogOpen() || _isClosed) return;

            try
            {
                _isPopulatingStudio = true;
                try
                {
                    if (_studioCategories == null)
                    {
                        _studioCategories = StudioCategoryItem.CreateAll();
                        StudioCategoryList.ItemsSource = _studioCategories;
                    }

                    _studioKind = _studioSettings.LoadLastKind();
                    StudioCategoryList.SelectedItem = _studioCategories.FirstOrDefault(c => c.Kind == _studioKind) ?? _studioCategories[0];
                    StudioSearchBox.Text = string.Empty;

                    _studioTab = _studioSettings.LoadLastTab();
                    var tabItem = StudioSelectorBar.Items.FirstOrDefault(i => string.Equals(i.Tag as string, _studioTab, StringComparison.Ordinal))
                                  ?? StudioSelectorBar.Items.FirstOrDefault();
                    if (tabItem != null) StudioSelectorBar.SelectedItem = tabItem;

                    RefreshStudioTemplates();
                    RefreshStudioIconCategories();
                    RefreshStudioIcons();
                    RefreshStudioSnippets();
                    StudioSnippetErrorText.Visibility = Visibility.Collapsed;
                    if (StudioTemplateList.SelectedItem == null && StudioTemplateList.Items.Count > 0)
                    {
                        StudioTemplateList.SelectedIndex = 0;
                    }
                    LoadStudioCodeForTab();
                }
                finally
                {
                    _isPopulatingStudio = false;
                }

                UpdateStudioTabPanels();
                UpdateStudioInsertMode();

                _studioPreviewTimer ??= CreateStudioPreviewTimer();
                _ = EnsureStudioPreviewAsync();
                ScheduleStudioPreview();

                await PrepareDialog(ModernDiagramStudioDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Modern Diagram Studio failed: {ex.Message}", ex);
            }
        }

        private DispatcherTimer CreateStudioPreviewTimer()
        {
            var timer = new DispatcherTimer { Interval = StudioPreviewDelay };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                _ = RenderStudioPreviewAsync();
            };
            return timer;
        }

        #endregion

        #region Studio lists and filters

        private string StudioQuery => (StudioSearchBox.Text ?? string.Empty).Trim();

        private void RefreshStudioTemplates()
        {
            var selectedId = (StudioTemplateList.SelectedItem as StudioTemplateItem)?.Id;
            var items = ModernDiagramStudioService.GetTemplates(_studioKind, StudioQuery).Select(t => new StudioTemplateItem(t)).ToList();
            StudioTemplateList.ItemsSource = items;
            var keep = items.FirstOrDefault(i => i.Id == selectedId);
            if (keep != null) StudioTemplateList.SelectedItem = keep;
        }

        private void RefreshStudioIconCategories()
        {
            var selected = (StudioIconCategoryComboBox.SelectedItem as ComboBoxItem)?.Tag as StudioIconCategory?;
            StudioIconCategoryComboBox.Items.Clear();
            StudioIconCategoryComboBox.Items.Add(new ComboBoxItem { Content = "All categories", Tag = null });
            var categories = ModernDiagramStudioService.GetIcons(null, null, _studioKind).Select(i => i.Category).Distinct();
            foreach (var category in categories)
            {
                StudioIconCategoryComboBox.Items.Add(new ComboBoxItem { Content = StudioDisplay.IconCategoryLabel(category), Tag = category });
            }
            StudioIconCategoryComboBox.SelectedItem = StudioIconCategoryComboBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => (i.Tag as StudioIconCategory?) == selected) ?? StudioIconCategoryComboBox.Items[0];
        }

        private void RefreshStudioIcons()
        {
            var category = (StudioIconCategoryComboBox.SelectedItem as ComboBoxItem)?.Tag as StudioIconCategory?;
            StudioIconList.ItemsSource = ModernDiagramStudioService.GetIcons(StudioQuery, category, _studioKind)
                .Select(i => new StudioIconItem(i)).ToList();
        }

        private void RefreshStudioSnippets()
        {
            var selectedId = (StudioSnippetList.SelectedItem as StudioSnippetItem)?.Id;
            var kinds = _studioKind is { } kind ? new[] { kind } : ModernDiagramStudioService.Kinds.ToArray();
            var terms = StudioQuery.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var items = kinds.SelectMany(ModernDiagramStudioService.GetSnippetDefinitions)
                .Where(d => terms.All(t => d.Title.Contains(t, StringComparison.OrdinalIgnoreCase)
                                           || d.Description.Contains(t, StringComparison.OrdinalIgnoreCase)
                                           || d.Kind.ToString().Contains(t, StringComparison.OrdinalIgnoreCase)))
                .Select(d => new StudioSnippetItem(d))
                .ToList();

            var wasPopulating = _isPopulatingStudio;
            _isPopulatingStudio = true;
            try
            {
                StudioSnippetList.ItemsSource = items;
                StudioSnippetList.SelectedItem = items.FirstOrDefault(i => i.Id == selectedId) ?? items.FirstOrDefault();
            }
            finally
            {
                _isPopulatingStudio = wasPopulating;
            }
            BuildStudioSnippetForm();
        }

        private void StudioSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (sender.SelectedItem?.Tag is not string tab) return;
            _studioTab = tab;
            if (_isPopulatingStudio) return;

            LoadStudioCodeForTab();
            UpdateStudioTabPanels();
            UpdateStudioInsertMode();
            ScheduleStudioPreview();
        }

        private void StudioCategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingStudio) return;
            _studioKind = (StudioCategoryList.SelectedItem as StudioCategoryItem)?.Kind;
            RefreshStudioTemplates();
            RefreshStudioIconCategories();
            RefreshStudioIcons();
            RefreshStudioSnippets();
            if (_studioTab == StudioSettingsService.SnippetsTab) UpdateStudioSnippetOutput();
            UpdateStudioInsertMode();
        }

        private void StudioSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingStudio) return;
            RefreshStudioTemplates();
            RefreshStudioIcons();
            RefreshStudioSnippets();
            if (_studioTab == StudioSettingsService.SnippetsTab) UpdateStudioSnippetOutput();
        }

        private void StudioTemplateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingStudio || StudioTemplateList.SelectedItem is not StudioTemplateItem item) return;
            if (_studioTab == StudioSettingsService.SnippetsTab) return;
            SetStudioCode(item.Code, isSnippet: false);
        }

        private void StudioIconCategoryComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingStudio) return;
            RefreshStudioIcons();
        }

        /// <summary>An icon or badge goes into the code at its caret (on its own line); with no code yet, a minimal diagram of its kind is started.</summary>
        private void StudioIconList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not StudioIconItem item) return;

            var code = StudioCodeTextBox.Text ?? string.Empty;
            if (_studioCodeIsSnippet || string.IsNullOrWhiteSpace(code))
            {
                var kind = _studioKind ?? item.Icon.Kinds.FirstOrDefault();
                SetStudioCode(ModernDiagramStudioService.WrapAsDiagram(kind, item.Snippet), isSnippet: false);
                return;
            }

            // TextBox text uses \r line breaks; keep whatever it has
            var newline = code.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : code.Contains('\r') ? "\r" : "\n";
            var caret = System.Math.Clamp(StudioCodeTextBox.SelectionStart + StudioCodeTextBox.SelectionLength, 0, code.Length);
            var lineStart = caret == 0 ? 0 : code.LastIndexOfAny(new[] { '\r', '\n' }, caret - 1) + 1;
            var lineEnd = code.IndexOfAny(new[] { '\r', '\n' }, caret);
            if (lineEnd < 0) lineEnd = code.Length;
            var currentLine = code.Substring(lineStart, lineEnd - lineStart);
            var indent = new string(currentLine.TakeWhile(char.IsWhiteSpace).ToArray());
            if (indent.Length == 0 && lineStart > 0) indent = "    ";

            var snippet = string.Join(newline, item.Snippet.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => indent + l));
            var insert = newline + snippet;
            var updated = code.Insert(lineEnd, insert);
            SetStudioCode(updated, isSnippet: false);
            StudioCodeTextBox.SelectionStart = lineEnd + insert.Length;
            StudioCodeTextBox.Focus(FocusState.Programmatic);
        }

        private void StudioCodeTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingStudio) return;
            UpdateStudioInsertMode();
            ScheduleStudioPreview();
        }

        private void SetStudioCode(string code, bool isSnippet)
        {
            var wasPopulating = _isPopulatingStudio;
            _isPopulatingStudio = true;
            try
            {
                StudioCodeTextBox.Text = code;
                _studioCodeIsSnippet = isSnippet;
            }
            finally
            {
                _isPopulatingStudio = wasPopulating;
            }
            if (!wasPopulating)
            {
                UpdateStudioInsertMode();
                ScheduleStudioPreview();
            }
        }

        /// <summary>Templates / Icons edit a full diagram; the Snippet Builder shows the snippet output.</summary>
        private void LoadStudioCodeForTab()
        {
            if (_studioTab == StudioSettingsService.SnippetsTab)
            {
                UpdateStudioSnippetOutput();
            }
            else if (_studioCodeIsSnippet || string.IsNullOrWhiteSpace(StudioCodeTextBox.Text))
            {
                var template = (StudioTemplateList.SelectedItem as StudioTemplateItem)
                               ?? (StudioTemplateList.Items.Count > 0 ? StudioTemplateList.Items[0] as StudioTemplateItem : null);
                SetStudioCode(template?.Code ?? string.Empty, isSnippet: false);
            }
        }

        private void UpdateStudioTabPanels()
        {
            StudioTemplateList.Visibility = _studioTab == StudioSettingsService.TemplatesTab ? Visibility.Visible : Visibility.Collapsed;
            StudioIconsPanel.Visibility = _studioTab == StudioSettingsService.IconsTab ? Visibility.Visible : Visibility.Collapsed;
            StudioSnippetsPanel.Visibility = _studioTab == StudioSettingsService.SnippetsTab ? Visibility.Visible : Visibility.Collapsed;
            StudioIconPackNoteText.Visibility = _studioTab == StudioSettingsService.SnippetsTab ? Visibility.Collapsed : Visibility.Visible;
        }

        #endregion

        #region Snippet Builder

        private StudioSnippetDefinition? SelectedStudioSnippet => (StudioSnippetList.SelectedItem as StudioSnippetItem)?.Definition;

        private void StudioSnippetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingStudio) return;
            BuildStudioSnippetForm();
            UpdateStudioSnippetOutput();
        }

        /// <summary>Generates the form for the selected snippet: TextBox, ComboBox or NumberBox per parameter.</summary>
        private void BuildStudioSnippetForm()
        {
            StudioSnippetFieldsPanel.Children.Clear();
            _studioSnippetFields.Clear();
            var definition = SelectedStudioSnippet;
            if (definition == null)
            {
                StudioSnippetFieldsPanel.Children.Add(StudioCaption("No snippets match"));
                return;
            }

            StudioSnippetFieldsPanel.Children.Add(StudioCaption(definition.Description));

            foreach (var parameter in definition.Parameters)
            {
                var header = parameter.Required ? parameter.Label : parameter.Label + " (optional)";
                FrameworkElement field;
                switch (parameter.Kind)
                {
                    case StudioParameterKind.Choice:
                    case StudioParameterKind.Icon:
                        {
                            var choices = parameter.Choices ?? (parameter.Kind == StudioParameterKind.Icon
                                ? ModernDiagramStudioService.ArchitectureIconNames
                                : Array.Empty<string>());
                            var combo = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
                            if (!parameter.Required) combo.Items.Add(new ComboBoxItem { Content = "(none)", Tag = string.Empty });
                            foreach (var choice in choices) combo.Items.Add(new ComboBoxItem { Content = choice, Tag = choice });
                            combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, parameter.Default ?? string.Empty, StringComparison.Ordinal))
                                                 ?? combo.Items.FirstOrDefault();
                            combo.SelectionChanged += (_, _) => UpdateStudioSnippetOutput();
                            field = combo;
                            break;
                        }
                    case StudioParameterKind.Integer:
                    case StudioParameterKind.Number:
                        {
                            var number = new NumberBox
                            {
                                Header = header,
                                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                                Value = double.TryParse(parameter.Default, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN,
                                HorizontalAlignment = HorizontalAlignment.Stretch
                            };
                            if (parameter.Min is { } min) number.Minimum = min;
                            if (parameter.Max is { } max) number.Maximum = max;
                            if (parameter.Kind == StudioParameterKind.Integer) number.SmallChange = 1;
                            number.ValueChanged += (_, _) => UpdateStudioSnippetOutput();
                            field = number;
                            break;
                        }
                    default:
                        {
                            var text = new TextBox
                            {
                                Header = header,
                                Text = parameter.Default ?? string.Empty,
                                MaxLength = parameter.MaxLength > 0 ? parameter.MaxLength : 200,
                                IsSpellCheckEnabled = false
                            };
                            if (parameter.Kind == StudioParameterKind.Identifier) text.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas");
                            text.TextChanged += (_, _) => UpdateStudioSnippetOutput();
                            field = text;
                            break;
                        }
                }

                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, parameter.Label);
                _studioSnippetFields[parameter.Name] = field;
                StudioSnippetFieldsPanel.Children.Add(field);
            }
        }

        /// <summary>A wrapping caption line (CaptionTextBlockStyle when the theme resources provide it).</summary>
        private static TextBlock StudioCaption(string text)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            if (Application.Current?.Resources is { } resources
                && resources.TryGetValue("CaptionTextBlockStyle", out var style) && style is Style caption)
            {
                block.Style = caption;
            }
            return block;
        }

        /// <summary>The form's values as BuildSnippet expects them (numbers in invariant culture, "" when empty).</summary>
        private Dictionary<string, string?> ReadStudioSnippetValues(StudioSnippetDefinition definition)
        {
            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var parameter in definition.Parameters)
            {
                if (!_studioSnippetFields.TryGetValue(parameter.Name, out var field)) continue;
                values[parameter.Name] = field switch
                {
                    TextBox text => text.Text,
                    ComboBox combo => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty,
                    NumberBox number when double.IsFinite(number.Value) => parameter.Kind == StudioParameterKind.Integer
                        ? ((long)System.Math.Round(number.Value)).ToString(CultureInfo.InvariantCulture)
                        : number.Value.ToString("0.######", CultureInfo.InvariantCulture),
                    _ => string.Empty
                };
            }
            return values;
        }

        /// <summary>Builds the selected snippet from the form into the code box, with inline validation.</summary>
        private void UpdateStudioSnippetOutput()
        {
            if (_studioTab != StudioSettingsService.SnippetsTab) return;
            var definition = SelectedStudioSnippet;
            if (definition == null)
            {
                SetStudioCode(string.Empty, isSnippet: true);
                StudioSnippetErrorText.Visibility = Visibility.Collapsed;
                return;
            }

            var result = ModernDiagramStudioService.BuildSnippet(definition.Id, ReadStudioSnippetValues(definition), GetCaretDiagramCode(definition.Kind));
            if (result.Success)
            {
                StudioSnippetErrorText.Visibility = Visibility.Collapsed;
                SetStudioCode(result.Code, isSnippet: true);
            }
            else
            {
                var label = definition.Parameters.FirstOrDefault(p => p.Name == result.Field)?.Label;
                StudioSnippetErrorText.Text = string.IsNullOrEmpty(label) ? result.Error ?? "Check the fields" : $"{label}: {result.Error}";
                StudioSnippetErrorText.Visibility = Visibility.Visible;
                SetStudioCode(string.Empty, isSnippet: true);
            }
        }

        /// <summary>The code of the editor diagram holding the caret when it is a <paramref name="kind"/> diagram (next free packet bit, duplicate ids).</summary>
        private string? GetCaretDiagramCode(StudioDiagramKind kind)
        {
            try
            {
                if (_tabService.ActiveTab == null) return null;
                var text = string.Join("\n", CodeEditor.Lines);
                var isMarkdown = IsMarkdownContent(_currentContentType);
                var caretLine = System.Math.Max(0, CodeEditor.CurrentLineIndex) + 1;
                var block = MermaidElementLocator.EnumerateBlocks(text, isMarkdown)
                    .FirstOrDefault(b => caretLine >= (b.FenceLine > 0 ? b.FenceLine : 1) && caretLine <= (b.CloseFenceLine ?? b.ContentEndLine));
                if (block == null || ModernDiagramStudioService.FromLocatorType(block.Type) != kind) return null;
                var lines = text.Split('\n');
                var start = System.Math.Clamp(block.ContentStartLine, 1, lines.Length);
                var end = System.Math.Clamp(block.ContentEndLine, start, lines.Length);
                return string.Join("\n", lines.Skip(start - 1).Take(end - start + 1));
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Studio: caret diagram not read: {ex.Message}");
                return null;
            }
        }

        #endregion

        #region Insert into Editor / Open in New Tab

        /// <summary>What the current tab inserts: a full diagram (templates, icons) or snippet lines.</summary>
        private (string Code, bool IsFullDiagram, StudioDiagramKind? Kind) GetStudioInsertRequest()
        {
            var code = StudioCodeTextBox.Text ?? string.Empty;
            code = code.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            if (_studioTab == StudioSettingsService.SnippetsTab && SelectedStudioSnippet is { } snippet)
            {
                return (code, false, snippet.Kind);
            }
            return (code, true, ModernDiagramStudioService.DetectKind(code));
        }

        /// <summary>The full diagram for Open in New Tab: the code, or for a snippet its minimal diagram (header + snippet).</summary>
        private string GetStudioFullDiagram()
        {
            var request = GetStudioInsertRequest();
            return !request.IsFullDiagram && request.Kind is { } kind
                ? ModernDiagramStudioService.WrapAsDiagram(kind, request.Code)
                : request.Code;
        }

        /// <summary>
        /// Plans inserting the Studio code into the editor (MermaidInsertionPlanner) at the caret /
        /// selection and, with <paramref name="apply"/>, applies it as one undoable edit. A snippet whose
        /// diagram kind isn't at the caret goes in as a new diagram. <paramref name="description"/> is the
        /// StudioInsertModeText sentence (or the refusal). Returns true when the insert is possible / done.
        /// </summary>
        private bool InsertStudioCodeIntoEditor(bool apply, out string description)
        {
            description = "Open a document to insert into the editor";
            if (_tabService.ActiveTab == null) return false;

            var request = GetStudioInsertRequest();
            if (string.IsNullOrWhiteSpace(request.Code))
            {
                description = _studioTab == StudioSettingsService.SnippetsTab ? "Fix the snippet fields to insert it" : "Nothing to insert";
                return false;
            }

            var text = string.Join("\n", CodeEditor.Lines);
            var isMarkdown = IsMarkdownContent(_currentContentType);
            var caretLine = (CodeEditor.CursorPosition?.LineNumber ?? System.Math.Max(0, CodeEditor.CurrentLineIndex)) + 1;
            var caretColumn = (CodeEditor.CursorPosition?.CharacterPosition ?? 0) + 1;
            var selection = GetEditorSelectionLines(text);

            var plan = MermaidInsertionPlanner.PlanInsert(text, isMarkdown, caretLine, caretColumn,
                request.Code, request.IsFullDiagram, request.Kind, selection);
            var asNewDiagram = false;
            if (!plan.Success && !request.IsFullDiagram && request.Kind is { } kind)
            {
                // "This snippet needs a packet diagram; it will be inserted as a new diagram"
                var wrapped = MermaidInsertionPlanner.PlanInsert(text, isMarkdown, caretLine, caretColumn,
                    ModernDiagramStudioService.WrapAsDiagram(kind, request.Code), true, null, selection);
                if (wrapped.Success)
                {
                    plan = wrapped;
                    asNewDiagram = true;
                }
            }

            description = StudioDisplay.DescribeInsert(plan, request.Kind, asNewDiagram);
            if (!plan.Success || plan.Edit == null) return false;
            if (!apply) return true;

            if (!TryApplySourceEdit(plan.Edit, out var error))
            {
                description = error ?? "The document changed. Try again.";
                return false;
            }

            RevealSourceLine(plan.CaretLineAfter);
            _logger.LogInformation($"Studio code inserted ({plan.Mode}, {request.Code.Length} chars)");
            return true;
        }

        /// <summary>1-based first and last lines of the editor selection; null without a selection.</summary>
        private (int StartLine, int EndLine)? GetEditorSelectionLines(string text)
        {
            try
            {
                if (!CodeEditor.HasSelection || CodeEditor.CalculateSelectionPosition() is not { Length: > 0 } selection) return null;
                var start = System.Math.Clamp(selection.Index, 0, text.Length);
                var end = System.Math.Clamp(selection.Index + selection.Length, start, text.Length);
                int LineAt(int offset) => 1 + text.Take(offset).Count(c => c == '\n');
                var endLine = LineAt(end);
                // A selection ending at the start of a line doesn't include that line
                if (end > start && end <= text.Length && end > 0 && text[end - 1] == '\n') endLine--;
                return (LineAt(start), System.Math.Max(LineAt(start), endLine));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void UpdateStudioInsertMode()
        {
            bool ok;
            string description;
            try
            {
                ok = InsertStudioCodeIntoEditor(apply: false, out description);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Studio insert plan failed: {ex.Message}");
                ok = false;
                description = "The code can't be inserted here";
            }

            // Not colour alone: a refusal starts with a warning sign
            StudioInsertModeText.Text = ok ? description : "⚠ " + description;
            ModernDiagramStudioDialog.IsPrimaryButtonEnabled = ok;
            ModernDiagramStudioDialog.IsSecondaryButtonEnabled = !string.IsNullOrWhiteSpace(StudioCodeTextBox.Text);
        }

        private void ModernDiagramStudioDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            try
            {
                if (!InsertStudioCodeIntoEditor(apply: true, out var description))
                {
                    args.Cancel = true;
                    StudioInsertModeText.Text = description;
                    return;
                }
                ShowToast("Inserted from Modern Diagram Studio. Press Ctrl+Z to undo.");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Studio insert failed: {ex.Message}", ex);
                args.Cancel = true;
                StudioInsertModeText.Text = "The code could not be inserted.";
            }
        }

        private void ModernDiagramStudioDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            var code = GetStudioFullDiagram();
            if (string.IsNullOrWhiteSpace(code))
            {
                args.Cancel = true;
                return;
            }
            _studioPendingNewTabCode = code;
        }

        private void ModernDiagramStudioDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            _studioPreviewTimer?.Stop();
            _studioSettings.SaveLastTab(_studioTab);
            _studioSettings.SaveLastKind(_studioKind);

            if (_studioPendingNewTabCode is { } code)
            {
                _studioPendingNewTabCode = null;
                DispatcherQueue.TryEnqueue(() => _ = OpenSourceInNewTabAsync(code, ContentType.Mermaid,
                    "Opened from Modern Diagram Studio. Save it to keep it"));
            }
        }

        #endregion

        #region Studio preview (secondary renderer)

        private void ScheduleStudioPreview()
        {
            if (_studioPreviewTimer == null) return;
            _studioPreviewTimer.Stop();
            _studioPreviewTimer.Start();
        }

        /// <summary>Realises StudioPreviewBrowser (x:Load="False") and starts its renderer page on first open.</summary>
        private async Task EnsureStudioPreviewAsync()
        {
            if (_studioPreviewInitStarted) return;
            _studioPreviewInitStarted = true;

            try
            {
                if (ModernDiagramStudioDialog.FindName("StudioPreviewBrowser") is not WebView2 browser)
                {
                    throw new InvalidOperationException("The preview control could not be created.");
                }
                StudioPreviewBrowser = browser;
                await InitializeSecondaryRendererAsync(browser, StudioPreview_WebMessageReceived);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Modern Diagram Studio preview unavailable: {ex.Message}");
                StudioPreviewStatusText.Text = "Live preview unavailable";
                StudioPreviewStatusText.Visibility = Visibility.Visible;
            }
        }

        private void StudioPreview_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!TryParseSecondaryMessage(e, out var message)) return;
            switch (message.Type)
            {
                case WebMessageTypes.Ready:
                    _isStudioPreviewReady = true;
                    StudioPreviewStatusText.Visibility = Visibility.Collapsed;
                    ScheduleStudioPreview();
                    break;
                case WebMessageTypes.RenderError:
                    // The page shows the error inline in the preview
                    _logger.LogDebug($"Studio preview render error: {LogSanitizer.Sanitize(message.GetString("error"), 200)}");
                    break;
                // clicks, keys and scroll messages: ignored (preview only)
            }
        }

        private string GetStudioPreviewCode()
        {
            var request = GetStudioInsertRequest();
            if (string.IsNullOrWhiteSpace(request.Code)) return string.Empty;
            return !request.IsFullDiagram && request.Kind is { } kind
                ? ModernDiagramStudioService.WrapAsDiagram(kind, request.Code)
                : request.Code;
        }

        private async Task RenderStudioPreviewAsync()
        {
            if (!_isStudioPreviewReady || StudioPreviewBrowser?.CoreWebView2 == null) return;

            try
            {
                var code = GetStudioPreviewCode();
                var theme = PreviewTheme == ThemeMode.Light ? "light" : "dark";
                var renderId = ++_studioPreviewRenderId;
                var core = StudioPreviewBrowser.CoreWebView2;
                await core.ExecuteScriptAsync($"window.setAppTheme && window.setAppTheme('{theme}')");
                await core.ExecuteScriptAsync("window.setClickToInspect && window.setClickToInspect(false)");
                await PushDiagramThemePresetAsync(StudioPreviewBrowser, CurrentPreviewThemeConfig);
                await core.ExecuteScriptAsync(
                    $"window.renderMermaid && window.renderMermaid({JsonSerializer.Serialize(code)}, '{theme}', {{\"renderId\":{renderId},\"docId\":null,\"scroll\":null,\"lineMap\":[]}})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Studio preview not rendered: {ex.Message}");
            }
        }

        #endregion
    }
}
