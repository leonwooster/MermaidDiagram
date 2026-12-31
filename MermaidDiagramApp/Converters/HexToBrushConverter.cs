using System;
using Microsoft.UI;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Converters;

/// <summary>
/// Turns validated preset palette data (<c>#RRGGBB</c> / <c>#RGB</c>) into a brush for Theme Studio
/// swatches. User data colours are the only colours not taken from a ThemeResource, and they are
/// never XAML literals. Invalid input gives a transparent brush.
/// </summary>
public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => ToBrush(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();

    public static SolidColorBrush ToBrush(string? hex) =>
        ThemeColor.TryParse(hex, out var color)
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, color.R, color.G, color.B))
            : new SolidColorBrush(Colors.Transparent);
}
