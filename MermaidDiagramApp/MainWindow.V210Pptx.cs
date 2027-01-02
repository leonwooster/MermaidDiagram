// MainWindow.V210Pptx.cs
// v2.1 walkthrough → native PowerPoint (spec §5.2): File > Export > Walkthrough as PowerPoint… and the toolbar item
// open WalkthroughExportDialog with "PowerPoint (.pptx)" (radio index 2). Each step's frame comes from
// window.getWalkthroughFrameSvg (Promise retry in GetWalkthroughFrameJsonAsync), is rasterized with
// IDiagramExportService, and WalkthroughPptxPlanner + PptxDeckBuilderService (pure ZipArchive writer) build the deck:
// title slide, optional intro, one slide per step with the PNG (+ sanitized SVG blip), a callout at the spotlight box
// ("focus" key of the frame JSON), an "n / N" badge and the step notes as speaker notes. No Office COM, no network.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;
using MermaidDiagramApp.Services.Logging;

namespace MermaidDiagramApp
{
    public sealed partial class MainWindow
    {
        #region v2.1 Walkthrough PowerPoint

        private void ExportWalkthroughPptx_Click(object sender, RoutedEventArgs e) => _ = ExportWalkthroughPptxAsync();

        /// <summary>Palette <c>File.ExportWalkthroughPptx</c>: the walkthrough export dialog with PowerPoint preselected.</summary>
        internal Task ExportWalkthroughPptxAsync() => ShowWalkthroughExportDialogAsync(2);

        private async Task<string?> PickWalkthroughPptxPathAsync(WalkthroughDocument document)
        {
            var documentPath = _tabService.ActiveTab?.FilePath;
            var suggested = WalkthroughPptxPlanner.SuggestFileName(string.IsNullOrEmpty(documentPath) ? "diagram" : documentPath, document.DiagramIndex);
            var picker = new FileSavePicker
            {
                SettingsIdentifier = "ExportWalkthroughPptx",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = Path.GetFileNameWithoutExtension(suggested)
            };
            WinRT_InterOp.InitializeWithWindow(picker, this);
            picker.FileTypeChoices.Add("PowerPoint presentation", new List<string> { ".pptx" });
            var file = await picker.PickSaveFileAsync();
            return file?.Path;
        }

