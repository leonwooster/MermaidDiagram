using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Outcome of one generic plugin host-service call (v2.0 §7.4): a JSON result, or a <see cref="PluginHostErrorCodes"/>
    /// code + user message. Same shape as <see cref="DrawioHostResponse"/>, which stays draw.io-only.
    /// </summary>
    internal sealed record PluginHostServiceResponse(bool Ok, JsonNode? Result, string? ErrorCode, string? Message)
    {
        public static PluginHostServiceResponse Success(JsonNode? result) => new(true, result, null, null);

        public static PluginHostServiceResponse Error(string code, string message) => new(false, null, code, message);
    }

    /// <summary>The host seam of <see cref="PlantUmlHostService"/> (implemented by a <c>MainWindow</c> partial in Pass 2; fakes in tests).</summary>
    internal interface IPlantUmlHostEnvironment
    {
        /// <summary>The active editor document; null when there is none.</summary>
        DrawioHostDocument? GetActiveDocument();
    }

    /// <summary>
    /// Host service <c>plantuml</c> (spec §7.4, C4, C21), reached through <c>host.invoke('plantuml', method, params)</c> after
    /// the <c>host.plantuml</c> permission check. Methods: <c>detect</c> and <c>import</c> take PlantUML text from the
    /// plugin; <c>export</c> converts diagram <c>diagramIndex</c> of the <b>active editor</b> only (a plugin can't inject
    /// source). Pure: no file system, no network, no UI. <see cref="Invoke(string?, JsonElement)"/> never throws.
    /// </summary>
    internal sealed class PlantUmlHostService
    {
        public const string ServiceName = "plantuml";

        public static readonly IReadOnlyList<string> Methods = new[] { "detect", "import", "export" };

        /// <summary>File extensions the bundled importer declares (<c>plantuml-interop/plugin.json</c>).</summary>
        public static readonly IReadOnlyList<string> Extensions = new[] { ".puml", ".plantuml", ".pu", ".iuml", ".wsd" };

        public const int MaxTextChars = PlantUmlLexer.MaxInputChars;

        public const int MaxFileNameChars = 260;

        public const int MaxDiagramIndex = 10_000;

        public const string NoDocumentMessage = "There is no document to export.";
        public const string UnknownMethodMessage = "Unknown PlantUML method.";
        public const string FailedMessage = "The PlantUML operation failed.";

        private readonly IPlantUmlHostEnvironment _environment;

        public PlantUmlHostService(IPlantUmlHostEnvironment environment)
        {
            _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        }

        /// <summary>Dispatches <paramref name="method"/>. Never throws.</summary>
        public PluginHostServiceResponse Invoke(string? method, JsonElement parameters)
        {
            if (method == null || !Methods.Contains(method, StringComparer.Ordinal))
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.UnknownMethod, UnknownMethodMessage);
            }
            if (parameters.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.InvalidParams, "Parameters must be an object.");
            }
            try
            {
                return method switch
                {
                    "detect" => Detect(parameters),
                    "import" => Import(parameters),
                    "export" => Export(parameters),
                    _ => PluginHostServiceResponse.Error(PluginHostErrorCodes.UnknownMethod, UnknownMethodMessage)
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.HostError, FailedMessage);
            }
        }

        /// <summary>Convenience overload for JSON text (tests, CLI).</summary>
        public PluginHostServiceResponse Invoke(string? method, string? parametersJson)
        {
            if (string.IsNullOrWhiteSpace(parametersJson)) return Invoke(method, default(JsonElement));
            try
            {
                using var document = JsonDocument.Parse(parametersJson, new JsonDocumentOptions { MaxDepth = 32 });
                return Invoke(method, document.RootElement.Clone());
            }
            catch (JsonException)
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.InvalidParams, "Parameters must be valid JSON.");
            }
        }

        #region Methods

        private static PluginHostServiceResponse Detect(JsonElement p)
        {
            if (!TryGetText(p, out var text, out var error)) return error!;
            var result = PlantUmlDetector.Detect(text);
            var kinds = new JsonArray();
            foreach (var kind in result.PageKinds) kinds.Add(PlantUmlDiagramKinds.Name(kind));
            return PluginHostServiceResponse.Success(new JsonObject
            {
                ["isPlantUml"] = result.IsPlantUml,
                ["kind"] = result.KindName,
                ["pageCount"] = result.PageCount,
                ["pageKinds"] = kinds,
                ["pageNames"] = Strings(result.PageNames),
                ["hasStartTag"] = result.HasStartTag
            });
        }

        private static PluginHostServiceResponse Import(JsonElement p)
        {
            if (!TryGetText(p, out var text, out var error)) return error!;
            var fileName = GetString(p, "fileName");
            if (Has(p, "fileName") && fileName == null && p.GetProperty("fileName").ValueKind != JsonValueKind.Null)
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.InvalidParams, "fileName must be a string.");
            }
            if (fileName != null && (fileName.Length > MaxFileNameChars || fileName.Any(char.IsControl)))
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.InvalidParams, "fileName is invalid.");
            }
            // "page" is the spec name (§7.4 "import {page}"); "pageIndex" matches the draw.io service
            var pageName = Has(p, "pageIndex") ? "pageIndex" : "page";
            if (!TryGetInt(p, pageName, 0, out var pageIndex) || pageIndex < 0 || pageIndex >= PlantUmlLexer.MaxPages)
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.InvalidParams, "page must be a page number.");
            }
            if (!TryGetBool(p, "allPages", out var allPages))
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.InvalidParams, "allPages must be a boolean.");
            }

            var result = PlantUmlToMermaidConverter.Convert(text, new PlantUmlImportOptions { PageIndex = pageIndex, AllPages = allPages });
            if (!result.Success) return PluginHostServiceResponse.Error(PluginHostErrorCodes.HostError, result.Error ?? PlantUmlToMermaidConverter.FailedMessage);
            return PluginHostServiceResponse.Success(new JsonObject
            {
                ["mermaid"] = result.Mermaid,
                ["diagramType"] = allPages ? "markdown" : PlantUmlDiagramKinds.MermaidType(result.Kind),
                ["kind"] = PlantUmlDiagramKinds.Name(result.Kind),
                ["pageCount"] = result.PageCount,
                ["pageIndex"] = result.PageIndex,
                ["pageNames"] = Strings(result.PageNames),
                ["suggestedName"] = SuggestImportName(fileName, allPages),
                ["warnings"] = Warnings(result.Warnings),
                ["warningCodes"] = WarningCodes(result.Warnings)
            });
        }

        private PluginHostServiceResponse Export(JsonElement p)
        {
            if (!TryGetInt(p, "diagramIndex", 0, out var index) || index < 0 || index > MaxDiagramIndex)
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.InvalidParams, "diagramIndex must be a non-negative integer.");
            }
            var document = _environment.GetActiveDocument();
            if (document == null) return PluginHostServiceResponse.Error(PluginHostErrorCodes.NotAllowed, NoDocumentMessage);
            if (document.Text != null && document.Text.Length > MermaidToPlantUmlConverter.MaxSourceChars)
            {
                return PluginHostServiceResponse.Error(PluginHostErrorCodes.TooLarge, MermaidToPlantUmlConverter.TooLargeMessage);
            }

            var result = MermaidToPlantUmlConverter.Convert(document.Text, document.IsMarkdown, index);
            if (!result.Success) return PluginHostServiceResponse.Error(PluginHostErrorCodes.HostError, result.Error ?? MermaidToPlantUmlConverter.FailedMessage);
            return PluginHostServiceResponse.Success(new JsonObject
            {
                ["content"] = result.PlantUml,
                ["diagramType"] = result.DiagramType,
                ["style"] = result.Style,
                ["warnings"] = Warnings(result.Warnings),
                ["warningCodes"] = WarningCodes(result.Warnings)
            });
        }

        #endregion

        #region Helpers

        /// <summary>True for file names the bundled importer claims by extension (case-insensitive).</summary>
        public static bool IsPlantUmlFileName(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            var name = fileName.Trim();
            return Extensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The new tab's name: <c>&lt;stem&gt;.mmd</c> (or <c>.md</c> when all pages are imported).</summary>
        public static string SuggestImportName(string? fileName, bool allPages)
        {
            var name = string.IsNullOrWhiteSpace(fileName) ? "diagram" : fileName.Replace('\\', '/').Split('/')[^1].Trim();
            foreach (var extension in Extensions.Concat(new[] { ".txt" }))
            {
                if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    name = name.Substring(0, name.Length - extension.Length);
                    break;
                }
            }
            name = new string(name.Select(c => char.IsControl(c) || c is '<' or '>' or ':' or '"' or '|' or '?' or '*' ? '_' : c).ToArray()).Trim(' ', '.');
            if (name.Length == 0) name = "diagram";
            return name + (allPages ? ".md" : ".mmd");
        }

        /// <summary>
        /// User-facing warning text: <c>Line N: message</c> when the warning has a line. The converters already prefix
        /// their messages, so the prefix is only added when it is missing.
        /// </summary>
        public static string FormatWarning(PlantUmlWarning warning)
        {
            if (warning.Line <= 0) return warning.Message;
            var prefix = "Line " + warning.Line.ToString(CultureInfo.InvariantCulture) + ": ";
            return warning.Message.StartsWith(prefix, StringComparison.Ordinal) ? warning.Message : prefix + warning.Message;
        }

        private static bool TryGetText(JsonElement p, out string text, out PluginHostServiceResponse? error)
        {
            error = null;
            text = GetString(p, "text") ?? string.Empty;
            if (!Has(p, "text") || p.GetProperty("text").ValueKind != JsonValueKind.String)
            {
                error = PluginHostServiceResponse.Error(PluginHostErrorCodes.InvalidParams, "text is required.");
                return false;
            }
            if (text.Length > MaxTextChars)
            {
                error = PluginHostServiceResponse.Error(PluginHostErrorCodes.TooLarge, PlantUmlLexer.TooLargeMessage);
                return false;
            }
            return true;
        }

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

        private static JsonArray Strings(IEnumerable<string> values)
        {
            var array = new JsonArray();
            foreach (var value in values) array.Add(value);
            return array;
        }

        private static JsonArray Warnings(IEnumerable<PlantUmlWarning> warnings) => Strings(warnings.Select(FormatWarning));

        private static JsonArray WarningCodes(IEnumerable<PlantUmlWarning> warnings) => Strings(warnings.Select(w => w.Code).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal));

        #endregion
    }
}
