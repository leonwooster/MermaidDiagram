using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services;

/// <summary>
/// <see cref="OpenApiModel"/> → Mermaid body lines (no header). Ids: <c>a1..</c> (actor/participants),
/// <c>g1..</c> (tag subgraphs), <c>e1..</c> (endpoints), <c>d1..</c> (schemas), <c>n1</c> (empty placeholder);
/// all match the drift canonical id class. Deterministic: ordinal sorting, InvariantCulture.
/// </summary>
public static class OpenApiMermaidEmitter
{
    public const int MaxSequenceOperations = 150;
    public const int MaxEndpointOperations = 500;
    public const int MaxNoteLength = 80;
    public const string UntaggedLabel = "API";

    /// <summary><c>sequenceDiagram</c>: Client actor, one participant per (first) tag, request/response per operation.</summary>
    public static IReadOnlyList<string> EmitSequence(OpenApiModel model, List<string> warnings)
    {
        var lines = new List<string> { "sequenceDiagram", "  actor a1 as Client" };
        var all = Ordered(model);
        if (all.Count == 0)
        {
            warnings.Add("No API operations found");
            return lines;
        }

        var ops = all.Take(MaxSequenceOperations).ToList();
        if (all.Count > MaxSequenceOperations)
        {
            warnings.Add("API sequence shows " + N(MaxSequenceOperations) + " of " + N(all.Count) + " operations");
        }

        var groups = ops.GroupBy(Tag, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        for (var i = 0; i < groups.Count; i++)
        {
            lines.Add("  participant a" + N(i + 2) + " as " + SequenceText(groups[i].Key));
        }

        for (var i = 0; i < groups.Count; i++)
        {
            var id = "a" + N(i + 2);
            lines.Add("  Note over a1," + id + ": " + SequenceText(groups[i].Key));
            foreach (var op in groups[i])
            {
                lines.Add("  a1->>+" + id + ": " + SequenceText(op.Method.ToUpperInvariant() + " " + op.Path));
                if (op.Summary != null) lines.Add("  Note over " + id + ": " + SequenceText(Truncate(op.Summary, MaxNoteLength)));
                lines.Add("  " + id + "-->>-a1: " + SequenceText(ResponseText(op)));
            }
        }

        return lines;
    }

    /// <summary><c>flowchart LR</c>: tag subgraphs with endpoint nodes, schema cylinders, response (<c>--&gt;</c>) and request-body (<c>-.-&gt;</c>) edges.</summary>
    public static IReadOnlyList<string> EmitEndpoints(OpenApiModel model, List<string> warnings)
    {
        var lines = new List<string> { "flowchart LR" };
        var all = Ordered(model);
        if (all.Count == 0)
        {
            warnings.Add("No API operations found");
            lines.Add("  n1[" + CodebaseMermaidEmitter.Quoted("No operations") + "]");
            return lines;
        }

        var ops = all.Take(MaxEndpointOperations).ToList();
        if (all.Count > MaxEndpointOperations)
        {
            warnings.Add("API endpoints show " + N(MaxEndpointOperations) + " of " + N(all.Count) + " operations");
        }

        // Untagged endpoints first (top level), then one subgraph per tag (ordinal).
        var untagged = ops.Where(o => o.Tags.Count == 0).ToList();
        var tagged = ops.Where(o => o.Tags.Count > 0)
            .GroupBy(o => o.Tags[0], StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        var emitOrder = new List<OpenApiOperation>(untagged);
        foreach (var g in tagged) emitOrder.AddRange(g);
        var endpointIds = new Dictionary<OpenApiOperation, string>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < emitOrder.Count; i++) endpointIds[emitOrder[i]] = "e" + N(i + 1);

        var schemaNames = emitOrder
            .SelectMany(o => o.Responses.Select(r => BaseSchema(r.Schema)).Append(BaseSchema(o.RequestSchema)))
            .Where(s => s != null)
            .Select(s => s!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();
        var schemaIds = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < schemaNames.Count; i++) schemaIds[schemaNames[i]] = "d" + N(i + 1);

        string EndpointLine(OpenApiOperation op) =>
            endpointIds[op] + "[" + CodebaseMermaidEmitter.Quoted(op.Method.ToUpperInvariant() + " " + op.Path) + "]";

        foreach (var op in untagged) lines.Add("  " + EndpointLine(op));
        for (var g = 0; g < tagged.Count; g++)
        {
            lines.Add("  subgraph g" + N(g + 1) + "[" + CodebaseMermaidEmitter.Quoted(tagged[g].Key) + "]");
            foreach (var op in tagged[g]) lines.Add("    " + EndpointLine(op));
            lines.Add("  end");
        }

        foreach (var name in schemaNames)
        {
            lines.Add("  " + schemaIds[name] + "[(" + CodebaseMermaidEmitter.Quoted(name) + ")]");
        }

        foreach (var op in emitOrder)
        {
            var e = endpointIds[op];
            var request = BaseSchema(op.RequestSchema);
            if (request != null) lines.Add("  " + schemaIds[request] + " -.-> " + e);
            var responseSchemas = op.Responses
                .Select(r => BaseSchema(r.Schema))
                .Where(s => s != null)
                .Select(s => s!)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => schemaNames.IndexOf(s));
            foreach (var name in responseSchemas) lines.Add("  " + e + " --> " + schemaIds[name]);
        }

        return lines;
    }

    // ------------------------------------------------------------------ helpers

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static int MethodRank(string method)
    {
        for (var i = 0; i < OpenApiModelReader.MethodOrder.Count; i++)
        {
            if (string.Equals(OpenApiModelReader.MethodOrder[i], method, StringComparison.OrdinalIgnoreCase)) return i;
        }

        return OpenApiModelReader.MethodOrder.Count;
    }

    private static List<OpenApiOperation> Ordered(OpenApiModel model) =>
        model.Operations
            .OrderBy(o => o.Path, StringComparer.Ordinal)
            .ThenBy(o => MethodRank(o.Method))
            .ThenBy(o => o.Method, StringComparer.Ordinal)
            .ToList();

    private static string Tag(OpenApiOperation op) => op.Tags.Count > 0 ? op.Tags[0] : UntaggedLabel;

    private static string ResponseText(OpenApiOperation op)
    {
        var response = op.Responses.FirstOrDefault(r => r.Status.StartsWith('2')) ?? op.Responses.FirstOrDefault();
        if (response == null) return "response";
        return response.Schema == null ? response.Status : response.Status + " " + response.Schema;
    }

    /// <summary>Schema node name: strips any trailing <c>[]</c>.</summary>
    private static string? BaseSchema(string? schema)
    {
        if (schema == null) return null;
        var s = schema;
        while (s.EndsWith("[]", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 2);
        s = s.Trim();
        return s.Length == 0 ? null : s;
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text.Substring(0, max - 3).TrimEnd() + "...";

    /// <summary>
    /// Text safe after <c>:</c> / <c>as</c> in a sequence diagram: the flowchart label escapes
    /// (# " &lt; &gt; backtick, line breaks) plus <c>;</c> (statement separator) as <c>#59;</c>.
    /// </summary>
    internal static string SequenceText(string text)
    {
        var escaped = string.Join("#59;", text.Split(';').Select(CodebaseMermaidEmitter.EscapeLabel)).Trim();
        return escaped.Length == 0 ? "-" : escaped;
    }
}
