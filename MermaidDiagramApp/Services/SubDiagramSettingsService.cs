using System;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Sub-diagram drill-down preferences in the key/value settings store (§3.1.7):
/// <c>Drill.ShowBadges</c> (bool, true), <c>Drill.Animate</c> (bool, true),
/// <c>Drill.DefaultFolderMode</c> (<see cref="SubDiagramFolderMode"/> name, <c>ParentStemSubfolder</c>),
/// <c>Drill.DefaultTemplate</c> (<see cref="SubDiagramTemplate"/> name, <c>Flowchart</c>) and
/// <c>Drill.OpenAfterCreate</c> (bool, true). Lenient reads (wrong types or unknown names → default),
/// never throws.
/// </summary>
public sealed class SubDiagramSettingsService
{
    public const string ShowBadgesKey = "Drill.ShowBadges";
    public const string AnimateKey = "Drill.Animate";
    public const string DefaultFolderModeKey = "Drill.DefaultFolderMode";
    public const string DefaultTemplateKey = "Drill.DefaultTemplate";
    public const string OpenAfterCreateKey = "Drill.OpenAfterCreate";

    public const SubDiagramFolderMode DefaultFolderMode = SubDiagramFolderMode.ParentStemSubfolder;
    public const SubDiagramTemplate DefaultTemplate = SubDiagramTemplate.Flowchart;

    private readonly IKeyValueStore? _store;

    /// <summary>Uses the shared settings file in the local data folder.</summary>
    public SubDiagramSettingsService()
        : this(TryGetDefaultStore())
    {
    }

    /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
    internal SubDiagramSettingsService(IKeyValueStore? store)
    {
        _store = store;
    }

    /// <summary>Drill badges and the hover ring in the preview (default true).</summary>
    public bool LoadShowBadges() => ReadBool(ShowBadgesKey, true);

    public void SaveShowBadges(bool value) => Write(ShowBadgesKey, value);

    /// <summary>Zoom transition when drilling (default true; reduced motion still wins in the page).</summary>
    public bool LoadAnimate() => ReadBool(AnimateKey, true);

    public void SaveAnimate(bool value) => Write(AnimateKey, value);

    /// <summary>"Open after create" default of the Create &amp; Link dialog (default true).</summary>
    public bool LoadOpenAfterCreate() => ReadBool(OpenAfterCreateKey, true);

    public void SaveOpenAfterCreate(bool value) => Write(OpenAfterCreateKey, value);

    /// <summary>Folder mode default of the Create &amp; Link dialog (default <c>ParentStemSubfolder</c>).</summary>
    public SubDiagramFolderMode LoadDefaultFolderMode() => ReadEnum(DefaultFolderModeKey, DefaultFolderMode);

    /// <summary>Saves the folder mode; undefined values are ignored.</summary>
    public void SaveDefaultFolderMode(SubDiagramFolderMode mode)
    {
        if (Enum.IsDefined(mode)) Write(DefaultFolderModeKey, mode.ToString());
    }

    /// <summary>Starter template default of the Create &amp; Link dialog (default <c>Flowchart</c>).</summary>
    public SubDiagramTemplate LoadDefaultTemplate() => ReadEnum(DefaultTemplateKey, DefaultTemplate);

    /// <summary>Saves the starter template; undefined values are ignored.</summary>
    public void SaveDefaultTemplate(SubDiagramTemplate template)
    {
        if (Enum.IsDefined(template)) Write(DefaultTemplateKey, template.ToString());
    }

    private bool ReadBool(string key, bool fallback)
    {
        switch (Read(key))
        {
            case bool value:
                return value;
            case string text when bool.TryParse(text.Trim(), out var parsed):
                return parsed;
            default:
                return fallback;
        }
    }

    private T ReadEnum<T>(string key, T fallback) where T : struct, Enum
    {
        if (Read(key) is not string text) return fallback;
        var name = text.Trim();
        foreach (var value in Enum.GetValues<T>())
        {
            if (string.Equals(value.ToString(), name, StringComparison.OrdinalIgnoreCase)) return value;
        }
        return fallback;
    }

    private object? Read(string key)
    {
        if (_store == null) return null;
        try
        {
            return _store.TryGetValue(key, out var value) ? value : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.Message}");
            return null;
        }
    }

    private void Write(string key, object value)
    {
        if (_store == null) return;
        try
        {
            _store.Set(key, value);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save {key}: {ex.Message}");
        }
    }

    private static IKeyValueStore? TryGetDefaultStore()
    {
        try
        {
            return PortableKeyValueStore.Instance;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Sub-diagram settings unavailable: {ex.Message}");
            return null;
        }
    }
}
