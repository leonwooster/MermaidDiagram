using System;
using System.Linq;
using MermaidDiagramApp.Converters;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.ViewModels;

/// <summary>
/// One row of the Plugin Marketplace list (<c>MarketplaceListView</c>, spec §7.3). Display values are
/// pre-formatted for plain-path x:Bind (no converters: CS1503).
/// </summary>
public sealed class MarketplaceListItem : V180ObservableItem
{
    public MarketplaceListItem(MarketplaceListing listing)
    {
        Listing = listing ?? throw new ArgumentNullException(nameof(listing));
        var entry = listing.Entry;
        Id = entry.Id;
        Name = entry.Name;
        Publisher = V200Display.PublisherText(entry);
        Description = entry.Description;
        VersionText = V200Display.VersionText(listing);
        StateLabel = V200Display.MarketplaceStateLabel(listing.State);
        Monogram = V190Display.Monogram(entry.Name);
        AccessibleName = $"{entry.Name}, {VersionText}, {StateLabel}";
    }

    public MarketplaceListing Listing { get; }

    public string Id { get; }

    public string Name { get; }

    public string Publisher { get; }

    public string Description { get; }

    public string VersionText { get; }

    public string StateLabel { get; }

    public string Monogram { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}

// AiDiffHunkItem (spec §3.4/§7.3) already exists in ViewModels/AiCopilotItems.cs (Pass 1A, covered by AiDiffHunkServiceTests).
