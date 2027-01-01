using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// The drill trail of one tab (<c>TabState.DrillTrail</c>, in memory only): root first, each item's
/// <see cref="BreadcrumbItem.Depth"/> is its index. Pushing a diagram already in the trail jumps back
/// to it (so A→B→A can't grow forever); the trail nests at most
/// <see cref="SubDiagramNavigationService.MaxDepth"/> levels. Back / Forward restore whole previous
/// trails (each history capped at <see cref="SubDiagramNavigationService.MaxHistory"/>). Pure.
/// </summary>
public sealed class SubDiagramNavigationStack
{
    private readonly StringComparison _pathComparison;
    private List<BreadcrumbItem> _items = new();
    private readonly List<List<BreadcrumbItem>> _back = new();
    private readonly List<List<BreadcrumbItem>> _forward = new();

    /// <param name="pathComparison">Null: OrdinalIgnoreCase on Windows, Ordinal elsewhere (like <see cref="CrossFileLinkResolverService"/>).</param>
    public SubDiagramNavigationStack(StringComparison? pathComparison = null)
    {
        _pathComparison = pathComparison ?? (OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>The trail, root first.</summary>
    public IReadOnlyList<BreadcrumbItem> Items => _items;

    /// <summary>The last item (the diagram being shown); null when empty.</summary>
    public BreadcrumbItem? Current => _items.Count == 0 ? null : _items[^1];

    /// <summary>True when the trail has at least two items (the breadcrumb bar is shown).</summary>
    public bool IsActive => _items.Count >= 2;

    public bool CanBack => _back.Count > 0;

    public bool CanForward => _forward.Count > 0;

    public bool CanUp => _items.Count >= 2;

    /// <summary>Back-history entries (for tests and diagnostics).</summary>
    public int BackCount => _back.Count;

    /// <summary>Forward-history entries.</summary>
    public int ForwardCount => _forward.Count;

    /// <summary>Trail = [<paramref name="root"/>] (depth 0); both histories cleared.</summary>
    public void Reset(BreadcrumbItem root)
    {
        if (root == null) throw new ArgumentNullException(nameof(root));
        _items = new List<BreadcrumbItem> { root with { Depth = 0 } };
        _back.Clear();
        _forward.Clear();
    }

    /// <summary>
    /// Drills into <paramref name="child"/>. Same file and diagram as <see cref="Current"/> →
    /// <see cref="DrillPushOutcome.SameDiagram"/> (no change); already in the trail → the trail is cut
    /// back to it (<see cref="DrillPushOutcome.JumpedBackToAncestor"/>); a full trail →
    /// <see cref="DrillPushOutcome.DepthLimitReached"/> (no change); else appended. An empty stack
    /// takes the child as its root. Every change records the previous trail for Back and clears Forward.
    /// </summary>
    public DrillPushOutcome Push(BreadcrumbItem child)
    {
        if (child == null) throw new ArgumentNullException(nameof(child));
        if (_items.Count == 0)
        {
            Reset(child);
            return DrillPushOutcome.Pushed;
        }

        if (SameDiagram(_items[^1], child)) return DrillPushOutcome.SameDiagram;

        for (var i = 0; i < _items.Count - 1; i++)
        {
            if (!SameDiagram(_items[i], child)) continue;
            Record();
            _items = _items.Take(i + 1).ToList();
            return DrillPushOutcome.JumpedBackToAncestor;
        }

        if (_items.Count >= SubDiagramNavigationService.MaxDepth) return DrillPushOutcome.DepthLimitReached;

        Record();
        _items = new List<BreadcrumbItem>(_items) { child with { Depth = _items.Count } };
        return DrillPushOutcome.Pushed;
    }

    /// <summary>Breadcrumb jump to item <paramref name="index"/>; false when out of range or already current.</summary>
    public bool PopTo(int index)
    {
        if (index < 0 || index >= _items.Count - 1) return false;
        Record();
        _items = _items.Take(index + 1).ToList();
        return true;
    }

    /// <summary>Restores the previous trail; false when there is none.</summary>
    public bool Back()
    {
        if (_back.Count == 0) return false;
        Push(_forward, _items);
        _items = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        return true;
    }

    /// <summary>Restores the next trail (after <see cref="Back"/>); false when there is none.</summary>
    public bool Forward()
    {
        if (_forward.Count == 0) return false;
        Push(_back, _items);
        _items = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        return true;
    }

    /// <summary>Goes to the parent item (<c>PopTo(Count - 2)</c>); false at the root.</summary>
    public bool Up() => _items.Count >= 2 && PopTo(_items.Count - 2);

    /// <summary>A copy (trail and both histories) handed to the child tab.</summary>
    public SubDiagramNavigationStack CloneForChild()
    {
        var clone = new SubDiagramNavigationStack(_pathComparison) { _items = new List<BreadcrumbItem>(_items) };
        foreach (var entry in _back) clone._back.Add(new List<BreadcrumbItem>(entry));
        foreach (var entry in _forward) clone._forward.Add(new List<BreadcrumbItem>(entry));
        return clone;
    }

    /// <summary>
    /// The trail as Markdown: <c>[System Overview](../system.mmd) › [Payments Service](payments.mmd)</c>.
    /// Links are relative to <paramref name="baseFolder"/> (default: the current item's folder), use
    /// <c>/</c>, and carry <c>#diagram-N</c> for diagrams after the first of a file.
    /// </summary>
    public string ToMarkdown(string? baseFolder = null)
    {
        if (_items.Count == 0) return string.Empty;
        string? folder = baseFolder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            try
            {
                folder = Path.GetDirectoryName(Path.GetFullPath(_items[^1].FilePath));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                folder = null;
            }
        }

        var parts = new List<string>();
        foreach (var item in _items)
        {
            var title = EscapeMarkdown(string.IsNullOrWhiteSpace(item.Title) ? SubDiagramNavigationService.UntitledDiagram : item.Title.Trim());
            var href = RelativeHref(folder, item.FilePath);
            if (href == null)
            {
                parts.Add(title);
                continue;
            }
            if (item.DiagramIndex > 0) href += "#diagram-" + (item.DiagramIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            parts.Add("[" + title + "](" + href + ")");
        }
        return string.Join(" › ", parts);
    }

    /// <summary>True when both items name the same file (normalized, OS-appropriate comparison) and diagram.</summary>
    public bool SameDiagram(BreadcrumbItem a, BreadcrumbItem b)
    {
        if (a == null || b == null || a.DiagramIndex != b.DiagramIndex) return false;
        return string.Equals(NormalizePath(a.FilePath), NormalizePath(b.FilePath), _pathComparison);
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }

    private void Record()
    {
        Push(_back, _items);
        _forward.Clear();
    }

    private static void Push(List<List<BreadcrumbItem>> history, List<BreadcrumbItem> trail)
    {
        history.Add(new List<BreadcrumbItem>(trail));
        while (history.Count > SubDiagramNavigationService.MaxHistory) history.RemoveAt(0);
    }

    private static string? RelativeHref(string? folder, string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        try
        {
            var full = Path.GetFullPath(filePath);
            var relative = string.IsNullOrWhiteSpace(folder) ? Path.GetFileName(full) : Path.GetRelativePath(folder, full);
            return relative.Replace('\\', '/')
                .Replace("%", "%25", StringComparison.Ordinal)
                .Replace(" ", "%20", StringComparison.Ordinal)
                .Replace("#", "%23", StringComparison.Ordinal)
                .Replace("(", "%28", StringComparison.Ordinal)
                .Replace(")", "%29", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string EscapeMarkdown(string title)
    {
        var builder = new StringBuilder(title.Length);
        foreach (var c in title)
        {
            if (c is '[' or ']' or '\\' or '*' or '_' or '`') builder.Append('\\');
            builder.Append(char.IsControl(c) ? ' ' : c);
        }
        return builder.ToString();
    }
}
