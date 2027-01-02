using System.Text.Encodings.Web;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 engine JSON conventions: deterministic, indented, LF, no HTML escaping of
    /// non-ASCII text (reports are read by people), bounded reader depth.
    /// </summary>
    public static class EngineJson
    {
        public const int MaxReadDepth = 64;

        public static JsonWriterOptions WriterOptions(bool indented = true) => new()
        {
            Indented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            SkipValidation = false
        };

        public static JsonDocumentOptions DocumentOptions(int maxDepth = MaxReadDepth) => new()
        {
            MaxDepth = maxDepth,
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        /// <summary>CRLF → LF so indented output is byte-identical on every OS.</summary>
        public static string NormalizeNewlines(string json) => json.Replace("\r\n", "\n");
    }
}