        private async Task RunWalkthroughPptxExportAsync(WalkthroughDocument document, string diagramSource, string path, int scale, bool includeNotes, bool dark)
        {
            var total = document.Steps.Count;
            BeginWalkthroughExport(indeterminate: false, $"Rendering {total} step(s)…");
            var token = _walkthroughExportCts?.Token ?? CancellationToken.None;
            var frames = new List<WalkthroughPptxFrame>();
            try
            {
                await EnsureAllDiagramsRenderedAsync();
                var theme = dark ? "dark" : "light";
                var preset = CurrentPreviewThemeConfig;
                var payload = WalkthroughController.BuildEnterPayloadJson(document, diagramSource, theme, preset.IsDefaultTheme ? null : preset, notesVisible: false);
                WalkthroughExportProgressBar.Maximum = System.Math.Max(1, total + 1);

                for (var i = 0; i < total; i++)
                {
                    token.ThrowIfCancellationRequested();
                    WalkthroughExportStatusText.Text = $"Step {i + 1} of {total}: {document.Steps[i].Title}";
                    var frameJson = await GetWalkthroughFrameJsonAsync(i, payload, token);
                    var frame = ReadPptxFrame(frameJson, out var frameWidth);
                    if (frame.Svg == null)
                    {
                        _logger.LogWarning($"Walkthrough PPTX: step {i + 1} frame not rendered");
                        WalkthroughExportProgressBar.Value = i + 1;
                        continue; // the planner emits a fallback slide for a missing frame
                    }

                    var png = await _diagramExportService.RasterizeSvgToPngAsync(frame.Svg, scale, DiagramExportBackgroundHex);
                    if (png.Length == 0 || !PngInfo.TryReadSize(png, out var pixelWidth, out var pixelHeight)) continue;

                    // Focus box: frame (SVG) units → PNG pixels
                    PptxFocusBox? focus = null;
                    if (frame.Focus is { } f && frameWidth > 0)
                    {
                        var k = pixelWidth / frameWidth;
                        focus = new PptxFocusBox(f.X * k, f.Y * k, f.Width * k, f.Height * k);
                    }
                    var sanitized = SvgSanitizer.Sanitize(frame.Svg, SvgSanitizeProfile.Snapshot);
                    frames.Add(new WalkthroughPptxFrame(i, png, pixelWidth, pixelHeight, sanitized.Success ? sanitized.Svg : null, focus));
                    WalkthroughExportProgressBar.Value = i + 1;
                }

                WalkthroughExportStatusText.Text = "Building the presentation…";
                var planDocument = includeNotes
                    ? document
                    : document with { IntroNotes = null, Steps = document.Steps.Select(s => s with { Notes = null }).ToList() };
                var relative = Path.GetFileName(_tabService.ActiveTab?.FilePath ?? path);
                var options = new WalkthroughPptxOptions(null, null, Theme: dark ? PptxThemeStyle.Dark : PptxThemeStyle.Light)
                {
                    DocumentRelativePath = relative,
                    AppVersion = AppVersionInfo.GetInstalledVersion()
                };
                var bytes = await Task.Run(() =>
                {
                    var deck = WalkthroughPptxPlanner.Plan(planDocument, diagramSource, frames, options, out var deckOptions, out var warnings);
                    foreach (var warning in warnings) _logger.LogDebug($"Walkthrough PPTX: {warning}");
                    return PptxDeckBuilderService.Build(deck, deckOptions);
                }, token);
                await WriteFileAtomicAsync(path, bytes, token);
                WalkthroughExportProgressBar.Value = total + 1;
                var missing = total - frames.Count;
                WalkthroughExportStatusText.Text = $"Saved {Path.GetFileName(path)} ({total} step(s)"
                    + (missing > 0 ? $", {missing} frame(s) couldn't be rendered" : string.Empty) + ").";
                _logger.LogInformation($"Walkthrough PPTX exported: {total} step(s), {frames.Count} frame(s), {bytes.Length} bytes");
            }
            catch (OperationCanceledException)
            {
                WalkthroughExportStatusText.Text = "Export cancelled.";
            }
            catch (Exception ex)
            {
                _logger.LogError($"Walkthrough PPTX export failed: {ex.GetType().Name}", ex);
                WalkthroughExportStatusText.Text = "The PowerPoint deck couldn't be exported.";
            }
            finally
            {
                EndWalkthroughExport();
            }
        }

        private sealed record PptxFrameInfo(string? Svg, PptxFocusBox? Focus);

        /// <summary>Reads <c>{svg, width, height, focus:{x,y,width,height}}</c> (focus is the v2.1 additive key).</summary>
        private static PptxFrameInfo ReadPptxFrame(string? frameJson, out double frameWidth)
        {
            frameWidth = 0;
            var svg = ReadFrameSvg(frameJson);
            if (svg == null || string.IsNullOrWhiteSpace(frameJson) || frameJson.TrimStart().StartsWith("<", StringComparison.Ordinal))
            {
                return new PptxFrameInfo(svg, null);
            }
            try
            {
                using var doc = JsonDocument.Parse(frameJson);
                var root = doc.RootElement;
                if (root.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number) frameWidth = w.GetDouble();
                PptxFocusBox? focus = null;
                if (root.TryGetProperty("focus", out var f) && f.ValueKind == JsonValueKind.Object
                    && TryNumber(f, "x", out var x) && TryNumber(f, "y", out var y) && TryNumber(f, "width", out var fw) && TryNumber(f, "height", out var fh)
                    && fw > 0 && fh > 0)
                {
                    focus = new PptxFocusBox(x, y, fw, fh);
                }
                return new PptxFrameInfo(svg, focus);
            }
            catch (JsonException)
            {
                return new PptxFrameInfo(svg, null);
            }

            static bool TryNumber(JsonElement e, string name, out double value)
            {
                value = 0;
                return e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out value) && double.IsFinite(value);
            }
        }

        #endregion
    }
}
