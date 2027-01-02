// MainWindow.ThemeStudio.cs
// Partial class for MainWindow containing diagram theme presets (v1.5): View > Theme preset radio
// items, the Theme Studio dialog (preset list, name / mode / variant / font / palette / hand-drawn
// look, live preview, Duplicate / Save / Delete / Reset), and ApplyDiagramThemePreset, which pushes
// the preset to the preview, the lightbox (it clones the preview SVG), Split Compare and every
// exporter (CurrentExportThemeConfig). Presets live in ThemePresetService (built-ins in code, custom
// ones in Data\themes.json); the Mermaid configuration comes from MermaidThemeConfigBuilder.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Windows.UI.ViewManagement;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Diagram theme presets

        private static readonly TimeSpan ThemePreviewDelay = TimeSpan.FromMilliseconds(250);

        /// <summary>Above this many diagram elements the hand-drawn look gets a "may be slow" note.</summary>
        private const int HandDrawnSlowElementCount = 150;

        /// <summary>Fonts offered by the Theme Studio font box (free text is allowed too).</summary>
        private static readonly string[] ThemeStudioFonts =
        {
            "Georgia, 'Times New Roman', serif",
            "'Segoe Print', 'Comic Sans MS', cursive",
            "'Cascadia Code', Consolas, monospace",
            "'Segoe UI', sans-serif",
            "Segoe UI Variable",
            "Cascadia Code",
            "Consolas",
            "Arial",
            "Georgia",
            "Trebuchet MS"
        };

        private ThemePresetService? _themePresetService;
        private ThemePreset _activeThemePreset = ThemePresetService.DefaultPreset;

        private ThemePresetService ThemePresets => _themePresetService ??= ResolveAppService<ThemePresetService>() ?? new ThemePresetService();

        /// <summary>The preset configuration for the preview / compare (variant follows the app theme for Paired presets).</summary>
        private MermaidThemeConfig CurrentPreviewThemeConfig =>
            MermaidThemeConfigBuilder.ForPreview(_activeThemePreset, PreviewTheme == ThemeMode.Dark);

        /// <summary>
        /// The configuration every exporter uses (PNG / SVG / PDF / HTML / deck / copy / batch): the
        /// export variant of the active preset (light, except for Dark-mode presets). Its
        /// <see cref="MermaidThemeConfig.Background"/> is the PNG / SVG background.
        /// </summary>
        private MermaidThemeConfig CurrentExportThemeConfig => MermaidThemeConfigBuilder.ForExport(_activeThemePreset);

        /// <summary>Theme name ('light' | 'dark') Mermaid uses for exports with the active preset.</summary>
        private string CurrentExportThemeName => CurrentExportThemeConfig.IsDark ? "dark" : "light";

        private void InitializeThemeStudio()
        {
            try
            {
                _activeThemePreset = ThemePresets.GetActivePreset();
                ThemePresets.PresetsChanged += ThemePresets_PresetsChanged;
                _logger.LogInformation($"Diagram theme preset: {_activeThemePreset.Id}");
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Theme presets unavailable, using the default: {ex.Message}");
                _activeThemePreset = ThemePresetService.DefaultPreset;
            }
            RefreshDiagramThemePresetMenu();
        }

        private void CleanupThemeStudio()
        {
            if (_themePresetService != null)
            {
                _themePresetService.PresetsChanged -= ThemePresets_PresetsChanged;
            }
            _themePreviewTimer?.Stop();
        }

        private void ThemePresets_PresetsChanged(object? sender, EventArgs e) =>
            DispatcherQueue.TryEnqueue(RefreshDiagramThemePresetMenu);

        /// <summary>
        /// The JS literal for <c>setDiagramThemePreset</c>: null for the built-in default preset (the
        /// page then renders exactly as v1.4), else the configuration JSON (safe to splice in).
        /// </summary>
        private static string ToPresetScriptArgument(MermaidThemeConfig config) =>
            config.IsDefaultTheme ? "null" : config.ToJson();

        /// <summary>Pushes the preset for the current app theme (and the accent tokens) to a renderer page.</summary>
        private async Task PushDiagramThemePresetAsync(WebView2? browser, MermaidThemeConfig config)
        {
            if (browser?.CoreWebView2 == null) return;
            try
            {
                await browser.ExecuteScriptAsync(
                    $"window.setDiagramThemePreset && window.setDiagramThemePreset({ToPresetScriptArgument(config)})");
                await browser.ExecuteScriptAsync(
                    $"window.setHostTokens && window.setHostTokens({JsonSerializer.Serialize(new Dictionary<string, string> { ["accent"] = GetAccentHex() })})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Diagram theme preset not applied to a renderer page: {ex.Message}");
            }
        }

        /// <summary>The Windows accent colour as #RRGGBB (for --mdd-accent), with a neutral blue fallback.</summary>
        private string GetAccentHex()
        {
            try
            {
                var settings = _uiSettings ?? new UISettings();
                var accent = settings.GetColorValue(UIColorType.Accent);
                return new ThemeColor(accent.R, accent.G, accent.B).Hex;
            }
            catch
            {
                return SlideDeckHtmlBuilder.DefaultAccent;
            }
        }

        /// <summary>View > Theme preset item: applies the preset at once.</summary>
        private void DiagramThemePresetMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string id && ThemePresets.Find(id) is { } preset)
            {
                ApplyDiagramThemePreset(preset);
            }
        }

        /// <summary>
        /// Makes <paramref name="preset"/> the active diagram theme: saved as Appearance.ThemePreset,
        /// pushed to the preview (re-rendered), Split Compare and every export from now on.
        /// </summary>
        private void ApplyDiagramThemePreset(ThemePreset preset)
        {
            if (preset == null) return;
            var changed = !Equals(preset, _activeThemePreset);
            _activeThemePreset = preset;
            ThemePresets.SaveActiveId(preset.Id);
            RefreshDiagramThemePresetMenu();
            if (!changed) return;

            _logger.LogInformation($"Applied diagram theme preset {preset.Id}");
            _ = RerenderPreviewForThemeAsync();
            ScheduleCompareRender(immediate: true);

            var note = $"Diagram theme: {preset.Name}";
            if (preset.Look == DiagramLook.HandDrawn && CountDiagramElements(CodeEditor.Text) > HandDrawnSlowElementCount)
            {
                note += " · Hand-drawn look may be slow on large diagrams";
            }
            ShowStatusNote(note);
        }

        private int CountDiagramElements(string? text)
        {
            try
            {
                return MermaidElementLocator.EnumerateElements(text, IsMarkdownContent(_currentContentType)).Count;
            }
            catch
            {
                return 0;
            }
        }

        private static bool IsMarkdownContent(ContentType type) =>
            type == ContentType.Markdown || type == ContentType.MarkdownWithMermaid;

        /// <summary>
        /// Rebuilds the preset radio items of View > Theme (between DiagramThemePresetSeparator and
        /// ThemeStudioSeparator) and checks the active one.
        /// </summary>
        private void RefreshDiagramThemePresetMenu()
        {
            try
            {
                var items = ThemeMenuSubItem.Items;
                var start = items.IndexOf(DiagramThemePresetSeparator);
                var end = items.IndexOf(ThemeStudioSeparator);
                if (start < 0 || end < start) return;

                for (var i = end - 1; i > start; i--)
                {
                    if (items[i] is MenuFlyoutItemBase old)
                    {
                        if (old is RadioMenuFlyoutItem radio) radio.Click -= DiagramThemePresetMenuItem_Click;
                        items.RemoveAt(i);
                    }
                }

                var insertAt = start + 1;
                foreach (var preset in ThemePresets.GetAll())
                {
                    var item = new RadioMenuFlyoutItem
                    {
                        Text = preset.Name,
                        GroupName = "DiagramThemePreset",
                        Tag = preset.Id,
                        IsChecked = preset.Id == _activeThemePreset.Id
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, $"Diagram theme {preset.Name}");
                    item.Click += DiagramThemePresetMenuItem_Click;
                    items.Insert(insertAt++, item);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Theme preset menu not refreshed: {ex.Message}");
            }
        }

        #endregion

        #region Theme Studio dialog

        /// <summary>The preset selected in the list (saved version).</summary>
        private string _themeStudioSelectedId = ThemePresetService.DefaultPresetId;

        /// <summary>The edited copy of the selected preset (equal to it while there are no edits).</summary>
        private ThemePreset? _themeStudioDraft;
        private bool _themeStudioDirty;
        private bool _themeStudioEditingDark;
        private string? _themeStudioSwatchSlot;
        private bool _isPopulatingThemeStudio;
        private bool _isSettingThemeColor;
        private bool _themeStudioCorruptNoticeShown;
        private bool _themeStudioHighContrastNoticeShown;
        private DispatcherTimer? _themePreviewTimer;

        private bool _isThemePreviewReady;
        private bool _themePreviewInitStarted;
        private long _themePreviewRenderId;

        private async void ThemeStudio_Click(object sender, RoutedEventArgs e)
        {
            if (IsContentDialogOpen()) return;

            try
            {
                ThemePresets.Reload();
                _themeStudioSelectedId = _activeThemePreset.Id;
                _themeStudioDraft = ThemePresets.Find(_themeStudioSelectedId) ?? ThemePresetService.DefaultPreset;
                _themeStudioDirty = false;
                _themeStudioEditingDark = _isDarkTheme;

                ThemeStatusInfoBar.IsOpen = false;
                ThemeResetConfirmInfoBar.IsOpen = false;
                ShowThemeStudioNotices();

                PopulateThemeStudioStaticLists();
                PopulateThemePresetList();
                LoadThemeStudioEditor();

                _themePreviewTimer ??= CreateThemePreviewTimer();
                _ = EnsureThemeStudioPreviewAsync();

                await PrepareDialog(ThemeStudioDialog).ShowAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Theme Studio failed: {ex.Message}", ex);
            }
            finally
            {
                _themePreviewTimer?.Stop();
            }
        }

        private DispatcherTimer CreateThemePreviewTimer()
        {
            var timer = new DispatcherTimer { Interval = ThemePreviewDelay };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                _ = RenderThemeStudioPreviewAsync();
            };
            return timer;
        }

        private void ShowThemeStudioNotices()
        {
            if (ThemePresets.LastLoadWasCorrupt && !_themeStudioCorruptNoticeShown)
            {
                _themeStudioCorruptNoticeShown = true;
                ShowThemeStatus(InfoBarSeverity.Warning, "themes.json could not be read",
                    "It was renamed to themes.json.corrupt; the built-in presets are available.");
            }

            ThemeHighContrastInfoBar.IsOpen = false;
            try
            {
                if (!_themeStudioHighContrastNoticeShown && new AccessibilitySettings().HighContrast)
                {
                    _themeStudioHighContrastNoticeShown = true;
                    ThemeHighContrastInfoBar.IsOpen = true;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"High contrast state unavailable: {ex.Message}");
            }
        }

        private void ShowThemeStatus(InfoBarSeverity severity, string title, string message)
        {
            ThemeStatusInfoBar.Severity = severity;
            ThemeStatusInfoBar.Title = title;
            ThemeStatusInfoBar.Message = message;
            ThemeStatusInfoBar.IsOpen = true;
        }

        private void PopulateThemeStudioStaticLists()
        {
            _isPopulatingThemeStudio = true;
            try
            {
                if (ThemeFontFamilyComboBox.Items.Count == 0)
                {
                    foreach (var font in ThemeStudioFonts) ThemeFontFamilyComboBox.Items.Add(font);
                }
                if (ThemeSampleComboBox.Items.Count == 0)
                {
                    foreach (var sample in ThemePresetService.SampleDiagrams) ThemeSampleComboBox.Items.Add(sample.Key);
                    ThemeSampleComboBox.SelectedIndex = 0;
                }
            }
            finally
            {
                _isPopulatingThemeStudio = false;
            }
        }

        private ThemePreset SelectedThemePreset => ThemePresets.Find(_themeStudioSelectedId) ?? ThemePresetService.DefaultPreset;

        private ThemePreset ThemeStudioDraft => _themeStudioDraft ?? SelectedThemePreset;

        /// <summary>Built-in and custom groups; the edited preset shows "•" after its name.</summary>
        private void PopulateThemePresetList()
        {
            _isPopulatingThemeStudio = true;
            try
            {
                var items = ThemePresets.GetAll()
                    .Select(p => new ThemePresetItem(
                        _themeStudioDirty && p.Id == _themeStudioSelectedId ? ThemeStudioDraft : p,
                        isActive: p.Id == _activeThemePreset.Id,
                        hasUnsavedChanges: _themeStudioDirty && p.Id == _themeStudioSelectedId,
                        appIsDark: _isDarkTheme))
                    .ToList();
                var source = new CollectionViewSource { IsSourceGrouped = true, Source = ThemePresetGroup.Build(items) };
                ThemePresetListView.ItemsSource = source.View;
                ThemePresetListView.SelectedItem = items.FirstOrDefault(i => i.Id == _themeStudioSelectedId);

                var atLimit = ThemePresets.IsAtLimit;
                ThemeDuplicateButton.IsEnabled = !atLimit;
                ToolTipService.SetToolTip(ThemeDuplicateButton, atLimit ? "Preset limit reached" : "Duplicate the selected preset");
            }
            finally
            {
                _isPopulatingThemeStudio = false;
            }
        }

        private void ThemePresetListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingThemeStudio) return;
            if (ThemePresetListView.SelectedItem is not ThemePresetItem item || item.Id == _themeStudioSelectedId) return;

            // Selecting another preset drops unsaved edits (they were never saved anywhere)
            SelectThemeStudioPreset(item.Id);
        }

        private void SelectThemeStudioPreset(string id)
        {
            _themeStudioSelectedId = id;
            _themeStudioDraft = SelectedThemePreset;
            _themeStudioDirty = false;
            ThemeStatusInfoBar.IsOpen = false;
            ThemeResetConfirmInfoBar.IsOpen = false;
            PopulateThemePresetList();
            LoadThemeStudioEditor();
        }

        /// <summary>Fills the editor controls from the draft.</summary>
        private void LoadThemeStudioEditor()
        {
            var draft = ThemeStudioDraft;
            _isPopulatingThemeStudio = true;
            try
            {
                ThemeNameTextBox.Text = draft.Name;
                ThemeNameTextBox.IsReadOnly = draft.IsBuiltIn;
                ThemeValidationText.Visibility = Visibility.Collapsed;

                ThemeModeRadioButtons.SelectedIndex = draft.Mode switch
                {
                    ThemePresetMode.Light => 1,
                    ThemePresetMode.Dark => 2,
                    _ => 0
                };
                UpdateThemeVariantControls();

                ThemeFontFamilyComboBox.Text = draft.FontFamily ?? string.Empty;
                ThemeHandDrawnToggle.IsOn = draft.Look == DiagramLook.HandDrawn;

                ThemeDeleteButton.IsEnabled = !draft.IsBuiltIn;
                ThemeSaveButton.Content = draft.IsBuiltIn ? "Save as Custom Preset" : "Save Changes";
                var saveBlocked = draft.IsBuiltIn && ThemePresets.IsAtLimit;
                ThemeSaveButton.IsEnabled = !saveBlocked;
                ToolTipService.SetToolTip(ThemeSaveButton, saveBlocked ? "Preset limit reached" : null);
            }
            finally
            {
                _isPopulatingThemeStudio = false;
            }
            UpdateThemeSwatches();
            ScheduleThemeStudioPreview();
        }

        /// <summary>The variant segment is only shown for Paired presets; it picks the palette being edited and previewed.</summary>
        private void UpdateThemeVariantControls()
        {
            var draft = ThemeStudioDraft;
            ThemeVariantPanel.Visibility = draft.Mode == ThemePresetMode.Paired ? Visibility.Visible : Visibility.Collapsed;
            if (draft.Mode == ThemePresetMode.Light) _themeStudioEditingDark = false;
            else if (draft.Mode == ThemePresetMode.Dark) _themeStudioEditingDark = true;
            ThemeVariantLightToggle.IsChecked = !_themeStudioEditingDark;
            ThemeVariantDarkToggle.IsChecked = _themeStudioEditingDark;
        }

        private ThemePalette EditedPalette => _themeStudioEditingDark ? ThemeStudioDraft.Dark : ThemeStudioDraft.Light;

        /// <summary>Swatch buttons and the preview strip from the edited palette (validated preset data).</summary>
        private void UpdateThemeSwatches()
        {
            var palette = EditedPalette;
            var colors = palette.ToArray();
            var fills = new[] { ThemePrimarySwatchFill, ThemeSecondarySwatchFill, ThemeTertiarySwatchFill, ThemeLineSwatchFill, ThemeBackgroundSwatchFill };
            var buttons = new[] { ThemePrimarySwatch, ThemeSecondarySwatch, ThemeTertiarySwatch, ThemeLineSwatch, ThemeBackgroundSwatch };
            var labels = new[] { "Primary", "Secondary", "Tertiary", "Line", "Background" };

            ThemePreviewSwatchStrip.Children.Clear();
            for (var i = 0; i < colors.Length; i++)
            {
                var hex = colors[i].Hex;
                fills[i].Background = HexToBrushConverter.ToBrush(hex);
                ToolTipService.SetToolTip(buttons[i], $"{labels[i]} {hex}");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(buttons[i], $"{labels[i]} colour {hex}");

                var swatch = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(3),
                    BorderThickness = new Thickness(1),
                    BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
                    Background = HexToBrushConverter.ToBrush(hex)
                };
                ToolTipService.SetToolTip(swatch, $"{labels[i]} {hex}");
                ThemePreviewSwatchStrip.Children.Add(swatch);
            }
        }

        /// <summary>
        /// Applies an edit to the draft. Editing a built-in forks a draft that must be saved as a
        /// custom preset to keep it.
        /// </summary>
        private void UpdateThemeStudioDraft(Func<ThemePreset, ThemePreset> edit)
        {
            if (_isPopulatingThemeStudio) return;
            var updated = edit(ThemeStudioDraft);
            if (Equals(updated, ThemeStudioDraft)) return;

            _themeStudioDraft = updated;
            if (!_themeStudioDirty)
            {
                _themeStudioDirty = true;
                PopulateThemePresetList();
            }
            if (updated.IsBuiltIn)
            {
                ShowThemeStatus(InfoBarSeverity.Informational, string.Empty, "Unsaved changes. Save as a custom preset to keep them.");
            }
            UpdateThemeSwatches();
            ScheduleThemeStudioPreview();
        }

        private void ThemeNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingThemeStudio || ThemeStudioDraft.IsBuiltIn) return;
            var name = ThemeNameTextBox.Text?.Trim() ?? string.Empty;
            var error = ThemePresets.ValidateName(name, excludingId: ThemeStudioDraft.Id);
            ThemeValidationText.Text = error ?? string.Empty;
            ThemeValidationText.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            if (error == null)
            {
                UpdateThemeStudioDraft(p => p with { Name = name });
            }
        }

        private void ThemeModeRadioButtons_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isPopulatingThemeStudio) return;
            var mode = ThemeModeRadioButtons.SelectedIndex switch
            {
                1 => ThemePresetMode.Light,
                2 => ThemePresetMode.Dark,
                _ => ThemePresetMode.Paired
            };
            UpdateThemeStudioDraft(p => p with { Mode = mode });
            UpdateThemeVariantControls();
            UpdateThemeSwatches();
        }

        private void ThemeVariantToggle_Click(object sender, RoutedEventArgs e)
        {
            _themeStudioEditingDark = sender == ThemeVariantDarkToggle;
            UpdateThemeVariantControls();
            UpdateThemeSwatches();
            ScheduleThemeStudioPreview();
        }

        private void ThemeFontFamilyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (ThemeFontFamilyComboBox.SelectedItem is string font) SetThemeStudioFont(font);
        }

        private void ThemeFontFamilyComboBox_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args) =>
            SetThemeStudioFont(args.Text);

        private void SetThemeStudioFont(string? font)
        {
            var sanitized = ThemePresetService.SanitizeFontFamily(font);
            UpdateThemeStudioDraft(p => p with { FontFamily = sanitized });
        }

        private void ThemeHandDrawnToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            UpdateThemeStudioDraft(p => p with { Look = ThemeHandDrawnToggle.IsOn ? DiagramLook.HandDrawn : DiagramLook.Classic });
        }

        /// <summary>A palette swatch: opens the shared colour flyout for that slot.</summary>
        private void ThemeSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not string slot) return;
            _themeStudioSwatchSlot = slot;

            var index = Array.IndexOf(ThemePalette.SlotNames, slot);
            var color = index >= 0 ? EditedPalette.ToArray()[index] : ThemeColor.White;
            _isSettingThemeColor = true;
            try
            {
                ThemeColorPicker.Color = Windows.UI.Color.FromArgb(255, color.R, color.G, color.B);
                ThemeHexTextBox.Text = color.Hex;
            }
            finally
            {
                _isSettingThemeColor = false;
            }
            ThemeColorFlyout.ShowAt(button);
        }

        private void ThemeColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
        {
            if (!_isWindowInitialized) return;
            if (_isSettingThemeColor) return;
            var color = new ThemeColor(args.NewColor.R, args.NewColor.G, args.NewColor.B);
            _isSettingThemeColor = true;
            try
            {
                ThemeHexTextBox.Text = color.Hex;
            }
            finally
            {
                _isSettingThemeColor = false;
            }
            SetThemeStudioColor(color);
        }

        private void ThemeHexTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (_isSettingThemeColor) return;
            if (!ThemeColor.TryParse(ThemeHexTextBox.Text?.Trim(), out var color)) return;
            _isSettingThemeColor = true;
            try
            {
                ThemeColorPicker.Color = Windows.UI.Color.FromArgb(255, color.R, color.G, color.B);
            }
            finally
            {
                _isSettingThemeColor = false;
            }
            SetThemeStudioColor(color);
        }

        private void SetThemeStudioColor(ThemeColor color)
        {
            var slot = _themeStudioSwatchSlot;
            if (slot == null) return;

            var editDark = _themeStudioEditingDark;
            UpdateThemeStudioDraft(p =>
            {
                // Single-mode presets edit (and use) their only palette
                if (p.Mode == ThemePresetMode.Light) return p with { Light = p.Light.With(slot, color) };
                if (p.Mode == ThemePresetMode.Dark) return p with { Dark = p.Dark.With(slot, color) };
                return editDark ? p with { Dark = p.Dark.With(slot, color) } : p with { Light = p.Light.With(slot, color) };
            });
        }

        private void ThemeColorFlyout_Closed(object sender, object e) => _themeStudioSwatchSlot = null;

        private void ThemeDuplicate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var copy = ThemePresets.Duplicate(_themeStudioSelectedId);
                if (copy == null)
                {
                    ShowThemeStatus(InfoBarSeverity.Warning, "Preset limit reached", $"Up to {ThemePresetService.MaxCustomPresets} custom presets can be saved.");
                    return;
                }

                // Unsaved edits travel with the copy
                if (_themeStudioDirty)
                {
                    var draft = ThemeStudioDraft;
                    var result = ThemePresets.SaveCustom(copy with
                    {
                        Mode = draft.Mode,
                        Look = draft.Look,
                        FontFamily = draft.FontFamily,
                        Light = draft.Light,
                        Dark = draft.Dark
                    });
                    copy = result.Preset ?? copy;
                }

                SelectThemeStudioPreset(copy.Id);
                ReportThemeSaveProblem();
                DispatcherQueue.TryEnqueue(() =>
                {
                    ThemeNameTextBox.Focus(FocusState.Programmatic);
                    ThemeNameTextBox.SelectAll();
                });
            }
            catch (Exception ex)
            {
                _logger.LogError($"Duplicate preset failed: {ex.Message}", ex);
            }
        }

        private void ReportThemeSaveProblem()
        {
            if (!ThemePresets.LastSaveSucceeded)
            {
                ShowThemeStatus(InfoBarSeverity.Error, "themes.json could not be written",
                    "The preset is kept for this session; the previous file was not changed.");
            }
        }

        /// <summary>Delete: the confirmation flyout opens on the button; the text names the preset.</summary>
        private void ThemeDeleteConfirmFlyout_Opening(object sender, object e)
        {
            ThemeDeleteConfirmText.Text = $"Delete “{ThemeStudioDraft.Name}”?";
        }

        private void ThemeDeleteConfirm_Click(object sender, RoutedEventArgs e)
        {
            ThemeDeleteConfirmFlyout.Hide();
            var id = _themeStudioSelectedId;
            if (SelectedThemePreset.IsBuiltIn) return;

            if (ThemePresets.Delete(id))
            {
                _logger.LogInformation($"Deleted theme preset {id}");
                ReportThemeSaveProblem();
                SelectThemeStudioPreset(ThemePresetService.DefaultPresetId);
            }
        }

        private void ThemeSave_Click(object sender, RoutedEventArgs e)
        {
            var draft = ThemeStudioDraft;
            if (draft.IsBuiltIn)
            {
                // Built-ins (or drafts forked from them) are saved as a new custom preset
                ThemeSaveNameTextBox.Text = $"{draft.Name} (custom)";
                ThemeSaveNameErrorText.Visibility = Visibility.Collapsed;
                FlyoutBase.ShowAttachedFlyout(ThemeSaveButton);
                DispatcherQueue.TryEnqueue(() =>
                {
                    ThemeSaveNameTextBox.Focus(FocusState.Programmatic);
                    ThemeSaveNameTextBox.SelectAll();
                });
                return;
            }

            SaveThemeStudioDraftInPlace();
        }

        /// <summary>Saves the edited custom preset; false (with the reason shown) if it could not be saved.</summary>
        private bool SaveThemeStudioDraftInPlace()
        {
            var result = ThemePresets.SaveCustom(ThemeStudioDraft);
            if (!result.Success)
            {
                ThemeValidationText.Text = result.Error ?? "The preset could not be saved.";
                ThemeValidationText.Visibility = Visibility.Visible;
                return false;
            }

            _themeStudioDraft = result.Preset;
            _themeStudioDirty = false;
            ThemeStatusInfoBar.IsOpen = false;
            ReportThemeSaveProblem();
            PopulateThemePresetList();
            return true;
        }

        private void ThemeSaveNameTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                ThemeSaveNameConfirm_Click(sender, new RoutedEventArgs());
            }
        }

        private void ThemeSaveNameConfirm_Click(object sender, RoutedEventArgs e)
        {
            var name = ThemeSaveNameTextBox.Text?.Trim() ?? string.Empty;
            var error = ThemePresets.ValidateName(name);
            if (error != null)
            {
                ThemeSaveNameErrorText.Text = error;
                ThemeSaveNameErrorText.Visibility = Visibility.Visible;
                return;
            }

            var source = ThemeStudioDraft;
            var result = ThemePresets.SaveCustom(source with
            {
                Id = string.Empty,
                Name = name,
                IsBuiltIn = false,
                BasedOn = source.IsBuiltIn ? source.Id : source.BasedOn
            });
            if (!result.Success || result.Preset == null)
            {
                ThemeSaveNameErrorText.Text = result.Error ?? "The preset could not be saved.";
                ThemeSaveNameErrorText.Visibility = Visibility.Visible;
                return;
            }

            ThemeSaveNameFlyout.Hide();
            SelectThemeStudioPreset(result.Preset.Id);
            ReportThemeSaveProblem();
        }

        private void ThemeReset_Click(object sender, RoutedEventArgs e)
        {
            if (_themeStudioDirty)
            {
                // Confirm only when there is something to lose
                ThemeResetConfirmInfoBar.IsOpen = true;
                return;
            }
            SelectThemeStudioPreset(ThemePresetService.DefaultPresetId);
        }

        private void ThemeResetConfirm_Click(object sender, RoutedEventArgs e)
        {
            ThemeResetConfirmInfoBar.IsOpen = false;
            SelectThemeStudioPreset(ThemePresetService.DefaultPresetId);
        }

        /// <summary>
        /// Apply: pending edits of a custom preset are saved first (the dialog stays open if that
        /// fails), then the selected preset becomes the active diagram theme everywhere. Edits of a
        /// built-in that were not saved as a custom preset are discarded, as with Cancel.
        /// </summary>
        private void ThemeStudioDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            try
            {
                if (_themeStudioDirty && !ThemeStudioDraft.IsBuiltIn && !SaveThemeStudioDraftInPlace())
                {
                    args.Cancel = true;
                    return;
                }

                _themeStudioDirty = false;
                ApplyDiagramThemePreset(ThemePresets.Find(_themeStudioSelectedId) ?? ThemePresetService.DefaultPreset);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Applying the theme preset failed: {ex.Message}", ex);
            }
        }

        private void ThemeStudioDialog_CloseButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            // Cancel discards drafts; saved custom presets stay saved. The active preset may have been deleted.
            _themeStudioDraft = null;
            _themeStudioDirty = false;
            if (ThemePresets.Find(_activeThemePreset.Id) == null)
            {
                ApplyDiagramThemePreset(ThemePresetService.DefaultPreset);
            }
            RefreshDiagramThemePresetMenu();
        }

        private void ThemeSampleComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isWindowInitialized) return;
            if (!_isPopulatingThemeStudio) ScheduleThemeStudioPreview();
        }

        private void ScheduleThemeStudioPreview()
        {
            if (_themePreviewTimer == null) return;
            _themePreviewTimer.Stop();
            _themePreviewTimer.Start();
        }

        /// <summary>Realises and initialises the preview WebView2 on first open; falls back to the swatch strip.</summary>
        private async Task EnsureThemeStudioPreviewAsync()
        {
            if (_themePreviewInitStarted)
            {
                ScheduleThemeStudioPreview();
                return;
            }
            _themePreviewInitStarted = true;

            try
            {
                if (ThemeStudioDialog.FindName("ThemeStudioPreviewBrowser") is not WebView2 browser)
                {
                    throw new InvalidOperationException("The preview control could not be created.");
                }

                await InitializeSecondaryRendererAsync(browser, ThemeStudioPreview_WebMessageReceived);
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"Theme Studio live preview unavailable: {ex.Message}");
                ThemePreviewUnavailableText.Visibility = Visibility.Visible;
            }
        }

        private void ThemeStudioPreview_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!TryParseSecondaryMessage(e, out var message)) return;
            switch (message.Type)
            {
                case WebMessageTypes.Ready:
                    _isThemePreviewReady = true;
                    ScheduleThemeStudioPreview();
                    break;
                case WebMessageTypes.RenderError:
                    _logger.LogDebug($"Theme Studio preview render error: {LogSanitizer.Sanitize(message.GetString("error"), 200)}");
                    break;
                // diagramElementClick, scrollToLine, jumpToLine, keys: ignored (preview only)
            }
        }

        /// <summary>Renders the chosen sample with the draft, in the variant being edited.</summary>
        private async Task RenderThemeStudioPreviewAsync()
        {
            if (!_isThemePreviewReady || ThemeStudioPreviewBrowser?.CoreWebView2 == null) return;

            try
            {
                var draft = ThemeStudioDraft;
                var dark = draft.Mode switch
                {
                    ThemePresetMode.Light => false,
                    ThemePresetMode.Dark => true,
                    _ => _themeStudioEditingDark
                };
                var config = MermaidThemeConfigBuilder.ForPreview(draft, dark);
                if (ThemeColor.TryParse(config.Background, out var background))
                {
                    ThemeStudioPreviewBrowser.DefaultBackgroundColor = Windows.UI.Color.FromArgb(255, background.R, background.G, background.B);
                }

                var sampleName = ThemeSampleComboBox.SelectedItem as string;
                var sample = ThemePresetService.SampleDiagrams.FirstOrDefault(s => s.Key == sampleName).Value
                    ?? ThemePresetService.SampleDiagrams[0].Value;
                var theme = dark ? "dark" : "light";
                var renderId = ++_themePreviewRenderId;

                var core = ThemeStudioPreviewBrowser.CoreWebView2;
                await core.ExecuteScriptAsync($"window.setAppTheme && window.setAppTheme('{theme}')");
                await core.ExecuteScriptAsync($"window.setClickToInspect && window.setClickToInspect(false)");
                // The draft always goes through the preset path so the preview background is the preset's
                await core.ExecuteScriptAsync($"window.setDiagramThemePreset && window.setDiagramThemePreset({config.ToJson()})");
                await core.ExecuteScriptAsync(
                    $"window.renderMermaid && window.renderMermaid({JsonSerializer.Serialize(sample)}, '{theme}', {{\"renderId\":{renderId},\"docId\":null,\"scroll\":null,\"lineMap\":[]}})");
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Theme Studio preview not rendered: {ex.Message}");
            }
        }

        #endregion

        #region Secondary renderer pages (Split Compare, Theme Studio preview, Modern Diagram Studio preview)

        /// <summary>
        /// Starts another UnifiedRenderer.html page in <paramref name="browser"/>, sharing the
        /// preview's WebView2 environment (browser process) and virtual host mappings.
        /// </summary>
        private async Task InitializeSecondaryRendererAsync(WebView2 browser, Windows.Foundation.TypedEventHandler<CoreWebView2, CoreWebView2WebMessageReceivedEventArgs> onMessage)
        {
            var environment = PreviewBrowser?.CoreWebView2?.Environment ?? await WebView2EnvironmentFactory.CreateAsync();
            await browser.EnsureCoreWebView2Async(environment);

            var core = browser.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.IsZoomControlEnabled = false;

            MapVirtualHost(core, AssetsVirtualHost, MermaidDiagramApp.Services.AppEnvironment.AssetsPath);
            var location = _mermaidLocation ?? await Task.Run(() => _mermaidUpdateService.ResolveMermaidScript());
            ConfigureMermaidDataHost(core, location);

            core.WebMessageReceived += onMessage;

            // v1.7 (C7): secondary previews never navigate away from the renderer page or open popups (cancel only)
            core.NavigationStarting += SecondaryRenderer_NavigationStarting;
            core.NewWindowRequested += SecondaryRenderer_NewWindowRequested;
            core.Navigate(new Uri($"https://{AssetsVirtualHost}/UnifiedRenderer.html"
                + MermaidVersionResolver.BuildRendererQuery(location)).ToString());
        }

        private bool TryParseSecondaryMessage(CoreWebView2WebMessageReceivedEventArgs e, out WebMessage message)
        {
            message = null!;
            try
            {
                if (WebMessageParser.TryParse(e.WebMessageAsJson, out var parsed) && parsed != null)
                {
                    message = parsed;
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Unreadable secondary renderer message: {ex.Message}");
            }
            return false;
        }

        #endregion
    }
}
