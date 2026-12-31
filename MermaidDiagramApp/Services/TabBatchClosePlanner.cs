using System;
using System.Collections.Generic;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Which tabs a tab context-menu close command affects, relative to the clicked (anchor) tab.</summary>
    public enum TabCloseScope
    {
        /// <summary>Just the anchor tab.</summary>
        Single,

        /// <summary>Every tab except the anchor (Close Others).</summary>
        Others,

        /// <summary>Every tab after the anchor (Close Tabs to the Right).</summary>
        ToRight
    }

    /// <summary>
    /// Pure planning for Close / Close Others / Close Tabs to the Right. Batches are closed right
    /// to left, so a Cancel on one save prompt leaves the anchor and everything left of the
    /// cancelled tab untouched; the anchor itself is never part of an Others / ToRight batch.
    /// </summary>
    public static class TabBatchClosePlanner
    {
        /// <summary>
        /// Tab ids to close, in closing order (right to left). Empty when the anchor is not open.
        /// </summary>
        public static IReadOnlyList<Guid> Plan(IReadOnlyList<TabState> tabs, Guid anchorId, TabCloseScope scope)
        {
            if (tabs == null) throw new ArgumentNullException(nameof(tabs));

            var anchorIndex = IndexOf(tabs, anchorId);
            if (anchorIndex < 0) return Array.Empty<Guid>();

            var ids = new List<Guid>();
            switch (scope)
            {
                case TabCloseScope.Single:
                    ids.Add(anchorId);
                    break;

                case TabCloseScope.Others:
                    for (var i = tabs.Count - 1; i >= 0; i--)
                    {
                        if (i != anchorIndex) ids.Add(tabs[i].Id);
                    }
                    break;

                case TabCloseScope.ToRight:
                    for (var i = tabs.Count - 1; i > anchorIndex; i--)
                    {
                        ids.Add(tabs[i].Id);
                    }
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(scope));
            }
            return ids;
        }

        /// <summary>
        /// Enabled state of the context-menu items for the anchor tab: Close Others needs another
        /// tab, Close Tabs to the Right needs a tab after the anchor.
        /// </summary>
        public static (bool CanCloseOthers, bool CanCloseToRight) GetAvailability(IReadOnlyList<TabState> tabs, Guid anchorId)
        {
            if (tabs == null) throw new ArgumentNullException(nameof(tabs));

            var anchorIndex = IndexOf(tabs, anchorId);
            if (anchorIndex < 0) return (false, false);
            return (tabs.Count > 1, anchorIndex < tabs.Count - 1);
        }

        private static int IndexOf(IReadOnlyList<TabState> tabs, Guid id)
        {
            for (var i = 0; i < tabs.Count; i++)
            {
                if (tabs[i] != null && tabs[i].Id == id) return i;
            }
            return -1;
        }
    }
}
