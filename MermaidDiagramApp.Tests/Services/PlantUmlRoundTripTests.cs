using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Round-trip KATs (v2.0 spec §7.4): 12 fixtures per direction — Mermaid → PlantUML → Mermaid and
/// PlantUML → Mermaid → PlantUML → Mermaid — compared <b>semantically</b> through the existing Mermaid statement
/// parsers (node labels, edges and edge labels; participants and messages; classes, members and relations; states and
/// transitions; entities, attributes and relationships), not byte for byte.
/// </summary>
public class PlantUmlRoundTripTests
{
    // ------------------------------------------------------------------ Mermaid → PlantUML → Mermaid

    public static IEnumerable<object[]> MermaidFixtures() => new[]
    {
        new object[] { "flow-activity-ifelse", "flowchart TD\n    A([Start]) --> B[Read input]\n    B --> C{Valid?}\n    C -->|yes| D[Process]\n    C -->|no| E[Reject]\n    D --> F[Done]\n    E --> F\n" },
        new object[] { "flow-activity-startstop", "flowchart TD\n    s((start)) --> a[Load]\n    a -->|parsed| b[Save]\n    b --> e((end))\n" },
        new object[] { "flow-activity-nested-if", "flowchart TD\n    a[Begin] --> q1{First?}\n    q1 -->|y| q2{Second?}\n    q1 -->|n| x[Left]\n    q2 -->|y| y1[Both]\n    q2 -->|n| y2[Only first]\n    y1 --> m[Merge]\n    y2 --> m\n    x --> m\n" },
        new object[] { "flow-component-cycle", "flowchart LR\n    A[Client] --> B[Server]\n    B --> C[(DB)]\n    C -.->|replicate| B\n    B -->|reply| A\n" },
        new object[] { "flow-component-subgraphs", "flowchart TD\n    subgraph api[API Layer]\n        G[Gateway]\n        subgraph core[Core]\n            S[Service]\n        end\n    end\n    U((User)) --> G\n    G --> S\n    S --> D[(Store)]\n    D --> S\n" },
        new object[] { "sequence-basic", "sequenceDiagram\n    participant A as Alice\n    actor B as Bob\n    A->>B: Hello\n    B-->>A: Hi back\n    A-xB: lost\n    A-)B: async\n" },
        new object[] { "sequence-blocks", "sequenceDiagram\n    autonumber\n    A->>B: request\n    alt success\n        B-->>A: 200\n    else failure\n        B-->>A: 500\n    end\n    loop retry\n        A->>B: ping\n    end\n    opt maybe\n        A->>C: log\n    end\n    Note over A,B: done\n" },
        new object[] { "class-members", "classDiagram\n    class Animal {\n        <<abstract>>\n        +String name\n        +makeSound()* void\n        +count()$ int\n    }\n    class Dog {\n        +fetch() void\n    }\n    Animal <|-- Dog\n" },
        new object[] { "class-relations", "classDiagram\n    class Order\n    class Line\n    class Customer\n    <<interface>> Payable\n    Customer \"1\" --> \"*\" Order : places\n    Order *-- Line\n    Order ..|> Payable\n    Customer o-- Address\n" },
        new object[] { "state-composite", "stateDiagram-v2\n    [*] --> Idle\n    Idle --> Running : start\n    state Running {\n        [*] --> Fast\n        Fast --> Slow : brake\n        Slow --> [*]\n    }\n    Running --> Idle : stop\n    Idle --> [*]\n" },
        new object[] { "state-choice-alias", "stateDiagram-v2\n    state \"Waiting for input\" as Wait\n    state pick <<choice>>\n    [*] --> Wait\n    Wait --> pick\n    pick --> Done : ok\n    pick --> Wait : retry\n    Done --> [*]\n" },
        new object[] { "er-basic", "erDiagram\n    CUSTOMER ||--o{ ORDER : places\n    CUSTOMER {\n        int id PK\n        string name\n    }\n    ORDER {\n        int id PK\n        int customerId FK\n    }\n    ORDER }|..|{ PRODUCT : contains\n" },
    };

    [Theory]
    [MemberData(nameof(MermaidFixtures))]
    public void MermaidToPlantUmlToMermaid_IsSemanticallyEqual(string name, string mermaid)
    {
        var export = MermaidToPlantUmlConverter.ConvertSource(mermaid);
        Assert.True(export.Success, name + ": " + export.Error);
        var back = PlantUmlToMermaidConverter.Convert(export.PlantUml);
        Assert.True(back.Success, name + ": " + back.Error + "\n" + export.PlantUml);
        Assert.Equal(Semantics(mermaid), Semantics(back.Mermaid));
    }

