using MermaidDiagramApp.Models;
using MermaidDiagramApp.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Picks the Publish &amp; Sync status badge template by sync state, so each template can use fixed
/// ThemeResource brushes (no converters in MainWindow.xaml: CS1503). Accepts a
/// <see cref="PublishStatusItem"/> or a boxed <see cref="PublishSyncState"/>.
/// </summary>
public sealed class PublishStatusTemplateSelector : DataTemplateSelector
{
    public DataTemplate? UpToDateTemplate { get; set; }

    public DataTemplate? OutOfSyncTemplate { get; set; }

    public DataTemplate? NeverPublishedTemplate { get; set; }

    public DataTemplate? ErrorTemplate { get; set; }

    /// <summary>The template for a state (pure; unit-tested through the state switch).</summary>
    public DataTemplate? ForState(PublishSyncState state) => state switch
    {
        PublishSyncState.UpToDate => UpToDateTemplate,
        PublishSyncState.OutOfSync => OutOfSyncTemplate,
        PublishSyncState.Failed => ErrorTemplate,
        _ => NeverPublishedTemplate
    };

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        PublishStatusItem status => ForState(status.State),
        PublishSyncState state => ForState(state),
        _ => NeverPublishedTemplate
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
