using System;

namespace MermaidDiagramApp.Services.Export;

/// <summary>Formats offered by File &gt; Export and the toolbar Export split button.</summary>
public enum ExportFormat
{
    Pdf,
    Html,
    Svg,
    Png,
    Word,

    /// <summary>Offline HTML slide deck (v1.5).</summary>
    Deck,

    /// <summary>PowerPoint deck, one slide per diagram (v1.6).</summary>
    Pptx,

    /// <summary>Portable Markdown pack (.zip of the document + diagram images) (v1.6).</summary>
    Pack
}

public static class ExportFormats
{
    /// <summary>File extension including the dot.</summary>
    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Pdf => ".pdf",
        ExportFormat.Html => ".html",
        ExportFormat.Svg => ".svg",
        ExportFormat.Png => ".png",
        ExportFormat.Word => ".docx",
        ExportFormat.Deck => ".html",
        ExportFormat.Pptx => ".pptx",
        ExportFormat.Pack => ".zip",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>FileSavePicker file type label.</summary>
    public static string FileTypeLabel(ExportFormat format) => format switch
    {
        ExportFormat.Pdf => "PDF Document",
        ExportFormat.Html => "Standalone HTML",
        ExportFormat.Svg => "SVG Image",
        ExportFormat.Png => "PNG Image",
        ExportFormat.Word => "Word Document",
        ExportFormat.Deck => "HTML Slide Deck",
        ExportFormat.Pptx => "PowerPoint Presentation",
        ExportFormat.Pack => "Portable Markdown Pack",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>Short name for the toolbar tooltip / status bar ("PDF", "HTML", ...).</summary>
    public static string DisplayName(ExportFormat format) => format switch
    {
        ExportFormat.Pdf => "PDF",
        ExportFormat.Html => "HTML",
        ExportFormat.Svg => "SVG",
        ExportFormat.Png => "PNG",
        ExportFormat.Word => "Word",
        ExportFormat.Deck => "Slide Deck",
        ExportFormat.Pptx => "PowerPoint",
        ExportFormat.Pack => "Markdown Pack",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>True for exports that need a rendered diagram (not a whole document).</summary>
    public static bool IsDiagramFormat(ExportFormat format) => format is ExportFormat.Svg or ExportFormat.Png;

    public static string ToStoredValue(ExportFormat format) =>
        Enum.IsDefined(format) ? format.ToString() : ExportFormat.Pdf.ToString();

    public static bool TryParse(string? value, out ExportFormat format)
    {
        format = ExportFormat.Pdf;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var trimmed = value.Trim();
        if (char.IsDigit(trimmed[0]) || trimmed[0] == '-') return false;
        return Enum.TryParse(trimmed, ignoreCase: true, out format) && Enum.IsDefined(format);
    }
}