    [Fact]
    public void MermaidFixtures_AreTwelve_AndCoverEveryFamily()
    {
        var fixtures = MermaidFixtures().Select(f => (string)f[1]).ToList();
        Assert.Equal(12, fixtures.Count);
        var types = fixtures.Select(f => MermaidElementLocator.EnumerateBlocks(f, false)[0].Type).Distinct().OrderBy(t => t, StringComparer.Ordinal);
        Assert.Equal(new[] { "class", "er", "flowchart", "sequence", "state" }, types);
    }

    [Fact]
    public void FlowchartFixtures_ExerciseBothStyles()
    {
        var styles = MermaidFixtures().Where(f => ((string)f[0]).StartsWith("flow", StringComparison.Ordinal))
            .Select(f => MermaidToPlantUmlConverter.ConvertSource((string)f[1]).Style).Distinct().OrderBy(s => s, StringComparer.Ordinal);
        Assert.Equal(new[] { "activity", "component" }, styles);
    }

    [Theory]
    [InlineData("flowchart LR\n    A[Client] --> B[Server]\n    B --> A\n")]
    [InlineData("sequenceDiagram\n    participant A as Alice\n    A->>B: x\n")]
    [InlineData("classDiagram\n    Animal <|-- Dog\n")]
    [InlineData("erDiagram\n    CUSTOMER ||--o{ ORDER : places\n")]
    public void ComponentSequenceClassEr_KeepIds(string mermaid)
    {
        var back = PlantUmlToMermaidConverter.Convert(MermaidToPlantUmlConverter.ConvertSource(mermaid).PlantUml);
        Assert.Equal(Ids(mermaid), Ids(back.Mermaid));
    }

    // ------------------------------------------------------------------ PlantUML → Mermaid → PlantUML → Mermaid

    public static IEnumerable<object[]> PlantUmlFixtures() => new[]
    {
        new object[] { "activity-ifelse", "@startuml\nstart\n:Step one;\nif (ok?) then (yes)\n  :Do it;\nelse (no)\n  :Skip;\nendif\n:Finish;\nstop\n@enduml\n" },
        new object[] { "activity-linear", "@startuml\nstart\n:Fetch;\n:Parse;\n:Store;\nstop\n@enduml\n" },
        new object[] { "activity-while", "@startuml\nstart\n:Init;\nwhile (more?) is (yes)\n  :Work;\nendwhile (no)\n:Close;\nstop\n@enduml\n" },
        new object[] { "sequence-basic", "@startuml\nparticipant Alice\nparticipant \"Bob Smith\" as Bob\nAlice -> Bob : hello\nBob --> Alice : hi\n@enduml\n" },
        new object[] { "sequence-blocks", "@startuml\nactor User\nparticipant Api\nUser -> Api : login\nactivate Api\nalt valid\n  Api --> User : token\nelse invalid\n  Api --> User : error\nend\ndeactivate Api\nnote right of Api : audited\n@enduml\n" },
        new object[] { "sequence-arrows", "@startuml\nA -> B : sync\nA ->> B : async\nA ->x B : lost\nloop 3 times\n  B --> A : ack\nend\n@enduml\n" },
        new object[] { "class-kinds", "@startuml\ninterface Shape {\n  +area() double\n}\nabstract class Base\nclass Circle {\n  -double r\n  +area() double\n}\nShape <|.. Circle\nBase <|-- Circle\n@enduml\n" },
        new object[] { "class-relations", "@startuml\nclass Order\nclass Line\nclass Customer\nCustomer \"1\" --> \"*\" Order : places\nOrder *-- Line\nCustomer o-- Address\n@enduml\n" },
        new object[] { "component", "@startuml\n[Web] as W\n[Api] as A\ndatabase \"Orders\" as D\nW --> A : REST\nA --> D\n@enduml\n" },
        new object[] { "state-composite", "@startuml\n[*] --> Idle\nIdle --> Busy : job\nstate Busy {\n  [*] --> Working\n  Working --> [*]\n}\nBusy --> Idle : done\n@enduml\n" },
        new object[] { "state-choice", "@startuml\nstate \"Check input\" as Check\nstate c <<choice>>\n[*] --> Check\nCheck --> c\nc --> Accept : ok\nc --> Reject : bad\nAccept --> [*]\nReject --> [*]\n@enduml\n" },
        new object[] { "er-ie", "@startuml\nentity CUSTOMER {\n  *id : int <<PK>>\n  --\n  name : text\n}\nentity ORDER {\n  *id : int <<PK>>\n  --\n  customer_id : int <<FK>>\n}\nCUSTOMER ||--o{ ORDER : places\n@enduml\n" },
    };

