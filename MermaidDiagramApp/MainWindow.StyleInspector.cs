// MainWindow.StyleInspector.cs
// Partial class for MainWindow containing the v1.8 Visual Style Inspector (Tool Drawer > Style,
// Ctrl+Shift+L) and the Smart Layout presets (Tools > Smart Layout, the page's layout pill). The
// style target follows the Diagram Inspector, the canvas selection (styleTargetSelected, nodes and
// edges) and the target dropdown; the fields show the effective style with its provenance. Apply
// writes only the edited fields through MermaidStyleInspectorService as ONE undoable edit
// (ApplyCanvasEdit); Reset Style removes the element's own style line. Layout presets write the
// front matter config / header direction through MermaidLayoutPresetService, also as one edit.
// Flowcharts only in this version.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Visual Style Inspector

        private const string StyleFillField = "fill";
        private const string StyleStrokeField = "stroke";
        private const string StyleTextField = "text";
        private const string StyleWidthField = "width";
        private const string StyleDashField = "dash";
        private const string StyleWeightField = "weight";
        private const string StyleRadiusField = "radius";
        private const string StyleIconField = "icon";
        private const string DefaultFontWeightChoice = "(default)";

        private static readonly (string Label, string Value)[] DashChoices =
        {
            ("Solid", "0"), ("Dashed (6 4)", "6 4"), ("Dotted (2 3)", "2 3"), ("Long dash (10 6)", "10 6")
        };

        /// <summary>The diagram the Style Inspector works on (-1 = the diagram at the caret).</summary>
        private int _styleDiagramIndex = -1;
        private StyleTarget? _styleTarget;
        private IReadOnlyList<StyleTarget> _styleTargets = Array.Empty<StyleTarget>();
        private readonly HashSet<string> _styleDirtyFields = new(StringComparer.Ordinal);
        private string? _styleIconId;
        private string _styleColorField = StyleFillField;
        private bool _isPopulatingStyle;
        private bool _isSettingStylePickerColor;
        private bool _isStyleSupported;
        private Brush? _stylePreviewDefaultBackground;
        private Brush? _stylePreviewDefaultBorder;
        private Brush? _stylePreviewDefaultForeground;

        /// <summary>Swatches (curated + recent colours) and the Apply/Reset wiring; from InitializeSubDiagramsAndStyle.</summary>
        private void InitializeStyleInspector()
        {
            // The chip's theme brushes from the XAML, used when a colour field is empty or not a hex value
            _stylePreviewDefaultBackground = StylePreviewChip.Background;
            _stylePreviewDefaultBorder = StylePreviewChip.BorderBrush;
            _stylePreviewDefaultForeground = StylePreviewChipText.Foreground;
            RefreshStyleSwatches();
            UpdateStyleFieldState();
        }

        private void RefreshStyleSwatches()
        {
            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var items = new List<StyleSwatchItem>();
                foreach (var hex in MermaidStyleValueValidator.CuratedSwatches.Concat(StyleInspectorSettings.LoadRecentColors()))
                {
                    if (!seen.Add(hex) || !StyleSwatchItem.TryParseHex(hex, out _)) continue;
                    items.Add(new StyleSwatchItem(hex));
                }
                StyleSwatchList.ItemsSource = items;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Style swatches not built: {ex.Message}");
            }
        }

        /// <summary>The Style tab became visible: re-read the document and focus the target box on Ctrl+Shift+L.</summary>
        private void OnStyleTabShown(bool focus)
        {
            RefreshStyleTargets();
            PushPageStyleTarget();
            if (focus)
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => StyleTargetCombo.Focus(FocusState.Programmatic));
            }
        }

        /// <summary>Another tab became active: the target belongs to the old document.</summary>
        private void OnStyleDocumentChanged()
        {
            _styleTarget = null;
            _styleDiagramIndex = -1;
            if (IsStyleTabVisible) RefreshStyleTargets();
        }

        private bool IsStyleTabVisible => IsToolDrawerVisible && _toolDrawerTab == ToolDrawerTab.Style;

        /// <summary>Sets the target (Inspector, canvas, menu) and refreshes the panel when it's visible.</summary>
        private void SetStyleTarget(int diagramIndex, StyleTarget? target)
        {
            _styleDiagramIndex = diagramIndex;
            _styleTarget = target;
            if (!IsStyleTabVisible) return;
            RefreshStyleTargets();
            PushPageStyleTarget();
        }

        /// <summary>Lists the diagram's nodes, subgraphs, classes and edges and reloads the fields for the target.</summary>
        private void RefreshStyleTargets()
        {
            _isPopulatingStyle = true;
            try
            {
                var text = GetEditorText();
                var isMarkdown = IsActiveDocumentMarkdown();
                if (_styleDiagramIndex < 0) _styleDiagramIndex = GetDiagramIndexAtCaret();
                var doc = _styleDiagramIndex >= 0 ? MermaidStyleInspectorService.Parse(text, isMarkdown, _styleDiagramIndex) : null;
                _isStyleSupported = doc != null;
                if (doc == null)
                {
                    _styleTargets = Array.Empty<StyleTarget>();
                    StyleTargetCombo.ItemsSource = null;
                    StyleClassCombo.ItemsSource = null;
                    _styleTarget = null;
                    SetStyleStatus(_styleDiagramIndex < 0 ? "Open a flowchart to style it." : MermaidStyleInspectorService.NotFlowchartMessage);
                    return;
                }

                _styleTargets = MermaidStyleInspectorService.ListTargets(doc, text);
                var labels = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var element in MermaidElementLocator.EnumerateElements(text, isMarkdown).Where(el => el.DiagramIndex == _styleDiagramIndex))
                {
                    labels.TryAdd(element.Id, element.Label);
                }

                var items = _styleTargets.Select(t =>
                {
                    if (t.Kind == StyleTargetKind.Edge)
                    {
                        var (from, to) = SplitEdgeId(t.Id);
                        return new StyleTargetItem(t, null, from, to);
                    }
                    return new StyleTargetItem(t, labels.TryGetValue(t.Id, out var label) ? label : null);
                }).ToList();
                StyleTargetCombo.ItemsSource = items;
                StyleClassCombo.ItemsSource = doc.ClassDefs.SelectMany(d => d.Names)
                    .Where(n => !string.Equals(n, "default", StringComparison.Ordinal))
                    .Distinct(StringComparer.Ordinal).ToList();

                var match = _styleTarget == null ? null : items.FirstOrDefault(i => SameStyleTarget(i.Target, _styleTarget));
                if (match == null) _styleTarget = null;
                StyleTargetCombo.SelectedItem = match;
                LoadStyleFields(doc, labels);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Style targets not listed: {ex.Message}");
            }
            finally
            {
                _isPopulatingStyle = false;
                UpdateStyleFieldState();
            }
        }

        /// <summary>Shows the target's effective style (fields not dirty), provenance and icon.</summary>
        private void LoadStyleFields(StyleDocument doc, IReadOnlyDictionary<string, string> labels)
        {
            _styleDirtyFields.Clear();
            StyleInspectorErrorText.Visibility = Visibility.Collapsed;
            var target = _styleTarget;
            var style = target != null ? MermaidStyleInspectorService.GetEffectiveStyle(doc, target) : null;
            var effective = style?.Style ?? new MermaidStyle();

            StyleFillHexBox.Text = effective.FillColor ?? string.Empty;
            StyleStrokeHexBox.Text = effective.StrokeColor ?? string.Empty;
            StyleTextHexBox.Text = effective.TextColor ?? string.Empty;
            StyleStrokeWidthCombo.SelectedItem = null;
            StyleStrokeWidthCombo.Text = effective.StrokeWidth is double width ? FormatStyleNumber(width) : string.Empty;
            var dash = DashChoices.FirstOrDefault(c => string.Equals(c.Value, effective.StrokeDashArray, StringComparison.Ordinal));
            StyleDashCombo.SelectedItem = null;
            StyleDashCombo.Text = dash.Label ?? effective.StrokeDashArray ?? string.Empty;
            StyleFontWeightCombo.SelectedItem = StyleFontWeightCombo.Items.OfType<string>()
                .FirstOrDefault(i => string.Equals(i, effective.FontWeight, StringComparison.OrdinalIgnoreCase)) ?? DefaultFontWeightChoice;
            StyleRadiusBox.Text = effective.BorderRadius is double radius ? FormatStyleNumber(radius) : string.Empty;
            _styleIconId = effective.IconId;
            StyleIconText.Text = string.IsNullOrEmpty(_styleIconId) ? "(none)" : _styleIconId;

            // Nodes can be styled as a class; subgraphs, classes and edges only directly
            var isNode = target?.Kind == StyleTargetKind.Node;
            StyleApplyModeClassRadio.IsEnabled = isNode;
            StyleClassCombo.IsEnabled = isNode;
            StyleNewClassButton.IsEnabled = isNode;
            if (!isNode) StyleApplyModeNodeRadio.IsChecked = true;
            StyleChooseIconButton.IsEnabled = isNode;

            StyleProvenanceText.Text = style == null ? string.Empty : DescribeStyleProvenance(style);
            StylePreviewChipText.Text = target == null
                ? "Preview"
                : labels.TryGetValue(target.Id, out var label) && !string.IsNullOrWhiteSpace(label) ? label : target.Id;
            SetStyleStatus(target == null
                ? (doc.EdgeStylingUnsupportedReason ?? "Click a node or edge in the preview, or pick a target.")
                : target.Kind == StyleTargetKind.Edge && doc.EdgeStylingUnsupportedReason != null ? doc.EdgeStylingUnsupportedReason : string.Empty);
        }

        private static string DescribeStyleProvenance(EffectiveStyle style)
        {
            var parts = new List<string>();
            foreach (var (key, value) in style.Provenance)
            {
                var source = value.Source switch
                {
                    StyleValueSource.ClassDefDefault => "from classDef default",
                    StyleValueSource.ClassDef => "from class " + value.ClassName,
                    StyleValueSource.NodeStyle => key == "icon" ? $"from @icon line {value.Line}" : $"from style line {value.Line}",
                    StyleValueSource.LinkStyleDefault => "from linkStyle default",
                    StyleValueSource.LinkStyle => $"from linkStyle line {value.Line}",
                    _ => "default"
                };
                parts.Add(key + " " + source);
            }
            return parts.Count == 0 ? "Mermaid's default look (no style set)" : string.Join(" · ", parts);
        }

        /// <summary>Enables Apply / Reset and refreshes the preview chip and the directive preview.</summary>
        private void UpdateStyleFieldState()
        {
            try
            {
                var hasTarget = _isStyleSupported && _styleTarget != null;
                StyleResetButton.IsEnabled = hasTarget && _styleTarget!.Kind != StyleTargetKind.ClassDef;
                var style = BuildStyleFromFields(out var error);
                if (error != null && _styleDirtyFields.Count > 0)
                {
                    StyleInspectorErrorText.Text = error;
                    StyleInspectorErrorText.Visibility = Visibility.Visible;
                }
                else
                {
                    StyleInspectorErrorText.Visibility = Visibility.Collapsed;
                }
                StyleApplyButton.IsEnabled = hasTarget && _styleDirtyFields.Count > 0 && error == null;
                StyleDirectivePreviewText.Text = hasTarget && style != null && error == null
                    ? MermaidStyleInspectorService.PreviewDirective(_styleTarget!, style, GetStyleApplyMode(), GetStyleClassName())
                        + (style.IconId != null ? $"\n%% @icon {_styleTarget!.Id} {style.IconId}" : string.Empty)
                    : string.Empty;
                UpdateStylePreviewChip();
                UpdateColorSwatch(StyleFillSwatch, StyleFillHexBox.Text);
                UpdateColorSwatch(StyleStrokeSwatch, StyleStrokeHexBox.Text);
                UpdateColorSwatch(StyleTextSwatch, StyleTextHexBox.Text);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Style panel state not updated: {ex.Message}");
            }
        }

        /// <summary>The style Apply writes: only the fields the user edited (others keep the existing pairs).</summary>
        private MermaidStyle? BuildStyleFromFields(out string? error)
        {
            error = null;
            string? fill = null, stroke = null, textColor = null, dash = null, weight = null;
            double? width = null, radius = null;

            string? ReadColor(TextBox box, string label, ref string? err)
            {
                var value = box.Text?.Trim() ?? string.Empty;
                if (value.Length == 0) return null;
                var message = MermaidStyleValueValidator.ValidateColor(value, label);
                if (message != null) err ??= message;
                return message == null ? value : null;
            }

            if (_styleDirtyFields.Contains(StyleFillField)) fill = ReadColor(StyleFillHexBox, "Fill", ref error);
            if (_styleDirtyFields.Contains(StyleStrokeField)) stroke = ReadColor(StyleStrokeHexBox, "Stroke", ref error);
            if (_styleDirtyFields.Contains(StyleTextField)) textColor = ReadColor(StyleTextHexBox, "Text", ref error);

            if (_styleDirtyFields.Contains(StyleWidthField))
            {
                var value = GetComboText(StyleStrokeWidthCombo);
                if (value.Length > 0)
                {
                    if (MermaidStyleValueValidator.TryParseStrokeWidth(value, out var parsed, out var message)) width = parsed;
                    else error ??= message;
                }
            }
            if (_styleDirtyFields.Contains(StyleDashField))
            {
                var value = GetComboText(StyleDashCombo);
                var choice = DashChoices.FirstOrDefault(c => string.Equals(c.Label, value, StringComparison.OrdinalIgnoreCase));
                dash = choice.Value ?? (value.Length == 0 ? null : value);
                var message = MermaidStyleValueValidator.ValidateDashArray(dash);
                if (message != null) error ??= message;
            }
            if (_styleDirtyFields.Contains(StyleWeightField))
            {
                var value = StyleFontWeightCombo.SelectedItem as string;
                weight = string.IsNullOrEmpty(value) || value == DefaultFontWeightChoice ? null : value;
            }
            if (_styleDirtyFields.Contains(StyleRadiusField))
            {
                var value = StyleRadiusBox.Text?.Trim() ?? string.Empty;
                if (value.Length > 0)
                {
                    if (MermaidStyleValueValidator.TryParseBorderRadius(value, out var parsed, out var message)) radius = parsed;
                    else error ??= message;
                }
            }
            var icon = _styleDirtyFields.Contains(StyleIconField) ? _styleIconId : null;

            if (GetStyleApplyMode() == StyleApplyMode.ClassDefinition)
            {
                var message = MermaidStyleValueValidator.ValidateClassName(GetStyleClassName(), forAssignment: true);
                if (message != null) error ??= message;
            }
            return new MermaidStyle(fill, stroke, width, dash, textColor, weight, radius, icon);
        }

        private void StyleField_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            MarkStyleFieldDirty(sender);
        }

        private void StyleField_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            MarkStyleFieldDirty(sender);
        }

        private void StyleCombo_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
        {
            // Not handled: the ComboBox keeps the custom text; read through GetComboText
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => MarkStyleFieldDirty(sender));
        }

        private void MarkStyleFieldDirty(object sender)
        {
            if (_isPopulatingStyle) return;
            var field = sender switch
            {
                _ when ReferenceEquals(sender, StyleFillHexBox) => StyleFillField,
                _ when ReferenceEquals(sender, StyleStrokeHexBox) => StyleStrokeField,
                _ when ReferenceEquals(sender, StyleTextHexBox) => StyleTextField,
                _ when ReferenceEquals(sender, StyleStrokeWidthCombo) => StyleWidthField,
                _ when ReferenceEquals(sender, StyleDashCombo) => StyleDashField,
                _ when ReferenceEquals(sender, StyleFontWeightCombo) => StyleWeightField,
                _ when ReferenceEquals(sender, StyleRadiusBox) => StyleRadiusField,
                _ => null
            };
            if (field != null) _styleDirtyFields.Add(field);
            SetStyleStatus(string.Empty);
            UpdateStyleFieldState();
        }

        private void StyleTargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingStyle) return;
            if (StyleTargetCombo.SelectedItem is not StyleTargetItem item) return;
            _styleTarget = item.Target;
            RefreshStyleTargets();
            PushPageStyleTarget();
        }

        private void StyleApplyMode_Checked(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingStyle) return;
            UpdateStyleFieldState();
        }

        private void StyleClassCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingStyle) return;
            if (StyleClassCombo.SelectedItem != null) StyleApplyModeClassRadio.IsChecked = true;
            UpdateStyleFieldState();
        }

        private void StyleClassCombo_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
        {
            StyleApplyModeClassRadio.IsChecked = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateStyleFieldState);
        }

        /// <summary>"+ New class": suggests an unused class name and switches to class mode.</summary>
        private void StyleNewClassButton_Click(object sender, RoutedEventArgs e)
        {
            var existing = (StyleClassCombo.ItemsSource as IEnumerable<string>)?.ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
            var n = 1;
            while (existing.Contains("style" + n.ToString(CultureInfo.InvariantCulture))) n++;
            StyleClassCombo.SelectedItem = null;
            StyleClassCombo.Text = "style" + n.ToString(CultureInfo.InvariantCulture);
            StyleApplyModeClassRadio.IsChecked = true;
            StyleClassCombo.Focus(FocusState.Programmatic);
            UpdateStyleFieldState();
        }

        private void StyleColorBox_GotFocus(object sender, RoutedEventArgs e)
        {
            _styleColorField = ReferenceEquals(sender, StyleStrokeHexBox) ? StyleStrokeField
                : ReferenceEquals(sender, StyleTextHexBox) ? StyleTextField
                : StyleFillField;
        }

        private void StyleColorPickerButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement button) return;
            _styleColorField = button.Tag as string ?? StyleFillField;
            if (StyleSwatchItem.TryParseHex(GetStyleColorBox(_styleColorField).Text?.Trim(), out var color))
            {
                _isSettingStylePickerColor = true;
                try
                {
                    StyleColorPicker.Color = color;
                }
                finally
                {
                    _isSettingStylePickerColor = false;
                }
            }
            StyleColorFlyout.ShowAt(button);
        }

        private void StyleColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_isSettingStylePickerColor || _isPopulatingStyle) return;
            var c = args.NewColor;
            GetStyleColorBox(_styleColorField).Text = string.Create(CultureInfo.InvariantCulture, $"#{c.R:x2}{c.G:x2}{c.B:x2}");
        }

        private void StyleSwatchList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is StyleSwatchItem swatch) GetStyleColorBox(_styleColorField).Text = swatch.Hex;
        }

        private void StyleNoneSwatchButton_Click(object sender, RoutedEventArgs e)
        {
            GetStyleColorBox(_styleColorField).Text = "transparent";
        }

        private TextBox GetStyleColorBox(string field) => field switch
        {
            StyleStrokeField => StyleStrokeHexBox,
            StyleTextField => StyleTextHexBox,
            _ => StyleFillHexBox
        };

        /// <summary>"Choose…": the Icons tab in pick mode; the picked icon comes back to the Style tab.</summary>
        private void StyleChooseIconButton_Click(object sender, RoutedEventArgs e)
        {
            if (_styleTarget?.Kind != StyleTargetKind.Node) return;
            var target = _styleTarget;
            var diagramIndex = _styleDiagramIndex;
            ShowToolDrawer(ToolDrawerTab.Icons);
            BeginIconPick(iconId =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    _styleTarget = target;
                    _styleDiagramIndex = diagramIndex;
                    ShowToolDrawer(ToolDrawerTab.Style);
                    if (MermaidStyleValueValidator.ValidateIconId(iconId) != null) return;
                    _styleIconId = iconId;
                    _styleDirtyFields.Add(StyleIconField);
                    StyleIconText.Text = iconId;
                    UpdateStyleFieldState();
                });
            });
        }

        /// <summary>Apply: one undoable edit with the edited fields (an idempotent apply pushes no undo step).</summary>
        private void StyleApplyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_styleTarget is not { } target || _styleDiagramIndex < 0) return;
            try
            {
                var style = BuildStyleFromFields(out var error);
                if (style == null || error != null)
                {
                    ShowStyleError(error ?? "Check the values.");
                    return;
                }

                var text = GetEditorText();
                var result = MermaidStyleInspectorService.ApplyStyle(text, IsActiveDocumentMarkdown(), _styleDiagramIndex, target, style,
                    GetStyleApplyMode(), GetStyleApplyMode() == StyleApplyMode.ClassDefinition ? GetStyleClassName() : null);
                if (!ApplyStyleResult(result)) return;

                foreach (var hex in new[] { style.FillColor, style.StrokeColor, style.TextColor })
                {
                    if (MermaidStyleValueValidator.IsHexColor(hex)) StyleInspectorSettings.AddRecentColor(hex);
                }
                RefreshStyleSwatches();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Style apply failed: {ex.Message}", ex);
                ShowStyleError("The style could not be applied.");
            }
        }

        /// <summary>Reset Style: removes the style line; for a node with class assignments, asks first.</summary>
        private void StyleResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (_styleTarget is not { } target || _styleDiagramIndex < 0) return;
            if (target.Kind == StyleTargetKind.Node)
            {
                var doc = MermaidStyleInspectorService.Parse(GetEditorText(), IsActiveDocumentMarkdown(), _styleDiagramIndex);
                if (doc != null && doc.ClassAssignments.Any(a => a.Ids.Contains(target.Id, StringComparer.Ordinal)))
                {
                    FlyoutBase.ShowAttachedFlyout(StyleResetButton);
                    return;
                }
            }
            ResetStyleTarget(alsoRemoveClasses: false);
        }

        private void StyleResetWithClassesButton_Click(object sender, RoutedEventArgs e)
        {
            StyleResetConfirmFlyout.Hide();
            ResetStyleTarget(alsoRemoveClasses: true);
        }

        private void StyleResetStyleOnlyButton_Click(object sender, RoutedEventArgs e)
        {
            StyleResetConfirmFlyout.Hide();
            ResetStyleTarget(alsoRemoveClasses: false);
        }

        private void ResetStyleTarget(bool alsoRemoveClasses)
        {
            if (_styleTarget is not { } target || _styleDiagramIndex < 0) return;
            try
            {
                var result = MermaidStyleInspectorService.ResetStyle(GetEditorText(), IsActiveDocumentMarkdown(), _styleDiagramIndex, target, alsoRemoveClasses);
                ApplyStyleResult(result);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Style reset failed: {ex.Message}", ex);
                ShowStyleError("The style could not be reset.");
            }
        }

        /// <summary>
        /// Applies a style service result through ApplyCanvasEdit (one undo step) after checking it still
        /// matches the editor; Success with no edit means "nothing changed" (no undo step). True when applied.
        /// </summary>
        private bool ApplyStyleResult(CanvasEditResult result)
        {
            if (!result.Success)
            {
                ShowStyleError(result.ErrorMessage ?? "The change could not be applied.");
                return false;
            }
            if (result.Edit == null)
            {
                SetStyleStatus(result.Summary);
                return false;
            }
            if (!MermaidSourceEditService.MatchesExpected(CodeEditor.Lines.ToList(), result.Edit))
            {
                ShowStyleError("The diagram changed. Try again.");
                return false;
            }

            ApplyCanvasEdit(result, undoHint: true);
            RefreshStyleTargets();
            SetStyleStatus("Applied. Ctrl+Z to undo.");
            _logger.LogInformation($"Style edit: {LogSanitizer.Sanitize(result.Summary, 120)}");
            return true;
        }

        private void ShowStyleError(string message)
        {
            StyleInspectorErrorText.Text = message;
            StyleInspectorErrorText.Visibility = Visibility.Visible;
        }

        private void SetStyleStatus(string message) => StyleInspectorStatusText.Text = message;

        private StyleApplyMode GetStyleApplyMode() =>
            StyleApplyModeClassRadio.IsChecked == true && _styleTarget?.Kind == StyleTargetKind.Node
                ? StyleApplyMode.ClassDefinition
                : StyleApplyMode.NodeOverride;

        private string GetStyleClassName() => GetComboText(StyleClassCombo);

        private static string GetComboText(ComboBox combo) =>
            ((combo.SelectedItem as string) ?? combo.Text ?? string.Empty).Trim();

        private void UpdateStylePreviewChip()
        {
            StylePreviewChip.Background = TryMakeBrush(StyleFillHexBox.Text) ?? _stylePreviewDefaultBackground;
            StylePreviewChip.BorderBrush = TryMakeBrush(StyleStrokeHexBox.Text) ?? _stylePreviewDefaultBorder;
            var width = MermaidStyleValueValidator.TryParseStrokeWidth(GetComboText(StyleStrokeWidthCombo), out var w, out _) ? w : 1;
            StylePreviewChip.BorderThickness = new Thickness(System.Math.Clamp(width, 0, 6));
            var radius = MermaidStyleValueValidator.TryParseBorderRadius(StyleRadiusBox.Text, out var r, out _) ? r : 4;
            StylePreviewChip.CornerRadius = new CornerRadius(System.Math.Clamp(radius, 0, 20));
            StylePreviewChipText.Foreground = TryMakeBrush(StyleTextHexBox.Text) ?? _stylePreviewDefaultForeground;
            var weight = StyleFontWeightCombo.SelectedItem as string;
            StylePreviewChipText.FontWeight = weight switch
            {
                "bold" or "bolder" or "600" or "700" or "900" => FontWeights.Bold,
                "lighter" or "300" => FontWeights.Light,
                "500" => FontWeights.Medium,
                _ => FontWeights.Normal
            };
        }

        private static void UpdateColorSwatch(Border swatch, string? hex)
        {
            swatch.Background = TryMakeBrush(hex) ?? new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }

        /// <summary>A brush for a valid #rgb / #rrggbb(aa) value (named and functional colours aren't drawn).</summary>
        private static SolidColorBrush? TryMakeBrush(string? hex) =>
            StyleSwatchItem.TryParseHex(hex?.Trim(), out var color) ? new SolidColorBrush(color) : null;

        private static string FormatStyleNumber(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

        private static (string? From, string? To) SplitEdgeId(string id)
        {
            var arrow = id.IndexOf("-->", StringComparison.Ordinal);
            return arrow > 0 ? (id.Substring(0, arrow), id.Substring(arrow + 3)) : (null, null);
        }

        private static bool SameStyleTarget(StyleTarget a, StyleTarget b) =>
            a.Kind == b.Kind && (a.Kind == StyleTargetKind.Edge ? a.EdgeOrdinal == b.EdgeOrdinal : string.Equals(a.Id, b.Id, StringComparison.Ordinal));

        /// <summary>
        /// <c>window.setStyleTarget</c>: outlines the target while the Style tab is visible; null clears it.
        /// Edges are named by from / to / occurrence (the page's data-ast scheme).
        /// </summary>
        private void PushPageStyleTarget()
        {
            var target = _styleTarget;
            if (!IsStyleTabVisible || target == null || target.Kind == StyleTargetKind.ClassDef || _styleDiagramIndex < 0)
            {
                ClearPageStyleTarget();
                return;
            }

            var payload = new Dictionary<string, object> { ["diagramIndex"] = _styleDiagramIndex };
            if (target.Kind == StyleTargetKind.Edge)
            {
                var (from, to) = SplitEdgeId(target.Id);
                if (from == null || to == null || target.EdgeOrdinal is not int ordinal)
                {
                    ClearPageStyleTarget();
                    return;
                }
                payload["kind"] = "edge";
                payload["from"] = from;
                payload["to"] = to;
                payload["occurrence"] = _styleTargets.Count(t => t.Kind == StyleTargetKind.Edge && t.EdgeOrdinal < ordinal
                    && string.Equals(t.Id, target.Id, StringComparison.Ordinal));
            }
            else
            {
                payload["kind"] = target.Kind == StyleTargetKind.Subgraph ? "subgraph" : "node";
                payload["id"] = target.Id;
            }
            CallPageFunction("setStyleTarget", JsonSerializer.Serialize(payload));
        }

        private void ClearPageStyleTarget() => CallPageFunction("setStyleTarget", "null");

        /// <summary>styleTargetSelected from the canvas selection (node / edge / subgraph, or none).</summary>
        private void HandleStyleTargetSelected(WebMessage message)
        {
            var selected = V180WebMessages.ReadStyleTarget(message);
            if (selected == null || !IsV180MessageForActiveTab(selected.DocId)) return;

            StyleTarget? target = null;
            switch (selected.Kind)
            {
                case StyleTargetMessageKind.Node when selected.Id != null:
                    target = new StyleTarget(StyleTargetKind.Node, selected.Id);
                    break;
                case StyleTargetMessageKind.Subgraph when selected.Id != null:
                    target = new StyleTarget(StyleTargetKind.Subgraph, selected.Id);
                    break;
                case StyleTargetMessageKind.Edge when selected.FromId != null && selected.ToId != null:
                {
                    var ordinal = MermaidStyleInspectorService.ResolveLinkOrdinal(GetEditorText(), IsActiveDocumentMarkdown(),
                        selected.DiagramIndex, selected.FromId, selected.ToId, selected.Occurrence);
                    if (ordinal == null)
                    {
                        if (IsStyleTabVisible) SetStyleStatus("That edge isn't in the source any more.");
                        return;
                    }
                    target = new StyleTarget(StyleTargetKind.Edge, selected.FromId + "-->" + selected.ToId, ordinal);
                    break;
                }
            }
            SetStyleTarget(selected.DiagramIndex, target);
        }

        /// <summary>The Diagram Inspector opened on a flowchart node / subgraph: the visible Style tab follows it.</summary>
        private void FollowInspectedElementForStyle(ElementLocation location, int diagramIndex)
        {
            if (!IsStyleTabVisible || location.DiagramType != "flowchart") return;
            var kind = location.Kind == "subgraph" ? StyleTargetKind.Subgraph : location.Kind == "node" ? StyleTargetKind.Node : (StyleTargetKind?)null;
            if (kind == null) return;
            SetStyleTarget(diagramIndex, new StyleTarget(kind.Value, location.Id));
        }

        /// <summary>Inspector "Style…": the Style tab on the inspected element.</summary>
        private void InspectorStyle_Click(object sender, RoutedEventArgs e)
        {
            DiagramInspectorFlyout.Hide();
            if (_inspectorLocation is not { } location) return;
            var kind = location.Kind == "subgraph" ? StyleTargetKind.Subgraph : StyleTargetKind.Node;
            _styleDiagramIndex = _inspectorDiagramIndex;
            _styleTarget = new StyleTarget(kind, location.Id);
            ShowToolDrawer(ToolDrawerTab.Style);
        }

        /// <summary>The flowchart node the Style Inspector targets (for "Icon on selected node"), or null.</summary>
        private (int DiagramIndex, string NodeId)? GetSelectedStyleNode() =>
            _styleTarget is { Kind: StyleTargetKind.Node } target && _styleDiagramIndex >= 0 ? (_styleDiagramIndex, target.Id) : null;

        #endregion

        #region Smart Layout presets

        /// <summary>layoutPresetRequest {docId, diagramIndex, presetId|remove} from the page's layout pill.</summary>
        private void HandleLayoutPresetRequest(WebMessage message)
        {
            var request = V180WebMessages.ReadLayoutPresetRequest(message);
            if (request == null || !IsV180MessageForActiveTab(request.DocId)) return;
            ApplyLayoutPresetCommand(request.DiagramIndex, request.IsRemove ? null : request.PresetId);
        }

        /// <summary>Tools > Smart Layout > preset (the diagram at the caret).</summary>
        private void LayoutPresetMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var presetId = (sender as FrameworkElement)?.Tag as string;
            if (string.IsNullOrEmpty(presetId)) return;
            var index = GetDiagramIndexAtCaret();
            if (index < 0)
            {
                ShowToast("Open a flowchart to apply a layout preset");
                UpdateLayoutPresetChecks();
                return;
            }
            ApplyLayoutPresetCommand(index, presetId);
        }

        /// <summary>Tools > Smart Layout > Remove Layout Settings.</summary>
        private void LayoutPresetResetMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var index = GetDiagramIndexAtCaret();
            if (index < 0) return;
            ApplyLayoutPresetCommand(index, null);
        }

        /// <summary>Applies preset <paramref name="presetId"/> (null = remove the managed keys) as one undoable edit.</summary>
        private void ApplyLayoutPresetCommand(int diagramIndex, string? presetId)
        {
            try
            {
                var text = GetEditorText();
                var isMarkdown = IsActiveDocumentMarkdown();
                var result = presetId == null
                    ? MermaidLayoutPresetService.RemoveLayoutSettings(text, isMarkdown, diagramIndex)
                    : MermaidLayoutPresetService.ApplyPreset(text, isMarkdown, diagramIndex, presetId);
                if (!result.Success)
                {
                    ShowToast(result.ErrorMessage ?? "The layout could not be changed.");
                }
                else if (result.Edit == null)
                {
                    ShowToast(result.Summary);
                }
                else
                {
                    ApplyCanvasEdit(result, undoHint: true);
                    if (presetId != null) StyleInspectorSettings.SaveLastPreset(presetId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Layout preset failed: {ex.Message}", ex);
                ShowToast("The layout could not be changed.");
            }
            UpdateLayoutPresetChecks();
        }

        /// <summary>
        /// <c>window.setLayoutPresetState({presets:[…], active:{"0":"balanced"}})</c> for the page's pill
        /// (flowchart diagrams only), and the Tools > Smart Layout checks for the diagram at the caret.
        /// </summary>
        private void PushLayoutPresetState()
        {
            try
            {
                var text = GetEditorText();
                var isMarkdown = IsActiveDocumentMarkdown();
                var active = new Dictionary<string, string?>();
                foreach (var block in MermaidElementLocator.EnumerateBlocks(text, isMarkdown).Where(b => b.Type == "flowchart"))
                {
                    active[block.Index.ToString(CultureInfo.InvariantCulture)] = MermaidLayoutPresetService.DetectPreset(text, isMarkdown, block.Index);
                }
                var presets = MermaidLayoutPresetService.GetPresets().Select(p => new Dictionary<string, object>
                {
                    ["id"] = p.Id,
                    ["name"] = p.DisplayName,
                    ["available"] = p.IsAvailable,
                    ["note"] = p.RequiresElk ? MermaidLayoutPresetService.ElkPreviewNote : p.Description
                }).ToList();
                CallPageFunction("setLayoutPresetState", JsonSerializer.Serialize(new Dictionary<string, object> { ["presets"] = presets, ["active"] = active }));
                UpdateLayoutPresetChecks();
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Layout preset state not pushed: {ex.Message}");
            }
        }

        private void UpdateLayoutPresetChecks()
        {
            try
            {
                var index = GetDiagramIndexAtCaret();
                var activeId = index >= 0 ? MermaidLayoutPresetService.DetectPreset(GetEditorText(), IsActiveDocumentMarkdown(), index) : null;
                var items = new[]
                {
                    LayoutPreset_compact, LayoutPreset_balanced, LayoutPreset_spacious, LayoutPreset_swimlane,
                    LayoutPreset_elk_hierarchical, LayoutPreset_dagre_tb, LayoutPreset_dagre_lr
                };
                foreach (var item in items)
                {
                    var id = item.Tag as string;
                    item.IsChecked = activeId != null && string.Equals(id, activeId, StringComparison.Ordinal);
                    var preset = MermaidLayoutPresetService.Find(id);
                    if (preset != null)
                    {
                        item.IsEnabled = preset.IsAvailable;
                        if (preset.RequiresElk) ToolTipService.SetToolTip(item, MermaidLayoutPresetService.ElkPreviewNote);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Layout preset checks not updated: {ex.Message}");
            }
        }

        #endregion
    }
}
