// MainWindow.SlideDeckExport.cs
// Partial class for MainWindow containing File > Export Slide Deck (HTML)… and the toolbar Export
// flyout's Slide Deck (HTML)…: the active document is split into slides (SlideSplitter, the same
// rules as Presentation Mode) and written as one self-contained offline {stem}.deck.html by
// SlideDeckHtmlBuilder, in the active Theme Studio preset's export variant. Diagrams are
// pre-rendered to SVG in the preview's renderer; any that fail fall back to the inlined
// mermaid.min.js, so the deck still renders offline.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Export;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region Export Slide Deck (HTML)

        private async void ExportSlideDeck_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ExportSlideDeckAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Slide deck export failed: {ex.Message}", ex);
                await ShowMessageAsync("Export Failed", $"The slide deck export failed:\n{ex.Message}");
            }
        }

        private async Task ExportSlideDeckAsync()
        {
            if (_isExporting || _isBatchExporting)
            {
                ShowStatusNote("An export is already running");
                return;
            }

            SyncEditorToActiveTab();
            var text = CodeEditor.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                await ShowMessageAsync("Export Slide Deck", "There is nothing to export: the document is empty.");
                return;
            }

            var deck = SlideSplitter.Split(text, _currentContentType);
            if (deck.IsEmpty)
            {
                await ShowMessageAsync("Export Slide Deck", "There is nothing to export: the document has no slides.");
                return;
            }

            var file = await PickSlideDeckFileAsync();
            if (file == null) return;

            _isExporting = true;
            try
            {
                var theme = CurrentExportThemeConfig;
                var svgs = await PreRenderDeckDiagramsAsync(deck, theme);
                var mermaidScriptPath = BatchExportHost.ResolveMermaidScriptPath(_mermaidLocation?.ScriptPath);
                var mermaidScript = await Task.Run(() => BatchExportHost.LoadMermaidScript(mermaidScriptPath));
                var documentFolder = string.IsNullOrEmpty(_tabService.ActiveTab?.FilePath) ? null : Path.GetDirectoryName(_tabService.ActiveTab!.FilePath);

                var html = await Task.Run(() => SlideDeckHtmlBuilder.Build(deck, new SlideDeckOptions
                {
                    Title = deck.Title ?? Path.GetFileNameWithoutExtension(_tabService.ActiveTab?.FileName),
                    Theme = theme,
                    RenderedSvgs = svgs,
                    MermaidScript = mermaidScript,
                    LoadLocalImage = path => LoadImageForEmbedding(ResolveDeckImagePath(documentFolder, path))
                }));

                await FileIO.WriteTextAsync(file, html, Windows.Storage.Streams.UnicodeEncoding.Utf8);
                _logger.LogInformation($"Slide deck exported to {file.Path}: {deck.Count} slide(s), {svgs.Count} pre-rendered diagram(s)");
                ShowStatusNote($"Exported to {file.Name}", folderToOpen: Path.GetDirectoryName(file.Path));
            }
            finally
            {
                _isExporting = false;
            }
        }

        private async Task<StorageFile?> PickSlideDeckFileAsync()
        {
            var savePicker = new FileSavePicker
            {
                SettingsIdentifier = "ExportDocument",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            WinRT_InterOp.InitializeWithWindow(savePicker, this);
            savePicker.FileTypeChoices.Add(ExportFormats.FileTypeLabel(ExportFormat.Deck), new List<string> { ExportFormats.Extension(ExportFormat.Deck) });
            savePicker.SuggestedFileName = Path.GetFileNameWithoutExtension(SlideDeckHtmlBuilder.GetSuggestedFileName(_tabService.ActiveTab?.FilePath));
            return await savePicker.PickSaveFileAsync();
        }

        /// <summary>
        /// Renders every Mermaid diagram of the deck (document order = the builder's ordinal) to SVG with
        /// the export preset. Diagrams that fail are left out and render client-side in the deck.
        /// </summary>
        private async Task<IReadOnlyDictionary<int, string>> PreRenderDeckDiagramsAsync(SlideDeck deck, MermaidThemeConfig theme)
        {
            var svgs = new Dictionary<int, string>();
            if (!_isWebViewReady || PreviewBrowser?.CoreWebView2 == null) return svgs;

            var codes = deck.Slides
                .SelectMany(slide => MarkdownFenceScanner.Scan(slide.Markdown).Where(block => block.IsMermaid).Select(block => block.Content))
                .ToList();
            if (codes.Count != deck.Slides.Sum(s => s.DiagramCount))
            {
                // Ordinals would not line up with the builder's: let the deck render them itself
                _logger.LogWarning("Slide deck diagrams could not be matched; using client-side rendering");
                return svgs;
            }

            var previousTheme = _batchExportTheme;
            _batchExportTheme = theme;
            try
            {
                for (var i = 0; i < codes.Count; i++)
                {
                    try
                    {
                        var svg = await RenderBatchSvgWithPreviewAsync(codes[i], CancellationToken.None);
                        if (!string.IsNullOrWhiteSpace(svg)) svgs[i] = svg;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug($"Slide deck diagram {i + 1} not pre-rendered: {ex.Message}");
                    }
                }
            }
            finally
            {
                _batchExportTheme = previousTheme;
            }
            return svgs;
        }

        /// <summary>Image paths in the Markdown are relative to the document's folder.</summary>
        private static string ResolveDeckImagePath(string? documentFolder, string path)
        {
            try
            {
                if (string.IsNullOrEmpty(documentFolder) || Path.IsPathRooted(path)) return path;
                return Path.GetFullPath(Path.Combine(documentFolder, Uri.UnescapeDataString(path)));
            }
            catch (Exception)
            {
                return path;
            }
        }

        #endregion
    }
}