    [Theory]
    [MemberData(nameof(PlantUmlFixtures))]
    public void PlantUmlToMermaidToPlantUmlToMermaid_IsSemanticallyEqual(string name, string plantUml)
    {
        var first = PlantUmlToMermaidConverter.Convert(plantUml);
        Assert.True(first.Success, name + ": " + first.Error);
        var export = MermaidToPlantUmlConverter.ConvertSource(first.Mermaid);
        Assert.True(export.Success, name + ": " + export.Error + "\n" + first.Mermaid);
        var second = PlantUmlToMermaidConverter.Convert(export.PlantUml);
        Assert.True(second.Success, name + ": " + second.Error + "\n" + export.PlantUml);
        Assert.Equal(Semantics(first.Mermaid), Semantics(second.Mermaid));
    }

    [Fact]
    public void PlantUmlFixtures_AreTwelve()
    {
        Assert.Equal(12, PlantUmlFixtures().Count());
        Assert.Equal(12, PlantUmlFixtures().Select(f => (string)f[0]).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(PlantUmlFixtures))]
    public void PlantUmlFixtures_RoundTripIsStable(string name, string plantUml)
    {
        // A second lap changes nothing: PlantUML → Mermaid → PlantUML is a fixed point after one lap
        var export1 = MermaidToPlantUmlConverter.ConvertSource(PlantUmlToMermaidConverter.Convert(plantUml).Mermaid);
        var export2 = MermaidToPlantUmlConverter.ConvertSource(PlantUmlToMermaidConverter.Convert(export1.PlantUml).Mermaid);
        Assert.True(export1.Success && export2.Success, name);
        Assert.Equal(Semantics(PlantUmlToMermaidConverter.Convert(export1.PlantUml).Mermaid),
                     Semantics(PlantUmlToMermaidConverter.Convert(export2.PlantUml).Mermaid));
    }

    [Theory]
    [InlineData("flowchart TD\n    A[One] --> B[Two]\n", "flowchart TD\n    A[One] --> B[Three]\n")]
    [InlineData("flowchart TD\n    A[One] --> B[Two]\n", "flowchart TD\n    A[One] -->|x| B[Two]\n")]
    [InlineData("sequenceDiagram\n    A->>B: hi\n    B->>A: yo\n", "sequenceDiagram\n    B->>A: yo\n    A->>B: hi\n")]
    [InlineData("classDiagram\n    A <|-- B\n", "classDiagram\n    A *-- B\n")]
    [InlineData("stateDiagram-v2\n    A --> B : go\n", "stateDiagram-v2\n    A --> B : stop\n")]
    [InlineData("erDiagram\n    A ||--o{ B : has\n", "erDiagram\n    A ||..o{ B : has\n")]
    public void Semantics_DetectsMeaningfulChanges(string a, string b) => Assert.NotEqual(Semantics(a), Semantics(b));

