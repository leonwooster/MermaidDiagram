// MainWindow.PortablePack.cs
// Partial class for MainWindow containing File > Export Portable Markdown Pack… and the toolbar
// Export flyout's Portable Markdown Pack… (v1.6): the active document with every Mermaid fence
// replaced by an image (PNG at the File > Export PNG scale on the theme background, or SVG) plus an
// assets folder, written as one .zip or as a folder (doc.md + assets/) for Confluence, Jira and
// other Markdown hosts that don't render Mermaid. Local images inside the document folder can be
// copied in. Diagrams that fail to render stay as Mermaid source (PortableMarkdownPackService).

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Export Portable Markdown Pack

        private async void ExportPortablePack_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ExportPortablePackAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Portable pack export failed: {ex.Message}", ex);
                await ShowMessageAsync("Export Failed", $"The Markdown pack export failed:\n{ex.Message}");
            }
        }

        private async Task ExportPortablePackAsync()
        {
            if (IsContentDialogOpen()) return;
            if (_isExporting || _isBatchExporting)
            {
                ShowStatusNote("An export is already running");
                return;
            }

            SyncEditorToActiveTab();
            var text = CodeEditor.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                await ShowMessageAsync("Export Portable Markdown Pack", "There is nothing to export: the document is empty.");
                return;
            }

            if (await PrepareDialog(PortablePackDialog).ShowAsync() != ContentDialogResult.Primary) return;

            var isMermaid = _currentContentType == ContentType.Mermaid;
            var sourcePath = CurrentDocumentPathOrUntitled(isMermaid ? ".mmd" : ".md");
            var stem = Path.GetFileNameWithoutExtension(sourcePath);
            var asFolder = PortablePackFolderRadio.IsChecked == true;
            var options = new PortablePackOptions
            {
                ImageFormat = PortablePackSvgRadio.IsChecked == true ? PortablePackImageFormat.Svg : PortablePackImageFormat.Png,
                CopyLocalImages = PortablePackCopyImagesCheckBox.IsChecked == true
            };

            var outputPath = asFolder ? await PickPackFolderAsync(stem) : await PickPackZipAsync(stem);
            if (outputPath == null) return;

            if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null)
            {
                await ShowMessageAsync("Export Portable Markdown Pack", "The preview is still loading. Try again in a moment.");
                return;
            }

            _isExporting = true;
            try
            {
                var documentFolder = string.IsNullOrEmpty(_tabService.ActiveTab?.FilePath) ? null : Path.GetDirectoryName(_tabService.ActiveTab!.FilePath);
                var plan = PortableMarkdownPackService.Plan(text, Path.GetFileName(sourcePath), documentFolder, options);
                var rendered = await RenderPackDiagramsAsync(plan, options.ImageFormat);

                var content = PortableMarkdownPackService.Assemble(text, plan, rendered, null, options);
                var result = await PortableMarkdownPackService.WriteAsync(content, outputPath,
                    asFolder ? PortablePackLayout.Folder : PortablePackLayout.Zip, CancellationToken.None);
                if (!result.Success)
                {
                    await ShowMessageAsync("Export Portable Markdown Pack", result.ErrorMessage ?? "The pack could not be written.");
                    return;
                }

                foreach (var warning in result.Warnings) _logger.LogWarning($"Markdown pack: {warning}");
                _logger.LogInformation($"Markdown pack exported to {result.OutputPath}: {result.DiagramCount} diagram(s), {result.AssetCount} asset(s)");
                var folder = asFolder ? result.OutputPath : Path.GetDirectoryName(result.OutputPath);
                ShowStatusNote($"Exported pack: {result.DiagramCount} diagrams, {result.AssetCount} assets", folderToOpen: folder);
            }
            finally
            {
                _isExporting = false;
            }
        }

        /// <summary>Renders each planned diagram (preview SVG, export theme); PNG at the export scale or SVG bytes.</summary>
        private async Task<IReadOnlyDictionary<int, byte[]>> RenderPackDiagramsAsync(PortablePackPlan plan, PortablePackImageFormat format)
        {
            var rendered = new Dictionary<int, byte[]>();
            var theme = CurrentExportThemeConfig;
            var pngScale = DocumentExportService.ClampPngScale(_lastPngScale);
            var previousTheme = _batchExportTheme;
            _batchExportTheme = theme;
            try
            {
                foreach (var diagram in plan.Diagrams)
                {
                    try
                    {
                        var svg = await RenderBatchSvgWithPreviewAsync(diagram.MermaidCode, CancellationToken.None);
                        if (string.IsNullOrWhiteSpace(svg)) continue;
                        var bytes = format == PortablePackImageFormat.Svg
                            ? Encoding.UTF8.GetBytes(DiagramClipboardHelper.SanitizeSvg(svg) ?? svg)
                            : await _diagramExportService.RasterizeSvgToPngAsync(svg, pngScale, theme.Background);
                        if (bytes is { Length: > 0 }) rendered[diagram.Index] = bytes;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug($"Pack diagram {diagram.Index + 1} not rendered: {ex.Message}");
                    }
                }
            }
            finally
            {
                _batchExportTheme = previousTheme;
            }
            return rendered;
        }

        private async Task<string?> PickPackZipAsync(string stem)
        {
            var picker = new FileSavePicker
            {
                SettingsIdentifier = "ExportDocument",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = stem + ".pack"
            };
            WinRT_InterOp.InitializeWithWindow(picker, this);
            picker.FileTypeChoices.Add(ExportFormats.FileTypeLabel(ExportFormat.Pack), new List<string> { ".zip" });
            var file = await picker.PickSaveFileAsync();
            return file?.Path;
        }

        /// <summary>A parent folder; the pack is written to <c>{parent}\{stem}.pack</c>.</summary>
        private async Task<string?> PickPackFolderAsync(string stem)
        {
            var parent = await PickBatchFolderAsync("ExportPortablePack");
            return parent == null ? null : Path.Combine(parent, stem + BatchExportService.PackFolderSuffix);
        }

        #endregion
    }
}
