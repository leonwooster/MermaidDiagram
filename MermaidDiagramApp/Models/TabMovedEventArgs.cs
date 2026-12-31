using System;

namespace MermaidDiagramApp.Models;

/// <summary>
/// Raised when a tab is moved to another position in the tab order.
/// </summary>
public class TabMovedEventArgs : EventArgs
{
    public TabState Tab { get; init; } = null!;
    public int OldIndex { get; init; }
    public int NewIndex { get; init; }
}
