using System;
using Windows.Storage;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Service for persisting and retrieving Markdown style settings.
/// </summary>
public class MarkdownStyleSettingsService
{
    private const string FontSizeKey = "MarkdownFontSize";
    private const string FontFamilyKey = "MarkdownFontFamily";
    private const string LineHeightKey = "MarkdownLineHeight";
    private const string MaxContentWidthKey = "MarkdownMaxContentWidth";
    private const string CodeFontFamilyKey = "MarkdownCodeFontFamily";
    private const string CodeFontSizeKey = "MarkdownCodeFontSize";

    private readonly ApplicationDataContainer? _localSettings;
    private readonly PortableKeyValueStore? _portableStore;
    private MarkdownStyleSettings? _cachedSettings;

    public MarkdownStyleSettingsService()
    {
        if (AppEnvironment.IsPackaged)
        {
            _localSettings = ApplicationData.Current.LocalSettings;
        }
        else
        {
            _portableStore = PortableKeyValueStore.Instance;
        }
    }

    private bool TryGetSetting(string key, out object? value)
    {
        if (_localSettings != null)
        {
            return _localSettings.Values.TryGetValue(key, out value);
        }

        return _portableStore!.TryGetValue(key, out value);
    }

    private void SetSetting(string key, object value)
    {
        if (_localSettings != null)
        {
            _localSettings.Values[key] = value;
        }
        else
        {
            _portableStore!.Set(key, value);
        }
    }

    /// <summary>
    /// Loads settings from local storage or returns defaults.
    /// </summary>
    public MarkdownStyleSettings LoadSettings()
    {
        if (_cachedSettings != null)
        {
            return _cachedSettings;
        }

        var settings = new MarkdownStyleSettings();

        try
        {
            if (TryGetSetting(FontSizeKey, out var fontSize) && fontSize != null)
            {
                settings.FontSize = Convert.ToInt32(fontSize);
            }

            if (TryGetSetting(FontFamilyKey, out var fontFamily) && fontFamily != null)
            {
                settings.FontFamily = fontFamily.ToString() ?? settings.FontFamily;
            }

            if (TryGetSetting(LineHeightKey, out var lineHeight) && lineHeight != null)
            {
                settings.LineHeight = Convert.ToDouble(lineHeight);
            }

            if (TryGetSetting(MaxContentWidthKey, out var maxWidth) && maxWidth != null)
            {
                settings.MaxContentWidth = Convert.ToInt32(maxWidth);
            }

            if (TryGetSetting(CodeFontFamilyKey, out var codeFontFamily) && codeFontFamily != null)
            {
                settings.CodeFontFamily = codeFontFamily.ToString() ?? settings.CodeFontFamily;
            }

            if (TryGetSetting(CodeFontSizeKey, out var codeFontSize) && codeFontSize != null)
            {
                settings.CodeFontSize = Convert.ToInt32(codeFontSize);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error loading Markdown style settings: {ex.Message}");
            settings = MarkdownStyleSettings.Default;
        }

        // Validate and cache
        _cachedSettings = settings.Validate();
        return _cachedSettings;
    }

    /// <summary>
    /// Saves settings to local storage.
    /// </summary>
    public void SaveSettings(MarkdownStyleSettings settings)
    {
        if (settings == null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        try
        {
            var validated = settings.Validate();

            SetSetting(FontSizeKey, validated.FontSize);
            SetSetting(FontFamilyKey, validated.FontFamily);
            SetSetting(LineHeightKey, validated.LineHeight);
            SetSetting(MaxContentWidthKey, validated.MaxContentWidth);
            SetSetting(CodeFontFamilyKey, validated.CodeFontFamily);
            SetSetting(CodeFontSizeKey, validated.CodeFontSize);

            _cachedSettings = validated;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error saving Markdown style settings: {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// Resets settings to defaults.
    /// </summary>
    public void ResetToDefaults()
    {
        SaveSettings(MarkdownStyleSettings.Default);
    }

    /// <summary>
    /// Clears the cached settings, forcing a reload on next access.
    /// </summary>
    public void ClearCache()
    {
        _cachedSettings = null;
    }
}
