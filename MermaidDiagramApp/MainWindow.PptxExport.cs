// MainWindow.PptxExport.cs
// Partial class for MainWindow containing File > Export PowerPoint Deck (.pptx)… and the toolbar
// Export flyout's PowerPoint Deck (.pptx)… (v1.6): the active document's diagrams become a 16:9 deck
// with a title slide and one slide per diagram (PptxDeckPlanner; notes from the slide's prose). Each
// diagram is rendered to SVG through the preview, rasterized at the File > Export PNG scale (default
// 2x, crisp when projected) on the theme background and placed aspect-fit by
// PptxDeckBuilderService, a dependency-free OpenXML writer. The file is written atomically.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Export PowerPoint Deck (.pptx)

        private async void ExportPptx_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ExportPptxAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"PowerPoint export failed: {ex.Message}", ex);
                await ShowMessageAsync("Export Failed", $"The PowerPoint export failed:\n{ex.Message}");
            }
        }

        private async Task ExportPptxAsync()
        {
            if (_isExporting || _isBatchExporting)
            {
                ShowStatusNote("An export is already running");
                return;
            }
            if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
            {
                await ShowMessageAsync("Export PowerPoint Deck", "The preview is still loading. Try again in a moment.");
                return;
            }

            SyncEditorToActiveTab();
            var text = CodeEditor.Text ?? string.Empty;
            var isMermaid = _currentContentType == ContentType.Mermaid;
            var sourcePath = CurrentDocumentPathOrUntitled(isMermaid ? ".mmd" : ".md");
            var plan = PptxDeckPlanner.Plan(text, isMermaid ? ContentType.Mermaid : ContentType.Markdown, Path.GetFileNameWithoutExtension(sourcePath));
            if (plan.IsEmpty)
            {
                await ShowMessageAsync("Export PowerPoint Deck", "There is nothing to export: the document has no Mermaid diagrams.");
                return;
            }

            var picker = new FileSavePicker
            {
                SettingsIdentifier = "ExportDocument",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = Path.GetFileNameWithoutExtension(sourcePath)
            };
            WinRT_InterOp.InitializeWithWindow(picker, this);
            picker.FileTypeChoices.Add(ExportFormats.FileTypeLabel(ExportFormat.Pptx), new List<string> { ExportFormats.Extension(ExportFormat.Pptx) });
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;

            _isExporting = true;
            try
            {
                var theme = CurrentExportThemeConfig;
                var task = new BatchExportTask(sourcePath, Path.GetFileName(sourcePath), file.Path, BatchExportFormat.Pptx,
                    DiagramsOnly: true, IsMermaidFile: isMermaid, SourceText: text, MermaidCode: isMermaid ? text : null);
                var result = await RunSingleDocumentExportAsync(task, theme);
                if (!result.Success)
                {
                    await ShowMessageAsync("Export PowerPoint Deck", result.ErrorMessage ?? "The deck could not be written.");
                    return;
                }

                var slides = plan.Slides.Count + 1;
                _logger.LogInformation($"PowerPoint deck exported to {file.Path}: {slides} slide(s)");
                ShowStatusNote(string.IsNullOrEmpty(result.ErrorMessage) ? $"Exported {slides} slides" : $"Exported {slides} slides ({result.ErrorMessage})",
                    folderToOpen: Path.GetDirectoryName(file.Path));
            }
            finally
            {
                _isExporting = false;
            }
        }

        /// <summary>The active tab's path, or "Untitled.md" / "Untitled.mmd" in the documents folder for untitled tabs.</summary>
        private string CurrentDocumentPathOrUntitled(string extension)
        {
            var path = _tabService.ActiveTab?.FilePath;
            if (!string.IsNullOrEmpty(path)) return path;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Untitled" + extension);
        }

        /// <summary>
        /// Runs one Batch Export task for the editor text (not the file on disk) with the preview-backed
        /// SVG renderer in <paramref name="theme"/>.
        /// </summary>
        private async Task<BatchExportItemResult> RunSingleDocumentExportAsync(BatchExportTask task, MermaidThemeConfig theme)
        {
            var previousTheme = _batchExportTheme;
            _batchExportTheme = theme;
            try
            {
                var exporter = BatchExportHost.CreateExporter(sourceFolder => CreateBatchExportRenderers(null, sourceFolder, theme));
                return await exporter(task, CancellationToken.None);
            }
            finally
            {
                _batchExportTheme = previousTheme;
            }
        }

        #endregion
    }
}
