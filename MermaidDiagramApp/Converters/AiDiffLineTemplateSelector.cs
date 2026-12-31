using MermaidDiagramApp.Services;
using MermaidDiagramApp.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Picks the AI Copilot diff row template by line kind, so each template can use fixed
/// ThemeResource brushes (no converters in MainWindow.xaml: CS1503).
/// </summary>
public sealed class AiDiffLineTemplateSelector : DataTemplateSelector
{
    public DataTemplate? AddedTemplate { get; set; }

    public DataTemplate? RemovedTemplate { get; set; }

    public DataTemplate? ContextTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is AiDiffLineItem line
        ? line.Kind switch
        {
            DiffLineKind.Added => AddedTemplate,
            DiffLineKind.Removed => RemovedTemplate,
            _ => ContextTemplate
        }
        : ContextTemplate;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
