using System.Text.Json;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>The render payload's <c>canvasMap</c> for sequence, ER and class diagrams (§3.3.4).</summary>
public class ExtendedCanvasMapTests
{
    private const string Document =
        "# Doc\n" +                                   // 1
        "\n" +                                        // 2
        "```mermaid\n" +                              // 3
        "sequenceDiagram\n" +                         // 4
        "    actor Alice as A\n" +                    // 5
        "    Alice->>Bob: Hi\n" +                     // 6
        "    loop again\n" +                          // 7
        "        Bob-->>Alice: Yo\n" +                // 8
        "    end\n" +                                 // 9
        "```\n" +                                     // 10
        "\n" +                                        // 11
        "```mermaid\n" +                              // 12
        "graph LR\n" +                                // 13
        "  X --> Y\n" +                               // 14
        "```\n" +                                     // 15
        "\n" +                                        // 16
        "```mermaid\n" +                              // 17
        "erDiagram\n" +                               // 18
        "    CUSTOMER {\n" +                          // 19
        "        string name PK\n" +                  // 20
        "        int age\n" +                         // 21
        "    }\n" +                                   // 22
        "    CUSTOMER ||--o{ ORDER : places\n" +      // 23
        "    CUSTOMER ||--o{ ORDER : returns\n" +     // 24
        "```\n" +                                     // 25
        "\n" +                                        // 26
        "```mermaid\n" +                              // 27
        "classDiagram\n" +                            // 28
        "    class Animal\n" +                        // 29
        "    Animal <|-- Duck\n" +                    // 30
        "    Animal <|-- Duck : again\n" +            // 31
        "```\n";                                      // 32