    // ------------------------------------------------------------------ semantic signatures (via the Mermaid parsers)

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.None, TimeSpan.FromMilliseconds(250));

    private static string Norm(string? text)
    {
        var t = (text ?? string.Empty).Replace("#quot;", "\"", StringComparison.Ordinal).Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"') t = t.Substring(1, t.Length - 2);
        t = Regex.Replace(t, @"<br\s*/?>", "\\n", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));
        return Spaces.Replace(t, " ");
    }

    private static (string[] Lines, DiagramBlock Block) Parse(string mermaid)
    {
        var block = MermaidElementLocator.EnumerateBlocks(mermaid, false).Single();
        return (MarkdownFenceScanner.SplitLines(mermaid), block);
    }

    /// <summary>A sorted, id-independent description of the diagram's meaning.</summary>
    internal static List<string> Semantics(string mermaid)
    {
        var (lines, block) = Parse(mermaid);
        var facts = new List<string> { "type:" + block.Type };
        switch (block.Type)
        {
            case "flowchart":
            {
                var model = FlowchartStatementParser.Parse(lines, block)!;
                var labels = model.NodeIds.Where(id => !model.SubgraphIds.Contains(id))
                    .ToDictionary(id => id, id => Norm(model.Declarations.TryGetValue(id, out var d) ? d.Label ?? id : id), StringComparer.Ordinal);
                string L(string id) => labels.TryGetValue(id, out var l) ? l : "sg:" + id;
                facts.AddRange(labels.Values.Select(v => "node:" + v));
                facts.AddRange(model.Edges.Select(e => $"edge:{L(e.From)}->{L(e.To)}|{Norm(e.Label)}"));
                break;
            }
            case "sequence":
            {
                var model = SequenceStatementParser.Parse(lines, block)!;
                var names = model.ParticipantIds.ToDictionary(id => id,
                    id => Norm(model.Declarations.FirstOrDefault(d => d.Id == id)?.Alias ?? id), StringComparer.Ordinal);
                facts.AddRange(model.Declarations.Select(d => $"decl:{d.Kind}:{names[d.Id]}"));
                // Messages keep their order: prefix with the index
                facts.AddRange(model.Messages.Select((m, i) => $"msg:{i:D3}:{names[m.From]}{m.Arrow}{names[m.To]}:{Norm(m.Label)}"));
                facts.AddRange(model.Notes.Select(n => $"note:{n.Placement.ToLowerInvariant()}:{Norm(n.Text)}"));
                facts.AddRange(model.Blocks.Select(b => "block:" + b.Keyword));
                break;
            }
            case "class":
            {
                var model = ClassStatementParser.Parse(lines, block)!;
                foreach (var c in model.Classes)
                {
                    facts.Add("class:" + c.Name);
                    facts.AddRange(c.Stereotypes.Select(s => $"st:{c.Name}:{s.ToLowerInvariant()}"));
                    facts.AddRange(c.Members.Select(m => $"member:{c.Name}:{Spaces.Replace(m.Text.Trim(), " ")}"));
                }
                facts.AddRange(model.Relationships.Select(r => $"rel:{r.Left}{r.Arrow}{r.Right}:{r.LeftCardinality}:{r.RightCardinality}:{Norm(r.Label)}"));
                break;
            }
            case "state":
            {
                var model = StateStatementParser.Parse(lines, block)!;
                string S(string id)
                {
                    var node = model.Find(id);
                    if (node == null) return id;
                    return node.Kind switch
                    {
                        StateNodeKind.Start => "[*]start@" + (node.ParentId ?? ""),
                        StateNodeKind.End => "[*]end@" + (node.ParentId ?? ""),
                        _ => Norm(node.DisplayName ?? node.Id)
                    };
                }
                facts.AddRange(model.States.Where(s => !s.IsPseudo).Select(s => $"state:{S(s.Id)}:{s.Kind}:{s.ParentId}"));
                facts.AddRange(model.Transitions.Select(t => $"tr:{S(t.From)}->{S(t.To)}:{Norm(t.Label)}"));
                break;
            }
            case "er":
            {
                var model = ErStatementParser.Parse(lines, block)!;
                foreach (var e in model.Entities)
                {
                    facts.Add("entity:" + e.Name);
                    facts.AddRange(e.Attributes.Select(a => $"attr:{e.Name}:{a.Type}:{a.Name}:{a.Keys}"));
                }
                facts.AddRange(model.Relationships.Select(r => $"rel:{r.Left}{r.LeftSymbol}{(r.Identifying ? "--" : "..")}{r.RightSymbol}{r.Right}:{Norm(r.Label)}"));
                break;
            }
        }
        facts.Sort(StringComparer.Ordinal);
        return facts;
    }

    private static List<string> Ids(string mermaid)
    {
        var (lines, block) = Parse(mermaid);
        IEnumerable<string> ids = block.Type switch
        {
            "flowchart" => FlowchartStatementParser.Parse(lines, block)!.NodeIds,
            "sequence" => SequenceStatementParser.Parse(lines, block)!.ParticipantIds,
            "class" => ClassStatementParser.Parse(lines, block)!.Classes.Select(c => c.Name),
            "er" => ErStatementParser.Parse(lines, block)!.Entities.Select(e => e.Name),
            _ => Array.Empty<string>()
        };
        return ids.OrderBy(i => i, StringComparer.Ordinal).ToList();
    }
}
