using System;
using System.Collections.Generic;
using System.Globalization;

namespace MermaidDiagramApp.Services;

/// <summary>Remembered Generate from Folder dialog choices.</summary>
/// <param name="LastFolder">Last scanned folder; null when none was saved.</param>
public sealed record GeneratorSettings(CodebaseDiagramMode Mode, int MaxDepth, int MaxNodes, bool RespectGitIgnore, string? LastFolder)
{
    /// <summary>First launch: Auto, depth 6, 150 nodes, .gitignore respected, no folder.</summary>
    public static GeneratorSettings Default { get; } = new(
        CodebaseDiagramMode.Auto,
        CodebaseGenerationOptions.DefaultMaxDepth,
        CodebaseGenerationOptions.DefaultMaxNodes,
        true,
        null);

    /// <summary>v2.0: write the <c>%% mermaid-import:</c> line 2 (<c>Generator.EmbedMetadata</c>, default true).</summary>
    public bool EmbedMetadata { get; init; } = true;

    /// <summary>v2.0: draw external packages (<c>Generator.IncludeExternal</c>, default false).</summary>
    public bool IncludeExternal { get; init; }

    /// <summary>v2.0: <c>folder</c> or <c>file</c> (<c>Generator.SourceKind</c>, default <c>folder</c>); anything else reads as <c>folder</c>.</summary>
    public string SourceKind { get; init; } = GeneratorSettingsService.SourceKindFolder;

    /// <summary>Options for a scan of <paramref name="rootPath"/> with these choices (limits are clamped by the options record).</summary>
    public CodebaseGenerationOptions ToOptions(string rootPath) => new(rootPath)
    {
        Mode = Mode,
        MaxDepth = MaxDepth,
        MaxNodes = MaxNodes,
        RespectGitIgnore = RespectGitIgnore
    };
}

/// <summary>
/// Saves and restores the Generate from Folder settings (<c>Generator.Mode</c>, <c>Generator.MaxDepth</c>,
/// <c>Generator.MaxNodes</c>, <c>Generator.RespectGitIgnore</c>, <c>Generator.LastFolder</c>) in the
/// key/value settings store. Each value is read leniently on its own (numbers may come back as
/// double, long, int or numeric text) and clamped; anything unusable falls back to the default.
/// Never throws.
/// </summary>
public sealed class GeneratorSettingsService
{
    public const string ModeKey = "Generator.Mode";
    public const string MaxDepthKey = "Generator.MaxDepth";
    public const string MaxNodesKey = "Generator.MaxNodes";
    public const string RespectGitIgnoreKey = "Generator.RespectGitIgnore";
    public const string LastFolderKey = "Generator.LastFolder";
    public const string EmbedMetadataKey = "Generator.EmbedMetadata";
    public const string IncludeExternalKey = "Generator.IncludeExternal";
    public const string SourceKindKey = "Generator.SourceKind";
    public const string SourceKindFolder = "folder";
    public const string SourceKindFile = "file";

    /// <summary>Longest folder path that is stored (longer values are ignored on load).</summary>
    public const int MaxFolderLength = 4096;

    private readonly IKeyValueStore? _store;

    /// <summary>Uses the shared settings file in the local data folder.</summary>
    public GeneratorSettingsService()
        : this(TryGetDefaultStore())
    {
    }

    /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
    internal GeneratorSettingsService(IKeyValueStore? store)
    {
        _store = store;
    }

    public GeneratorSettings Load()
    {
        var defaults = GeneratorSettings.Default;
        if (_store == null) return defaults;

        return new GeneratorSettings(
            TryRead(ModeKey, out var mode) ? ReadMode(mode, defaults.Mode) : defaults.Mode,
            TryRead(MaxDepthKey, out var depth)
                ? ReadInt(depth, CodebaseGenerationOptions.MinMaxDepth, CodebaseGenerationOptions.MaxMaxDepth, defaults.MaxDepth)
                : defaults.MaxDepth,
            TryRead(MaxNodesKey, out var nodes)
                ? ReadInt(nodes, CodebaseGenerationOptions.MinMaxNodes, CodebaseGenerationOptions.MaxMaxNodes, defaults.MaxNodes)
                : defaults.MaxNodes,
            TryRead(RespectGitIgnoreKey, out var gitIgnore) ? InspectorSettingsService.ReadBool(gitIgnore, defaults.RespectGitIgnore) : defaults.RespectGitIgnore,
            TryRead(LastFolderKey, out var folder) ? ReadFolder(folder) : defaults.LastFolder)
        {
            EmbedMetadata = TryRead(EmbedMetadataKey, out var embed) ? InspectorSettingsService.ReadBool(embed, defaults.EmbedMetadata) : defaults.EmbedMetadata,
            IncludeExternal = TryRead(IncludeExternalKey, out var external) ? InspectorSettingsService.ReadBool(external, defaults.IncludeExternal) : defaults.IncludeExternal,
            SourceKind = TryRead(SourceKindKey, out var kind) ? ReadSourceKind(kind) : defaults.SourceKind
        };
    }

