using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>A document as the host sees it (the active editor tab or the bridge's tab).</summary>
    internal sealed record DrawioHostDocument(string TabId, string Text, bool IsMarkdown, string? FileName);

    /// <summary>
    /// The host seams of <see cref="DrawioHostService"/> (implemented by <c>MainWindow.Drawio.cs</c> in Pass 2; fakes in
    /// tests). Document writes go through <see cref="TryReplaceBlock"/>, which the host implements as one undoable
    /// <c>SourceEdit</c> after <c>MatchesExpected</c>.
    /// </summary>
    internal interface IDrawioHostEnvironment
    {
        /// <summary>The active editor document; null when there is none.</summary>
        DrawioHostDocument? GetActiveDocument();

        /// <summary>The document of <paramref name="tabId"/>; null when the tab is closed.</summary>
        DrawioHostDocument? GetDocument(string tabId);

        /// <summary><c>IAppStoragePaths.TempFolder</c> (absolute).</summary>
        string TempFolder { get; }

        bool TryWriteFile(string path, string content, out string? error);

        string? TryReadFile(string path);

        void DeleteFile(string path);

        DrawioLaunchResult LaunchDesktop(string path);

        bool LaunchWeb(Uri uri);

        bool CopyText(string text);

        /// <summary>Replaces diagram <paramref name="diagramIndex"/> of the tab when its text still equals <paramref name="expectedBlockText"/> (one undo step).</summary>
        bool TryReplaceBlock(string tabId, int diagramIndex, string expectedBlockText, string newBlockText, out string? message);

        /// <summary>Opens a new untitled tab (never saved automatically).</summary>
        void OpenNewTab(string fileName, string text, string infoMessage);

        void StartWatching(string path);

        void StopWatching();
    }

    /// <summary>Outcome of one host-service call: a JSON result or an error code + user message.</summary>
    internal sealed record DrawioHostResponse(bool Ok, JsonNode? Result, string? ErrorCode, string? Message)
    {
        public static DrawioHostResponse Success(JsonNode? result) => new(true, result, null, null);

        public static DrawioHostResponse Error(string code, string message) => new(false, null, code, message);
    }

    /// <summary>
    /// Host service <c>drawio</c> (spec §5.7), reached through <c>host.invoke('drawio', method, params)</c> after the
    /// permission check: validates params (types, enums, caps), exports from the <b>active editor</b> only (a plugin can't
    /// inject source), imports text, sniffs files, and drives the draw.io Desktop bridge through
    /// <see cref="DrawioBridgeSession"/> (export → temp file → launch → watch → re-import as one undoable edit).
    /// </summary>
    internal sealed class DrawioHostService
    {
        public const string ServiceName = "drawio";

        public static readonly IReadOnlyList<string> Methods = new[]
        {
            "export", "import", "detect", "openInDesktop", "openInWeb", "bridgeStatus", "reimport", "stopBridge"
        };

        public static readonly IReadOnlyList<string> Formats = new[] { "drawio", "drawio-svg", "xml" };

        /// <summary>Text params (<c>svg</c>, layout JSON) cap (spec §8.2).</summary>
        public const int MaxTextParamChars = 2 * 1024 * 1024;

        public const int MaxImportChars = DrawioXmlReader.MaxInputChars;

        public const int MaxFileNameChars = 260;

        public const string InvalidParams = "invalid-params";
        public const string NoDocument = "no-document";
        public const string Failed = "failed";
        public const string UnknownMethod = "unknown-method";

        public const string NoBridgeMessage = "No draw.io bridge is active.";
        public const string ReimportedMessage = "Re-imported from draw.io.";

        private readonly DrawioInteropService _interop;
        private readonly IDrawioHostEnvironment _environment;
        private bool _bridgeIsMarkdown;

        public DrawioHostService(DrawioInteropService interop, IDrawioHostEnvironment environment)
        {
            _interop = interop ?? throw new ArgumentNullException(nameof(interop));
            _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        }

        public DrawioBridgeSession Bridge { get; } = new();

        /// <summary>Dispatches <paramref name="method"/>. Never throws.</summary>
        public DrawioHostResponse Invoke(string? method, JsonElement parameters)
        {
            if (method == null || !Methods.Contains(method, StringComparer.Ordinal)) return DrawioHostResponse.Error(UnknownMethod, "Unknown draw.io method.");
            if (parameters.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
            {
                return DrawioHostResponse.Error(InvalidParams, "Parameters must be an object.");
            }
            try
            {
                return method switch
                {
                    "export" => Export(parameters),
                    "import" => Import(parameters),
                    "detect" => Detect(parameters),
                    "openInDesktop" => OpenInDesktop(parameters),
                    "openInWeb" => OpenInWeb(parameters),
                    "bridgeStatus" => BridgeStatus(),
                    "reimport" => Reimport(),
                    "stopBridge" => StopBridge(),
                    _ => DrawioHostResponse.Error(UnknownMethod, "Unknown draw.io method.")
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return DrawioHostResponse.Error(Failed, "The draw.io operation failed.");
            }
        }

        /// <summary>Convenience overload for JSON text (tests, CLI).</summary>
        public DrawioHostResponse Invoke(string? method, string? parametersJson)
        {
            if (string.IsNullOrWhiteSpace(parametersJson)) return Invoke(method, default(JsonElement));
            try
            {
                using var document = JsonDocument.Parse(parametersJson, new JsonDocumentOptions { MaxDepth = 32 });
                return Invoke(method, document.RootElement.Clone());
            }
            catch (JsonException)
            {
                return DrawioHostResponse.Error(InvalidParams, "Parameters must be valid JSON.");
            }
        }

        #region Methods

        private DrawioHostResponse Export(JsonElement p)
        {
            if (!TryGetDiagramIndex(p, out var index, out var error)) return error!;
            var format = GetString(p, "format") ?? "drawio";
            if (!Formats.Contains(format, StringComparer.Ordinal)) return DrawioHostResponse.Error(InvalidParams, "format must be drawio, drawio-svg or xml.");
            if (!TryGetBool(p, "compressed", out var compressed)) return DrawioHostResponse.Error(InvalidParams, "compressed must be a boolean.");
            var svg = GetString(p, "svg");
            if (Has(p, "svg") && svg == null && p.GetProperty("svg").ValueKind != JsonValueKind.Null) return DrawioHostResponse.Error(InvalidParams, "svg must be a string.");
            if (svg != null && svg.Length > MaxTextParamChars) return DrawioHostResponse.Error(InvalidParams, "svg is too large.");
            if (!TryGetLayout(p, out var layout)) return DrawioHostResponse.Error(InvalidParams, "layout is invalid.");

            var document = _environment.GetActiveDocument();
            if (document == null) return DrawioHostResponse.Error(NoDocument, "There is no document to export.");
            var result = _interop.Export(document.Text, document.IsMarkdown, index, layout, svg,
                new DrawioExportOptions { Format = format, Compressed = compressed });
            if (!result.Success) return DrawioHostResponse.Error(Failed, result.Error ?? MermaidToDrawioConverter.FailedMessage);
            return DrawioHostResponse.Success(new JsonObject
            {
                ["content"] = result.Content,
                ["warnings"] = Warnings(result.Warnings),
                ["shapes"] = result.Shapes,
                ["connectors"] = result.Connectors
            });
        }

        private DrawioHostResponse Import(JsonElement p)
        {
            var text = GetString(p, "text");
            if (text == null) return DrawioHostResponse.Error(InvalidParams, "text is required.");
            if (text.Length > MaxImportChars) return DrawioHostResponse.Error(InvalidParams, DrawioInteropService.TooLargeMessage);
            var fileName = GetString(p, "fileName");
            if (fileName != null && (fileName.Length > MaxFileNameChars || fileName.Any(char.IsControl))) return DrawioHostResponse.Error(InvalidParams, "fileName is invalid.");
            if (!TryGetInt(p, "pageIndex", 0, out var pageIndex) || pageIndex < 0 || pageIndex >= DrawioXmlReader.MaxPages)
            {
                return DrawioHostResponse.Error(InvalidParams, "pageIndex must be a page number.");
            }
            if (!TryGetBool(p, "allPages", out var allPages)) return DrawioHostResponse.Error(InvalidParams, "allPages must be a boolean.");

            var result = _interop.Import(text, fileName, new DrawioImportOptions { PageIndex = pageIndex, AllPages = allPages });
            if (!result.Success) return DrawioHostResponse.Error(Failed, result.Error ?? DrawioXmlReader.DamagedMessage);
            var names = new JsonArray();
            foreach (var name in result.PageNames) names.Add(name);
            return DrawioHostResponse.Success(new JsonObject
            {
                ["mermaid"] = result.Mermaid,
                ["diagramType"] = allPages ? "markdown" : DrawioTypeDetector.TypeName(result.Kind),
                ["pageCount"] = result.PageCount,
                ["pageNames"] = names,
                ["usedRoundTripSource"] = result.UsedRoundTripSource,
                ["warnings"] = Warnings(result.Warnings)
            });
        }

        private DrawioHostResponse Detect(JsonElement p)
        {
            var text = GetString(p, "text");
            if (text == null) return DrawioHostResponse.Error(InvalidParams, "text is required.");
            if (text.Length > MaxImportChars) return DrawioHostResponse.Error(InvalidParams, DrawioInteropService.TooLargeMessage);
            var result = _interop.Detect(text);
            return DrawioHostResponse.Success(new JsonObject
            {
                ["isDrawio"] = result.IsDrawio,
                ["kind"] = result.KindName,
                ["pageCount"] = result.PageCount
            });
        }

        private DrawioHostResponse OpenInDesktop(JsonElement p)
        {
            if (!TryGetDiagramIndex(p, out var index, out var error)) return error!;
            var document = _environment.GetActiveDocument();
            if (document == null) return DrawioHostResponse.Error(NoDocument, "There is no document to open in draw.io.");
            var block = DrawioInteropService.GetBlockText(document.Text, document.IsMarkdown, index);
            if (block == null) return DrawioHostResponse.Error(InvalidParams, "There is no diagram at that index.");
            var export = _interop.Export(document.Text, document.IsMarkdown, index);
            if (!export.Success) return DrawioHostResponse.Error(Failed, export.Error ?? MermaidToDrawioConverter.FailedMessage);

            StopBridge();
            var stem = DrawioBridgeSession.DefaultExportStem(document.FileName, index);
            string path;
            try
            {
                path = DrawioBridgeSession.BuildTempPath(_environment.TempFolder, document.TabId, stem);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return DrawioHostResponse.Error(Failed, "The draw.io temp folder isn't available.");
            }
            if (!_environment.TryWriteFile(path, export.Content, out var writeError))
            {
                return DrawioHostResponse.Error(Failed, writeError ?? "The draw.io file couldn't be written.");
            }

            Bridge.Start(document.TabId, index, block, path, stem);
            _bridgeIsMarkdown = document.IsMarkdown;
            _environment.StartWatching(path);
            var launch = _environment.LaunchDesktop(path);
            return DrawioHostResponse.Success(new JsonObject
            {
                ["launched"] = launch.Outcome == DrawioLaunchOutcome.Launched,
                ["path"] = path,
                ["message"] = launch.Message
            });
        }

        private DrawioHostResponse OpenInWeb(JsonElement p)
        {
            if (!TryGetDiagramIndex(p, out var index, out var error)) return error!;
            var document = _environment.GetActiveDocument();
            if (document == null) return DrawioHostResponse.Error(NoDocument, "There is no document to open in draw.io.");
            var export = _interop.Export(document.Text, document.IsMarkdown, index);
            if (!export.Success) return DrawioHostResponse.Error(Failed, export.Error ?? MermaidToDrawioConverter.FailedMessage);

            var link = DrawioWebLink.Build(export.Xml);
            if (link != null && DrawioWebLink.IsAllowed(link))
            {
                return DrawioHostResponse.Success(new JsonObject { ["launched"] = _environment.LaunchWeb(link), ["copiedToClipboard"] = false });
            }
            var copied = _environment.CopyText(export.Xml);
            var launched = _environment.LaunchWeb(DrawioWebLink.BaseUri);
            return DrawioHostResponse.Success(new JsonObject
            {
                ["launched"] = launched,
                ["copiedToClipboard"] = copied,
                ["message"] = copied ? DrawioWebLink.ClipboardMessage : "The diagram couldn't be copied."
            });
        }

        private DrawioHostResponse BridgeStatus()
        {
            var result = new JsonObject { ["active"] = Bridge.IsActive, ["changed"] = Bridge.HasChanges };
            if (Bridge.IsActive && Bridge.TempFilePath != null) result["fileName"] = System.IO.Path.GetFileName(Bridge.TempFilePath);
            return DrawioHostResponse.Success(result);
        }

        private DrawioHostResponse Reimport()
        {
            if (!Bridge.IsActive || Bridge.TabId == null || Bridge.TempFilePath == null)
            {
                return DrawioHostResponse.Success(new JsonObject { ["applied"] = false, ["message"] = NoBridgeMessage });
            }
            var imported = ReadBridgeFile(out var readError);
            if (imported == null) return DrawioHostResponse.Success(new JsonObject { ["applied"] = false, ["message"] = readError });

            var document = _environment.GetDocument(Bridge.TabId);
            var current = document == null ? null : DrawioInteropService.GetBlockText(document.Text, document.IsMarkdown, Bridge.DiagramIndex);
            switch (Bridge.DecideReimport(document != null, current))
            {
                case DrawioReimportDecision.ReplaceBlock:
                    if (_environment.TryReplaceBlock(Bridge.TabId, Bridge.DiagramIndex, Bridge.CapturedBlockText!, imported, out var message))
                    {
                        Bridge.OnReimported(imported);
                        return DrawioHostResponse.Success(new JsonObject { ["applied"] = true, ["message"] = ReimportedMessage });
                    }
                    return DrawioHostResponse.Success(new JsonObject { ["applied"] = false, ["conflict"] = true, ["message"] = message ?? DrawioBridgeSession.BlockChangedMessage });
                case DrawioReimportDecision.TabClosedImportAsNewTab:
                    OpenBridgeResultInNewTab(imported);
                    return DrawioHostResponse.Success(new JsonObject { ["applied"] = true, ["newTab"] = true, ["message"] = "The original tab is closed; opened the diagram in a new tab." });
                default:
                    return DrawioHostResponse.Success(new JsonObject { ["applied"] = false, ["conflict"] = true, ["message"] = DrawioBridgeSession.BlockChangedMessage });
            }
        }

        private DrawioHostResponse StopBridge()
        {
            var path = Bridge.Stop();
            if (path != null)
            {
                _environment.StopWatching();
                _environment.DeleteFile(path);
            }
            return DrawioHostResponse.Success(null);
        }

        #endregion

        #region Host-side helpers (not plugin methods)

        /// <summary>The "Import as new tab" answer to the conflict prompt. False when no bridge is active or the file can't be read.</summary>
        public bool ReimportAsNewTab(out string message)
        {
            if (!Bridge.IsActive)
            {
                message = NoBridgeMessage;
                return false;
            }
            var imported = ReadBridgeFile(out var readError);
            if (imported == null)
            {
                message = readError ?? DrawioXmlReader.DamagedMessage;
                return false;
            }
            OpenBridgeResultInNewTab(imported);
            message = "Opened the draw.io diagram in a new tab.";
            return true;
        }

        /// <summary>File-watcher callback (debounced by <see cref="DrawioBridgeSession.ShouldNotify"/>).</summary>
        public void OnBridgeFileChanged(DateTime utcNow) => Bridge.OnFileChanged(utcNow);

        /// <summary>Timer tick: true once when the bridge bar should switch to "draw.io saved changes".</summary>
        public bool PollBridge(DateTime utcNow) => Bridge.ShouldNotify(utcNow);

        /// <summary>Closing a tab ends its bridge (and deletes the temp file).</summary>
        public void OnTabClosed(string tabId)
        {
            if (Bridge.BelongsTo(tabId)) StopBridge();
        }

        private string? ReadBridgeFile(out string? error)
        {
            error = null;
            var text = _environment.TryReadFile(Bridge.TempFilePath!);
            if (text == null)
            {
                error = "The draw.io file couldn't be read.";
                return null;
            }
            var result = _interop.Import(text, Bridge.TempFilePath, new DrawioImportOptions());
            if (!result.Success)
            {
                error = result.Error;
                return null;
            }
            return result.Mermaid.TrimEnd('\n');
        }

        private void OpenBridgeResultInNewTab(string mermaid)
        {
            var name = DrawioInteropService.SuggestImportName(Bridge.TempFilePath, allPages: false);
            var text = _bridgeIsMarkdown ? "```mermaid\n" + mermaid + "\n```\n" : mermaid + "\n";
            _environment.OpenNewTab(_bridgeIsMarkdown ? System.IO.Path.ChangeExtension(name, ".md") : name, text, "Imported from draw.io. Save to keep it.");
        }

        #endregion

        #region Param readers

        private static bool Has(JsonElement p, string name) => p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out _);

        private static string? GetString(JsonElement p, string name) =>
            p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static bool TryGetBool(JsonElement p, string name, out bool value)
        {
            value = false;
            if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return true;
            if (v.ValueKind == JsonValueKind.True) { value = true; return true; }
            return v.ValueKind == JsonValueKind.False;
        }

        private static bool TryGetInt(JsonElement p, string name, int fallback, out int value)
        {
            value = fallback;
            if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return true;
            return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out value);
        }

        private static bool TryGetDiagramIndex(JsonElement p, out int index, out DrawioHostResponse? error)
        {
            error = null;
            if (!TryGetInt(p, "diagramIndex", 0, out index) || index < 0 || index > 10_000)
            {
                error = DrawioHostResponse.Error(InvalidParams, "diagramIndex must be a non-negative integer.");
                return false;
            }
            return true;
        }

        /// <summary>The <c>layout</c> param: absent/null → no hint; an object (or JSON string) → parsed hint; anything else invalid.</summary>
        private static bool TryGetLayout(JsonElement p, out DrawioLayoutHint? layout)
        {
            layout = null;
            if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("layout", out var v) || v.ValueKind == JsonValueKind.Null) return true;
            var json = v.ValueKind switch
            {
                JsonValueKind.Object => v.GetRawText(),
                JsonValueKind.String => v.GetString(),
                _ => null
            };
            if (json == null || json.Length > DrawioLayoutHint.MaxJsonChars) return false;
            return DrawioLayoutHint.TryParse(json, out layout);
        }

        private static JsonArray Warnings(IEnumerable<DrawioWarning> warnings)
        {
            var array = new JsonArray();
            foreach (var warning in warnings) array.Add(warning.Message);
            return array;
        }

        #endregion
    }
}