    private static JsonElement Map(string text, bool isMarkdown = true)
    {
        var json = MermaidExtendedCanvasEditService.SerializeCanvasMap(text, isMarkdown);
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public void OneItemPerSupportedDiagram_FlowchartsSkipped()
    {
        var map = Map(Document);
        Assert.Equal(3, map.GetArrayLength());
        Assert.Equal(new[] { 0, 2, 3 }, map.EnumerateArray().Select(i => i.GetProperty("d").GetInt32()));
        Assert.Equal(new[] { "sequence", "er", "class" }, map.EnumerateArray().Select(i => i.GetProperty("family").GetString()));
    }

    [Fact]
    public void Sequence_ParticipantsIncludeImplicitOnes()
    {
        var participants = Map(Document)[0].GetProperty("participants");
        Assert.Equal(2, participants.GetArrayLength());
        var alice = participants[0];
        Assert.Equal(("Alice", "A", "actor", 5), (alice.GetProperty("id").GetString(), alice.GetProperty("alias").GetString(), alice.GetProperty("kind").GetString(), alice.GetProperty("line").GetInt32()));
        var bob = participants[1];
        Assert.Equal(("Bob", JsonValueKind.Null, "participant", 6), (bob.GetProperty("id").GetString(), bob.GetProperty("alias").ValueKind, bob.GetProperty("kind").GetString(), bob.GetProperty("line").GetInt32()));
    }

    [Fact]
    public void Sequence_MessagesInDocumentOrderWithIndices()
    {
        var messages = Map(Document)[0].GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        var second = messages[1];
        Assert.Equal((1, "Bob", "Alice", "-->>", "Yo", 8),
            (second.GetProperty("i").GetInt32(), second.GetProperty("from").GetString(), second.GetProperty("to").GetString(),
             second.GetProperty("arrow").GetString(), second.GetProperty("label").GetString(), second.GetProperty("line").GetInt32()));
    }

    [Fact]
    public void Er_EntitiesWithAttributesAndImplicitEntities()
    {
        var entities = Map(Document)[1].GetProperty("entities");
        Assert.Equal(2, entities.GetArrayLength());
        Assert.Equal("CUSTOMER", entities[0].GetProperty("name").GetString());
        Assert.Equal(19, entities[0].GetProperty("line").GetInt32());
        Assert.Equal(new[] { "string name", "int age" }, entities[0].GetProperty("attributes").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal(("ORDER", 23, 0), (entities[1].GetProperty("name").GetString(), entities[1].GetProperty("line").GetInt32(), entities[1].GetProperty("attributes").GetArrayLength()));
    }

    [Fact]
    public void Er_RelationshipsCarryOccurrence()
    {
        var relationships = Map(Document)[1].GetProperty("relationships");
        Assert.Equal(new[] { 0, 1 }, relationships.EnumerateArray().Select(r => r.GetProperty("occ").GetInt32()));
        Assert.Equal(new[] { 23, 24 }, relationships.EnumerateArray().Select(r => r.GetProperty("line").GetInt32()));
        Assert.All(relationships.EnumerateArray(), r => Assert.Equal(("CUSTOMER", "ORDER"), (r.GetProperty("left").GetString(), r.GetProperty("right").GetString())));
    }

    [Fact]
    public void Class_ClassesAndRelations()
    {
        var item = Map(Document)[2];
        var classes = item.GetProperty("classes");
        Assert.Equal(new[] { "Animal", "Duck" }, classes.EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Equal(new[] { 29, 30 }, classes.EnumerateArray().Select(c => c.GetProperty("line").GetInt32()));
        var relations = item.GetProperty("relations");
        Assert.Equal(new[] { 0, 1 }, relations.EnumerateArray().Select(r => r.GetProperty("occ").GetInt32()));
        Assert.All(relations.EnumerateArray(), r => Assert.Equal("<|--", r.GetProperty("arrow").GetString()));
        Assert.Equal(("Animal", "Duck"), (relations[0].GetProperty("left").GetString(), relations[0].GetProperty("right").GetString()));
    }

    [Fact]
    public void MmdFile_SingleDiagramAtIndexZero()
    {
        var map = Map("classDiagram\n  class A\n  A --> B", isMarkdown: false);
        var item = Assert.Single(map.EnumerateArray());
        Assert.Equal(0, item.GetProperty("d").GetInt32());
        Assert.Equal(2, item.GetProperty("classes")[0].GetProperty("line").GetInt32());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("graph TD\n A --> B")]
    [InlineData("stateDiagram-v2\n [*] --> S")]
    public void NothingToMap_IsEmptyArray(string? text)
    {
        Assert.Equal("[]", MermaidExtendedCanvasEditService.SerializeCanvasMap(text, isMarkdown: false));
    }

    [Fact]
    public void Crlf_GivesSameMap()
    {
        Assert.Equal(MermaidExtendedCanvasEditService.SerializeCanvasMap(Document, true),
            MermaidExtendedCanvasEditService.SerializeCanvasMap(Document.Replace("\n", "\r\n"), true));
    }

    [Fact]
    public void ScriptBreakingCharacters_AreEscaped()
    {
        var json = MermaidExtendedCanvasEditService.SerializeCanvasMap("sequenceDiagram\n  A->>B: </script><b>&'\"", false);
        Assert.DoesNotContain("</script>", json);
        Assert.DoesNotContain("<b>", json);
        Assert.DoesNotContain("'", json);
        var label = JsonDocument.Parse(json).RootElement[0].GetProperty("messages")[0].GetProperty("label").GetString();
        Assert.Equal("</script><b>&'\"", label);
    }

    [Fact]
    public void LinesMatchEditServiceLineNumbers()
    {
        // The map's message line is the line the edit service rewrites for that index.
        var map = Map(Document);
        var line = map[0].GetProperty("messages")[1].GetProperty("line").GetInt32();
        var result = MermaidExtendedCanvasEditService.EditSequenceMessageLabel(Document, 0, 1, "changed", true);
        Assert.Equal(line, result.ModifiedLine);
        Assert.Equal(line, result.Edit!.StartLine);
    }
}
