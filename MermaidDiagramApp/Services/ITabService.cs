using System;
using System.Collections.Generic;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services;

/// <summary>
/// Manages the ordered collection of open tabs and the active tab pointer.
/// Registered as a singleton in the DI container.
/// </summary>
public interface ITabService
{
    /// <summary>
    /// Gets the read-only list of currently open tabs.
    /// </summary>
    IReadOnlyList<TabState> Tabs { get; }

    /// <summary>
    /// Gets the currently active tab, or null if no tabs are open.
    /// </summary>
    TabState? ActiveTab { get; }

    /// <summary>
    /// Creates a new tab for the given file and appends it to the tab collection.
    /// Scroll position is initialized to (0, 0).
    /// </summary>
    TabState AddTab(string filePath, string content, ContentType contentType);

    /// <summary>
    /// Removes the tab with the specified ID from the collection.
    /// If the removed tab was active, an adjacent tab is selected.
    /// </summary>
    void RemoveTab(Guid tabId);

    /// <summary>
    /// Sets the tab with the specified ID as the active tab.
    /// </summary>
    void SetActiveTab(Guid tabId);

    /// <summary>
    /// Finds an existing tab by file path using case-insensitive comparison.
    /// Returns null if no matching tab is found.
    /// </summary>
    TabState? FindTabByFilePath(string filePath);

    /// <summary>
    /// Updates the editor content for the specified tab.
    /// </summary>
    void UpdateTabContent(Guid tabId, string content);

    /// <summary>
    /// Changes the file a tab is bound to (e.g. after "Save As" of an Untitled tab).
    /// </summary>
    void UpdateTabFilePath(Guid tabId, string filePath);

    /// <summary>
    /// Sets or clears the dirty flag on the specified tab.
    /// </summary>
    void MarkDirty(Guid tabId, bool isDirty);

    /// <summary>
    /// Updates the scroll position for the specified tab.
    /// </summary>
    void UpdateScrollPosition(Guid tabId, double scrollTop, double scrollLeft);

    /// <summary>
    /// Moves the tab at <paramref name="fromIndex"/> so that it ends up at <paramref name="toIndex"/>,
    /// shifting the tabs in between. The active tab and all tab state are unchanged.
    /// Returns false (and does nothing) if either index is out of range or they are equal.
    /// </summary>
    bool MoveTab(int fromIndex, int toIndex);

    /// <summary>
    /// Moves the tab with the specified ID so that it ends up at <paramref name="toIndex"/>.
    /// Returns false if the tab is unknown, the index is out of range or the tab is already there.
    /// </summary>
    bool MoveTab(Guid tabId, int toIndex);

    /// <summary>
    /// Raised when the active tab changes. Includes the previous and new active tab.
    /// </summary>
    event EventHandler<TabChangedEventArgs>? ActiveTabChanged;

    /// <summary>
    /// Raised when a tab is closed and removed from the collection.
    /// </summary>
    event EventHandler<TabChangedEventArgs>? TabClosed;

    /// <summary>
    /// Raised when a new tab is added to the collection.
    /// </summary>
    event EventHandler<TabChangedEventArgs>? TabAdded;

    /// <summary>
    /// Raised when a tab is moved to another position by <see cref="MoveTab(int, int)"/>.
    /// </summary>
    event EventHandler<TabMovedEventArgs>? TabMoved;
}