    /// <summary><c>file</c> (any case, trimmed) gives <see cref="SourceKindFile"/>; anything else <see cref="SourceKindFolder"/>.</summary>
    internal static string ReadSourceKind(object? value) =>
        value is string s && s.Trim().Equals(SourceKindFile, StringComparison.OrdinalIgnoreCase) ? SourceKindFile : SourceKindFolder;

    /// <summary>Persists every setting in one write; limits are clamped and the mode is stored by name.</summary>
    public void Save(GeneratorSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        if (_store == null) return;

        var values = new List<KeyValuePair<string, object>>
        {
            new(ModeKey, (Enum.IsDefined(settings.Mode) ? settings.Mode : CodebaseDiagramMode.Auto).ToString()),
            new(MaxDepthKey, System.Math.Clamp(settings.MaxDepth, CodebaseGenerationOptions.MinMaxDepth, CodebaseGenerationOptions.MaxMaxDepth)),
            new(MaxNodesKey, System.Math.Clamp(settings.MaxNodes, CodebaseGenerationOptions.MinMaxNodes, CodebaseGenerationOptions.MaxMaxNodes)),
            new(RespectGitIgnoreKey, settings.RespectGitIgnore),
            new(EmbedMetadataKey, settings.EmbedMetadata),
            new(IncludeExternalKey, settings.IncludeExternal),
            new(SourceKindKey, ReadSourceKind(settings.SourceKind))
        };
        var folder = ReadFolder(settings.LastFolder);
        if (folder != null) values.Add(new(LastFolderKey, folder));

        try
        {
            _store.SetMany(values);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save generator settings: {ex.Message}");
        }
    }

    /// <summary>Remembers the last scanned folder on its own (blank or overlong paths are ignored).</summary>
    public void SaveLastFolder(string? folder)
    {
        var value = ReadFolder(folder);
        if (_store == null || value == null) return;
        try
        {
            _store.Set(LastFolderKey, value);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save {LastFolderKey}: {ex.Message}");
        }
    }

    /// <summary>Enum name (any case); numbers and unknown names give <paramref name="fallback"/>.</summary>
    internal static CodebaseDiagramMode ReadMode(object? value, CodebaseDiagramMode fallback)
    {
        if (value is string s)
        {
            var trimmed = s.Trim();
            if (trimmed.Length > 0 && !char.IsDigit(trimmed[0]) && trimmed[0] != '-'
                && Enum.TryParse<CodebaseDiagramMode>(trimmed, ignoreCase: true, out var mode) && Enum.IsDefined(mode))
            {
                return mode;
            }
        }

        return fallback;
    }

    /// <summary>int, long, double (rounded) or numeric text, clamped to [min, max]; anything else gives <paramref name="fallback"/>.</summary>
    internal static int ReadInt(object? value, int min, int max, int fallback)
    {
        double? number = value switch
        {
            int i => i,
            long l => l,
            double d when double.IsFinite(d) => d,
            float f when float.IsFinite(f) => f,
            decimal m => (double)m,
            string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed) => parsed,
            _ => null
        };

        if (number == null) return fallback;
        var clamped = System.Math.Clamp(System.Math.Round(number.Value), min, max);
        return (int)clamped;
    }

    private static string? ReadFolder(object? value) =>
        value is string s && !string.IsNullOrWhiteSpace(s) && s.Length <= MaxFolderLength ? s.Trim() : null;

    private bool TryRead(string key, out object? value)
    {
        try
        {
            return _store!.TryGetValue(key, out value) && value != null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to read generator setting {key}: {ex.Message}");
            value = null;
            return false;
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
            System.Diagnostics.Debug.WriteLine($"Generator settings unavailable: {ex.Message}");
            return null;
        }
    }
}
