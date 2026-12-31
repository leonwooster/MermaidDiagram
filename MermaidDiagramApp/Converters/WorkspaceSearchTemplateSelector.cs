using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MermaidDiagramApp.ViewModels;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Picks the Search results row template: a file header (<see cref="WorkspaceSearchFileItem"/>)
/// or a match line (<see cref="WorkspaceSearchItem"/>).
/// </summary>
public sealed class WorkspaceSearchTemplateSelector : DataTemplateSelector
{
    public DataTemplate? FileTemplate { get; set; }

    public DataTemplate? MatchTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) =>
        item is WorkspaceSearchFileItem ? FileTemplate : MatchTemplate;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
