using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace MermaidDiagramApp.Services
{
    public enum VisualDiffMode { Side, Overlay }

    /// <summary>Which change classes the diff view shows (hidden unchanged elements are dimmed, not removed).</summary>
    public sealed record VisualDiffFilter(bool Added = true, bool Removed = true, bool Modified = true, bool Unchanged = true)
    {
        public static VisualDiffFilter All { get; } = new();
    }

    /// <summary>
    /// v2.1 page payload for <c>enterDiagramDiff</c>/<c>updateDiagramDiff</c> (§2.6). It keeps every v1.6 key
    /// (<c>title</c>, <c>before{code,label}</c>, <c>after{code,label}</c>, <c>highlights</c> = exactly
    /// <see cref="MermaidDiagramDiffService.BuildHighlightPayload"/> plus <c>subgraphs</c>, <c>structural</c>,
    /// <c>diagramType</c>, <c>dimUnchanged</c>) and adds <c>mode</c>, <c>filter</c>, <c>overlay</c> (structural only)
    /// and <c>changes</c> for click-to-source. A payload without <c>mode</c> behaves like v1.6 in the page.
    /// Uses the default (HTML-safe) encoder so the JSON can be spliced into script.
    /// </summary>
    public static class VisualDiffPayloadBuilder
    {
        public static string ModeName(VisualDiffMode mode) => mode == VisualDiffMode.Overlay ? "overlay" : "side";

        public static bool TryParseMode(string? value, out VisualDiffMode mode)
        {
            mode = VisualDiffMode.Side;
            if (string.Equals(value, "side", StringComparison.Ordinal)) return true;
            if (string.Equals(value, "overlay", StringComparison.Ordinal)) { mode = VisualDiffMode.Overlay; return true; }
            return false;
        }

        public static string Build(StructuralDiagramDiff d, VisualDiffMode mode, VisualDiffFilter? filter, string title, string beforeLabel, string afterLabel,
                                   bool dimUnchanged = false)
        {
            if (d == null) throw new ArgumentNullException(nameof(d));
            filter ??= VisualDiffFilter.All;

            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("title", title ?? string.Empty);
                w.WriteStartObject("before");
                w.WriteString("code", d.BeforeCode);
                w.WriteString("label", beforeLabel ?? string.Empty);
                w.WriteEndObject();
                w.WriteStartObject("after");
                w.WriteString("code", d.AfterCode);
                w.WriteString("label", afterLabel ?? string.Empty);
                w.WriteEndObject();

                // highlights: the v1.6 object verbatim + subgraph statuses
                w.WritePropertyName("highlights");
                using (var legacy = JsonDocument.Parse(MermaidDiagramDiffService.BuildHighlightPayload(d.Legacy)))
                {
                    w.WriteStartObject();
                    foreach (var p in legacy.RootElement.EnumerateObject()) p.WriteTo(w);
                    w.WriteStartObject("subgraphs");
                    foreach (var c in d.Changes.Where(c => c.Kind == StructuralElementKind.Subgraph).OrderBy(c => c.Key, StringComparer.Ordinal))
                    {
                        w.WriteString(c.Key, MermaidDiagramDiffService.StatusName(c.Change));
                    }
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                w.WriteBoolean("structural", d.IsStructural);
                w.WriteString("diagramType", d.DiagramType);
                w.WriteBoolean("dimUnchanged", dimUnchanged);
                w.WriteString("mode", ModeName(mode));
                w.WriteStartObject("filter");
                w.WriteBoolean("added", filter.Added);
                w.WriteBoolean("removed", filter.Removed);
                w.WriteBoolean("modified", filter.Modified);
                w.WriteBoolean("unchanged", filter.Unchanged);
                w.WriteEndObject();

                var overlay = d.IsStructural ? DiffOverlaySourceBuilder.Build(d) : null;
                if (overlay == null)
                {
                    w.WriteNull("overlay");
                }
                else
                {
                    w.WriteStartObject("overlay");
                    w.WriteString("code", overlay.Code);
                    w.WriteStartObject("nodes");
                    foreach (var (k, v) in overlay.NodeStatus) w.WriteString(k, v);
                    w.WriteEndObject();
                    w.WriteStartArray("edges");
                    foreach (var e in overlay.EdgeStatus)
                    {
                        w.WriteStartObject();
                        w.WriteString("from", e.From);
                        w.WriteString("to", e.To);
                        w.WriteNumber("occ", e.Occ);
                        w.WriteString("status", e.Status);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteStartObject("subgraphs");
                    foreach (var (k, v) in overlay.SubgraphStatus) w.WriteString(k, v);
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                w.WriteStartArray("changes");
                foreach (var c in d.Changes)
                {
                    w.WriteStartObject();
                    w.WriteString("key", c.Key);
                    w.WriteString("kind", KindName(c.Kind));
                    w.WriteString("change", MermaidDiagramDiffService.StatusName(c.Change));
                    var line = c.Change == DiagramChangeKind.Removed ? c.BeforeLine : c.AfterLine ?? c.BeforeLine;
                    if (line is { } l) w.WriteNumber("line", l); else w.WriteNull("line");
                    w.WriteEndObject();
                }
                w.WriteEndArray();

                w.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>camelCase kind name: node, edge, subgraph, participant, message, classMember, erAttribute, state.</summary>
        public static string KindName(StructuralElementKind kind)
        {
            var name = kind.ToString();
            return char.ToLowerInvariant(name[0]) + name.Substring(1);
        }
    }
}
