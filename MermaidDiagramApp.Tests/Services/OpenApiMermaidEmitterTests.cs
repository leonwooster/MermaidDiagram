using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>OpenApiMermaidEmitter: exact snapshots, escaping, caps and canonical ids.</summary>
public class OpenApiMermaidEmitterTests
{
    private static readonly Regex CanonicalId = new(@"^(?:[acmgfdexn]\d+|root)$");

    private static OpenApiOperation Op(string method, string path, string? tag = null, string? summary = null, string? request = null, params OpenApiResponse[] responses) =>
        new(method, path, null, summary, tag == null ? System.Array.Empty<string>() : new[] { tag }, request, responses);

    private static OpenApiModel Model(params OpenApiOperation[] ops) =>
        new("Test", "1", System.Array.Empty<string>(), ops, System.Array.Empty<string>());

    private static string Seq(OpenApiModel m, List<string>? w = null) => string.Join("\n", OpenApiMermaidEmitter.EmitSequence(m, w ?? new List<string>()));

    private static string Ep(OpenApiModel m, List<string>? w = null) => string.Join("\n", OpenApiMermaidEmitter.EmitEndpoints(m, w ?? new List<string>()));

    // ------------------------------------------------------------------ snapshots

    [Fact]
    public void Sequence_PetStore_Snapshot()
    {
        var warnings = new List<string>();
        var text = Seq(OpenApiModelReaderTests.PetStore(), warnings);
        Assert.Equal(
            """
            sequenceDiagram
              actor a1 as Client
              participant a2 as API
              participant a3 as pets
              participant a4 as store
              Note over a1,a2: API
              a1->>+a2: GET /health
              a2-->>-a1: 200
              Note over a1,a3: pets
              a1->>+a3: GET /pets
              Note over a3: List pets
              a3-->>-a1: 200 Pet[]
              a1->>+a3: POST /pets
              Note over a3: Create a pet
              a3-->>-a1: 201 Pet
              a1->>+a3: GET /pets/{id}
              Note over a3: Get a pet by id
              a3-->>-a1: 200 Pet
              a1->>+a3: DELETE /pets/{id}
              a3-->>-a1: 204
              Note over a1,a4: store
              a1->>+a4: POST /orders
              a4-->>-a1: 200 Order
            """.Replace("\r\n", "\n"),
            text);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Endpoints_PetStore_Snapshot()
    {
        var warnings = new List<string>();
        var text = Ep(OpenApiModelReaderTests.PetStore(), warnings);
        Assert.Equal(
            """
            flowchart LR
              e1["GET /health"]
              subgraph g1["pets"]
                e2["GET /pets"]
                e3["POST /pets"]
                e4["GET /pets/{id}"]
                e5["DELETE /pets/{id}"]
              end
              subgraph g2["store"]
                e6["POST /orders"]
              end
              d1[("Error")]
              d2[("NewPet")]
              d3[("Order")]
              d4[("Pet")]
              e2 --> d4
              d2 -.-> e3
              e3 --> d4
              e4 --> d1
              e4 --> d4
              d3 -.-> e6
              e6 --> d3
            """.Replace("\r\n", "\n"),
            text);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Sequence_Empty_ActorOnlyWithWarning()
    {
        var w = new List<string>();
        Assert.Equal("sequenceDiagram\n  actor a1 as Client", Seq(Model(), w));
        Assert.Equal(new[] { "No API operations found" }, w);
    }

    [Fact]
    public void Endpoints_Empty_PlaceholderWithWarning()
    {
        var w = new List<string>();
        Assert.Equal("flowchart LR\n  n1[\"No operations\"]", Ep(Model(), w));
        Assert.Equal(new[] { "No API operations found" }, w);
    }

    [Fact]
    public void Sequence_FirstLine_And_Endpoints_FirstLine()
    {
        var m = Model(Op("get", "/a"));
        Assert.Equal("sequenceDiagram", OpenApiMermaidEmitter.EmitSequence(m, new List<string>())[0]);
        Assert.Equal("flowchart LR", OpenApiMermaidEmitter.EmitEndpoints(m, new List<string>())[0]);
    }

    // ------------------------------------------------------------------ ordering

    [Fact]
    public void Ordering_PathOrdinal_ThenMethodOrder_RegardlessOfInputOrder()
    {
        var m = Model(Op("trace", "/a"), Op("options", "/a"), Op("head", "/a"), Op("delete", "/a"), Op("patch", "/a"), Op("put", "/a"), Op("post", "/a"), Op("get", "/a"), Op("get", "/B"));
        var requests = OpenApiMermaidEmitter.EmitSequence(m, new List<string>()).Where(l => l.Contains("->>+")).Select(l => l.Split(": ")[1]);
        Assert.Equal(new[] { "GET /B", "GET /a", "POST /a", "PUT /a", "PATCH /a", "DELETE /a", "HEAD /a", "OPTIONS /a", "TRACE /a" }, requests);
    }

    [Fact]
    public void Sequence_TagsOrdinal_UntaggedIsApi()
    {
        var m = Model(Op("get", "/z", "beta"), Op("get", "/y", "Alpha"), Op("get", "/x"));
        var participants = OpenApiMermaidEmitter.EmitSequence(m, new List<string>()).Where(l => l.Contains("participant"));
        Assert.Equal(new[] { "  participant a2 as API", "  participant a3 as Alpha", "  participant a4 as beta" }, participants);
    }

    [Fact]
    public void Sequence_UsesFirstTagOnly()
    {
        var op = new OpenApiOperation("get", "/x", null, null, new[] { "one", "two" }, null, System.Array.Empty<OpenApiResponse>());
        var text = Seq(Model(op));
        Assert.Contains("participant a2 as one", text);
        Assert.DoesNotContain("two", text);
    }

    // ------------------------------------------------------------------ responses / notes

    [Fact]
    public void Sequence_FirstSuccessResponse_ElseFirst_ElseDefaultText()
    {
        var m = Model(
            Op("get", "/a", responses: new[] { new OpenApiResponse("200", null), new OpenApiResponse("201", "X"), new OpenApiResponse("400", "Err") }),
            Op("get", "/b", responses: new[] { new OpenApiResponse("404", "Err"), new OpenApiResponse("default", "E") }),
            Op("get", "/c"));
        var returns = OpenApiMermaidEmitter.EmitSequence(m, new List<string>()).Where(l => l.Contains("-->>-")).ToList();
        Assert.Equal(new[] { "  a2-->>-a1: 200", "  a2-->>-a1: 404 Err", "  a2-->>-a1: response" }, returns);
    }

    [Fact]
    public void Sequence_LongSummary_TruncatedTo80()
    {
        var summary = new string('s', 120);
        var note = OpenApiMermaidEmitter.EmitSequence(Model(Op("get", "/a", summary: summary)), new List<string>()).Single(l => l.Contains("Note over a2:"));
        var text = note.Substring("  Note over a2: ".Length);
        Assert.Equal(80, text.Length);
        Assert.EndsWith("...", text);
    }

    [Fact]
    public void Sequence_ActivationsAreBalanced()
    {
        var lines = OpenApiMermaidEmitter.EmitSequence(OpenApiModelReaderTests.PetStore(), new List<string>());
        Assert.Equal(lines.Count(l => l.Contains("->>+")), lines.Count(l => l.Contains("-->>-")));
        Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith("rect") || l.TrimStart().StartsWith("critical") || l.TrimStart().StartsWith("opt"));
    }

    // ------------------------------------------------------------------ escaping

    [Fact]
    public void Sequence_EscapesUnsafeCharacters()
    {
        var m = Model(Op("get", "/a;b#c", "Tag \"x\" <y>", "Sum; with # and `tick`\nnext"));
        var text = Seq(m);
        Assert.Contains("participant a2 as Tag #quot;x#quot; #lt;y#gt;", text);
        Assert.Contains("a1->>+a2: GET /a#59;b#35;c", text);
        Assert.Contains("Note over a2: Sum#59; with #35; and #96;tick#96; next", text);
        Assert.Equal(7, text.Split('\n').Length);
    }

    [Fact]
    public void Endpoints_EscapesLabels()
    {
        var m = Model(Op("get", "/a\"b", "t#1", request: "S<T>", responses: new[] { new OpenApiResponse("200", "R\"") }));
        var text = Ep(m);
        Assert.Contains("subgraph g1[\"t#35;1\"]", text);
        Assert.Contains("e1[\"GET /a#quot;b\"]", text);
        Assert.Contains("[(\"S#lt;T#gt;\")]", text);
        Assert.Contains("[(\"R#quot;\")]", text);
    }

    [Fact]
    public void Sequence_EmptyTagText_FallsBackToDash()
    {
        var op = new OpenApiOperation("get", "/x", null, null, new[] { "   " }, null, System.Array.Empty<OpenApiResponse>());
        Assert.Contains("participant a2 as -", Seq(Model(op)));
    }

    // ------------------------------------------------------------------ endpoints specifics

    [Fact]
    public void Endpoints_ArraySchemaLinksToBaseSchema_AndDedupes()
    {
        var m = Model(Op("get", "/a", responses: new[] { new OpenApiResponse("200", "Pet[]"), new OpenApiResponse("201", "Pet") }));
        Assert.Equal("flowchart LR\n  e1[\"GET /a\"]\n  d1[(\"Pet\")]\n  e1 --> d1", Ep(m));
    }

    [Fact]
    public void Endpoints_RequestOnly_DottedEdge()
    {
        var m = Model(Op("post", "/a", request: "In"));
        Assert.Equal("flowchart LR\n  e1[\"POST /a\"]\n  d1[(\"In\")]\n  d1 -.-> e1", Ep(m));
    }

    [Fact]
    public void Endpoints_Cap_WarnsBeyond500()
    {
        var ops = Enumerable.Range(0, 510).Select(i => Op("get", "/p" + i.ToString("D4"))).ToArray();
        var w = new List<string>();
        var lines = OpenApiMermaidEmitter.EmitEndpoints(Model(ops), w);
        Assert.Equal(1 + OpenApiMermaidEmitter.MaxEndpointOperations, lines.Count);
        Assert.Equal(new[] { "API endpoints show 500 of 510 operations" }, w);
    }

    [Fact]
    public void Endpoints_SameSchemaForRequestAndResponse_OneNodeTwoEdges()
    {
        var m = Model(Op("put", "/a", "t", request: "Pet", responses: new[] { new OpenApiResponse("200", "Pet") }));
        Assert.Equal("flowchart LR\n  subgraph g1[\"t\"]\n    e1[\"PUT /a\"]\n  end\n  d1[(\"Pet\")]\n  d1 -.-> e1\n  e1 --> d1", Ep(m));
    }

    [Fact]
    public void Endpoints_UntaggedFirst_ThenTagSubgraphsOrdinal()
    {
        var m = Model(Op("get", "/c", "b"), Op("get", "/b", "a"), Op("get", "/a"));
        Assert.Equal("flowchart LR\n  e1[\"GET /a\"]\n  subgraph g1[\"a\"]\n    e2[\"GET /b\"]\n  end\n  subgraph g2[\"b\"]\n    e3[\"GET /c\"]\n  end", Ep(m));
    }

    [Fact]
    public void Sequence_UppercaseMethod_RankedAndRenderedUpper()
    {
        var m = Model(Op("POST", "/a"), Op("Get", "/a"));
        Assert.Equal("sequenceDiagram\n  actor a1 as Client\n  participant a2 as API\n  Note over a1,a2: API\n  a1->>+a2: GET /a\n  a2-->>-a1: response\n  a1->>+a2: POST /a\n  a2-->>-a1: response", Seq(m));
    }

    [Fact]
    public void Emitters_DoNotIncludeHeaderOrTitle()
    {
        var model = OpenApiModelReaderTests.PetStore();
        Assert.DoesNotContain(OpenApiMermaidEmitter.EmitSequence(model, new List<string>()), l => l.Contains("Pet Store") || l.StartsWith("%%"));
        Assert.DoesNotContain(OpenApiMermaidEmitter.EmitEndpoints(model, new List<string>()), l => l.Contains("Pet Store") || l.StartsWith("%%"));
    }

    // ------------------------------------------------------------------ caps, ids, determinism

    [Fact]
    public void Sequence_Cap150_WithSummaryWarning()
    {
        var ops = Enumerable.Range(0, 160).Select(i => Op("get", "/p" + i.ToString("D3"), "t")).ToArray();
        var w = new List<string>();
        var lines = OpenApiMermaidEmitter.EmitSequence(Model(ops), w);
        Assert.Equal(OpenApiMermaidEmitter.MaxSequenceOperations, lines.Count(l => l.Contains("->>+")));
        Assert.Equal(new[] { "API sequence shows 150 of 160 operations" }, w);
        Assert.Contains("  a1->>+a2: GET /p149", lines);
        Assert.DoesNotContain("  a1->>+a2: GET /p150", lines);
    }

    [Fact]
    public void Sequence_CapDropsParticipantsOnlyUsedBeyondCap()
    {
        var ops = Enumerable.Range(0, 150).Select(i => Op("get", "/a" + i.ToString("D3"), "kept")).Append(Op("get", "/z", "late")).ToArray();
        var text = Seq(Model(ops));
        Assert.DoesNotContain("late", text);
    }

    [Fact]
    public void AllIds_MatchDriftCanonicalClass()
    {
        var model = OpenApiModelReaderTests.PetStore();
        var seqIds = OpenApiMermaidEmitter.EmitSequence(model, new List<string>())
            .SelectMany(l => Regex.Matches(l, @"\b(?:actor|participant)\s+(\w+)").Select(m => m.Groups[1].Value));
        var flowIds = OpenApiMermaidEmitter.EmitEndpoints(model, new List<string>())
            .Select(l => l.Trim())
            .Where(l => l != "end" && l != "flowchart LR")
            .SelectMany(l => Regex.Matches(l.StartsWith("subgraph ") ? l.Substring(9) : l, @"^(\w+)|(?:-->|-\.->)\s*(\w+)").SelectMany(m => new[] { m.Groups[1].Value, m.Groups[2].Value }))
            .Where(s => s.Length > 0)
            .ToList();
        Assert.NotEmpty(flowIds);
        Assert.All(seqIds.Concat(flowIds), id => Assert.Matches(CanonicalId, id));
    }

    [Fact]
    public void Output_IsDeterministic()
    {
        var model = OpenApiModelReaderTests.PetStore();
        Assert.Equal(Seq(model), Seq(model));
        Assert.Equal(Ep(model), Ep(model));
        var reversed = model with { Operations = model.Operations.Reverse().ToArray() };
        Assert.Equal(Seq(model), Seq(reversed));
        Assert.Equal(Ep(model), Ep(reversed));
    }

    [Property(MaxTest = 150)]
    public bool Fuzz_Emitters_NeverThrow_AndNeverEmitRawNewlines(int[] seeds, string[] texts)
    {
        var pool = (texts ?? System.Array.Empty<string>()).Select(t => t ?? string.Empty).DefaultIfEmpty("x").ToArray();
        var methods = new[] { "get", "post", "put", "patch", "delete", "head", "options", "trace", "GET" };
        var ops = (seeds ?? System.Array.Empty<int>()).Take(40).Select((s, i) =>
        {
            var u = (uint)s;
            string P(int k) => pool[(int)((u + (uint)k) % (uint)pool.Length)];
            var tags = u % 3 == 0 ? System.Array.Empty<string>() : new[] { P(1) };
            var responses = u % 4 == 0 ? System.Array.Empty<OpenApiResponse>() : new[] { new OpenApiResponse(P(2), u % 2 == 0 ? null : P(3)) };
            return new OpenApiOperation(methods[u % (uint)methods.Length], "/" + P(i), null, u % 5 == 0 ? null : P(4), tags, u % 7 == 0 ? P(5) : null, responses);
        }).ToArray();
        try
        {
            var model = Model(ops);
            var all = OpenApiMermaidEmitter.EmitSequence(model, new List<string>()).Concat(OpenApiMermaidEmitter.EmitEndpoints(model, new List<string>()));
            return all.All(l => !l.Contains('\n') && !l.Contains('\r'));
        }
        catch
        {
            return false;
        }
    }
}
