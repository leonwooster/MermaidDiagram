using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>MiniYamlReader: the YAML subset used for OpenAPI, refusals and caps.</summary>
public class MiniYamlReaderTests
{
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string J(string yaml) => J(yaml, out _);

    private static string J(string yaml, out IReadOnlyList<string> warnings)
    {
        var node = MiniYamlReader.Read(yaml, out warnings);
        return node == null ? "null" : node.ToJsonString(Relaxed);
    }

    // ------------------------------------------------------------------ block collections

    [Fact]
    public void BlockMapping_Simple()
    {
        Assert.Equal("{\"a\":\"x\",\"b\":\"y z\"}", J("a: x\nb: y z\n", out var w));
        Assert.Empty(w);
    }

    [Fact]
    public void BlockMapping_Nested()
    {
        Assert.Equal("{\"info\":{\"title\":\"Pets\",\"version\":\"1.0.0\"},\"x\":1}", J("info:\n  title: Pets\n  version: 1.0.0\nx: 1\n"));
    }

    [Fact]
    public void BlockSequence_OfScalars()
    {
        Assert.Equal("[\"a\",\"b\",3]", J("- a\n- b\n- 3\n"));
    }

    [Fact]
    public void BlockSequence_AtSameIndentAsKey()
    {
        Assert.Equal("{\"tags\":[\"pets\",\"store\"],\"n\":2}", J("tags:\n- pets\n- store\nn: 2\n"));
    }

    [Fact]
    public void BlockSequence_IndentedUnderKey()
    {
        Assert.Equal("{\"tags\":[\"pets\",\"store\"]}", J("tags:\n  - pets\n  - store\n"));
    }

    [Fact]
    public void BlockSequence_OfMappings()
    {
        Assert.Equal("{\"servers\":[{\"url\":\"https://a\",\"description\":\"prod\"},{\"url\":\"https://b\"}]}",
            J("servers:\n  - url: https://a\n    description: prod\n  - url: https://b\n"));
    }

    [Fact]
    public void BlockSequence_Nested()
    {
        Assert.Equal("[[\"a\",\"b\"],[\"c\"]]", J("- - a\n  - b\n- - c\n"));
    }

    [Fact]
    public void BlockSequence_EmptyItemWithNestedMapping()
    {
        Assert.Equal("[{\"a\":1},null]", J("-\n  a: 1\n-\n"));
    }

    [Fact]
    public void EmptyValue_IsNull()
    {
        Assert.Equal("{\"a\":null,\"b\":1}", J("a:\nb: 1\n"));
    }

    [Fact]
    public void Root_PlainScalar()
    {
        Assert.Equal("\"hello world\"", J("hello world\n"));
    }

    [Fact]
    public void PlainScalar_MultiLineFolds()
    {
        Assert.Equal("{\"d\":\"one two three\",\"e\":1}", J("d: one\n  two\n  three\ne: 1\n"));
    }

    [Fact]
    public void PlainScalar_KeepsColonWithoutSpaceAndHash()
    {
        Assert.Equal("{\"url\":\"http://x:8080/a#frag\"}", J("url: http://x:8080/a#frag\n"));
    }

    [Fact]
    public void SequenceItemMapping_WithNestedBlockAndFlow()
    {
        Assert.Equal("[{\"name\":\"id\",\"schema\":{\"type\":\"integer\"},\"enum\":[1,2]},{\"name\":\"q\"}]",
            J("- name: id\n  schema:\n    type: integer\n  enum: [1,\n    2]\n- name: q\n"));
    }

    [Fact]
    public void DeeplyIndentedOpenApiShape_UsesIndentationNotColumns()
    {
        Assert.Equal("{\"a\":{\"b\":{\"c\":[{\"d\":\"e\"}]}},\"f\":1}", J("a:\n    b:\n       c:\n         -   d: e\nf: 1\n"));
    }

    [Fact]
    public void LargeRealisticDocument_ParsesQuickly()
    {
        var sb = new StringBuilder("paths:\n");
        for (var i = 0; i < 5000; i++)
        {
            sb.Append("  /p").Append(i).Append(":\n    get:\n      summary: 'Op ").Append(i).Append("'\n      tags: [t")
              .Append(i % 7).Append("]\n      responses:\n        '200':\n          description: ok\n");
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var node = MiniYamlReader.Read(sb.ToString(), out var w);
        sw.Stop();
        Assert.Empty(w);
        Assert.Equal(5000, node!["paths"]!.AsObject().Count);
        Assert.True(sw.ElapsedMilliseconds < 5000, sw.ElapsedMilliseconds.ToString());
    }

    // ------------------------------------------------------------------ flow collections

    [Fact]
    public void Flow_SequenceAndMapping()
    {
        Assert.Equal("{\"a\":[1,\"two\",true],\"b\":{\"x\":1,\"y\":\"z\"}}", J("a: [1, two, true]\nb: {x: 1, y: z}\n"));
    }

    [Fact]
    public void Flow_NestedAndMultiLine()
    {
        Assert.Equal("{\"a\":[{\"k\":[1,2]},[]],\"b\":{}}", J("a: [\n  {k: [1, 2]},\n  []\n]\nb: {}\n"));
    }

    [Fact]
    public void Flow_JsonDocumentIsAccepted()
    {
        Assert.Equal("{\"openapi\":\"3.0.0\",\"n\":[1,2.5,null]}", J("{\"openapi\": \"3.0.0\", \"n\": [1, 2.5, null]}"));
    }

    [Fact]
    public void Flow_TrailingCommaAndMissingValue()
    {
        Assert.Equal("{\"a\":[1,2],\"b\":{\"k\":null}}", J("a: [1, 2,]\nb: {k}\n"));
    }

    [Fact]
    public void Flow_SinglePairMappingInSequence()
    {
        Assert.Equal("[{\"a\":\"b\"},\"c\"]", J("[a: b, c]"));
    }

    [Fact]
    public void Flow_Unterminated_WarnsAndDoesNotThrow()
    {
        var json = J("a: [1, 2\n", out var w);
        Assert.Equal("{\"a\":[1,2]}", json);
        Assert.Contains(w, x => x.Contains("unterminated flow sequence"));
    }

    // ------------------------------------------------------------------ quoting

    [Fact]
    public void SingleQuoted_DoubledQuoteEscape()
    {
        Assert.Equal("{\"a\":\"it's # not a comment\"}", J("a: 'it''s # not a comment'\n"));
    }

    [Fact]
    public void DoubleQuoted_Escapes()
    {
        var node = MiniYamlReader.Read("a: \"tab\\tnl\\n\\\"q\\\" \\\\ \\u00e9 \\U0001F600 \\x41 \\_\\/\"\n", out var w);
        Assert.Empty(w);
        Assert.Equal("tab\tnl\n\"q\" \\ \u00e9 \U0001F600 A \u00A0/", node!["a"]!.GetValue<string>());
    }

    [Fact]
    public void DoubleQuoted_MultiLineFolding()
    {
        Assert.Equal("{\"a\":\"one two\\nthree\"}", J("a: \"one\n  two\n\n  three\"\n"));
    }

    [Fact]
    public void DoubleQuoted_EscapedLineBreakJoins()
    {
        Assert.Equal("{\"a\":\"abcdef\"}", J("a: \"abc\\\n  def\"\n"));
    }

    [Fact]
    public void QuotedKeys_AndQuotedNumbersStayStrings()
    {
        Assert.Equal("{\"200\":{\"d\":\"OK\"},\"a b\":\"1\"}", J("'200':\n  d: OK\n\"a b\": \"1\"\n"));
    }

    [Fact]
    public void QuotedValue_TrailingComment()
    {
        Assert.Equal("{\"a\":\"x\"}", J("a: \"x\"   # comment\n"));
    }

    // ------------------------------------------------------------------ block scalars

    [Fact]
    public void Literal_Clip()
    {
        Assert.Equal("{\"d\":\"line1\\n  indented\\nline3\\n\",\"e\":1}", J("d: |\n  line1\n    indented\n  line3\n\ne: 1\n"));
    }

    [Fact]
    public void Literal_Strip()
    {
        Assert.Equal("{\"d\":\"a\\nb\"}", J("d: |-\n  a\n  b\n\n"));
    }

    [Fact]
    public void Literal_Keep()
    {
        Assert.Equal("{\"d\":\"a\\nb\\n\\n\\n\"}", J("d: |+\n  a\n  b\n\n\n"));
    }

    [Fact]
    public void Folded_Clip()
    {
        Assert.Equal("{\"d\":\"one two\\nthree\\n\"}", J("d: >\n  one\n  two\n\n  three\n"));
    }

    [Fact]
    public void Folded_StripKeepsMoreIndentedLines()
    {
        Assert.Equal("{\"d\":\"a\\n  code\\nb\"}", J("d: >-\n  a\n    code\n  b\n"));
    }

    [Fact]
    public void BlockScalar_ExplicitIndentIndicator()
    {
        Assert.Equal("{\"d\":\"  x\\ny\\n\"}", J("d: |2\n    x\n  y\n"));
    }

    [Fact]
    public void BlockScalar_InSequence()
    {
        Assert.Equal("[\"a\\nb\\n\",\"c\"]", J("- |\n  a\n  b\n- c\n"));
    }

    // ------------------------------------------------------------------ comments and documents

    [Fact]
    public void Comments_AreIgnored()
    {
        Assert.Equal("{\"a\":1,\"b\":[\"x\"]}", J("# header\na: 1 # trailing\n\n  # indented comment\nb:\n  # before item\n  - x\n"));
    }

    [Fact]
    public void DocumentMarker_FirstDocumentOnly()
    {
        var json = J("%YAML 1.2\n---\na: 1\n---\nb: 2\n", out var w);
        Assert.Equal("{\"a\":1}", json);
        Assert.Contains(w, x => x.Contains("first YAML document"));
    }

    [Fact]
    public void DocumentEndMarker_StopsReading()
    {
        Assert.Equal("{\"a\":1}", J("a: 1\n...\nb: 2\n"));
    }

    [Fact]
    public void CrLfAndBom_AreHandled()
    {
        Assert.Equal("{\"a\":1,\"b\":\"x\"}", J("\uFEFFa: 1\r\nb: x\r\n"));
    }

    [Fact]
    public void EmptyAndCommentOnly_ReturnNull()
    {
        Assert.Null(MiniYamlReader.Read(string.Empty, out _));
        Assert.Null(MiniYamlReader.Read("# only a comment\n\n", out var w));
        Assert.Empty(w);
    }

    // ------------------------------------------------------------------ core schema

    [Theory]
    [InlineData("~", "null")]
    [InlineData("null", "null")]
    [InlineData("NULL", "null")]
    [InlineData("true", "true")]
    [InlineData("False", "false")]
    [InlineData("42", "42")]
    [InlineData("-7", "-7")]
    [InlineData("+7", "7")]
    [InlineData("0o17", "15")]
    [InlineData("0x1F", "31")]
    [InlineData("1.0", "1.0")]
    [InlineData("1.5e3", "1.5e3")]
    [InlineData(".5", "0.5")]
    [InlineData("12345678901234567890", "12345678901234567890")]
    [InlineData("yes", "\"yes\"")]
    [InlineData("off", "\"off\"")]
    [InlineData(".inf", "\".inf\"")]
    [InlineData("1.0.0", "\"1.0.0\"")]
    [InlineData("0x", "\"0x\"")]
    public void CoreSchema_PlainScalars(string scalar, string expectedJson)
    {
        Assert.Equal("{\"v\":" + expectedJson + "}", J("v: " + scalar + "\n"));
    }

    [Fact]
    public void CoreSchema_NumbersAreNumbers()
    {
        var node = MiniYamlReader.Read("a: 3\nb: 2.5\n", out _)!;
        Assert.Equal(3, node["a"]!.GetValue<long>());
        Assert.Equal(2.5, node["b"]!.GetValue<double>());
    }

    // ------------------------------------------------------------------ refusals

    [Fact]
    public void Anchor_IsRefusedAndNodeDropped()
    {
        var json = J("base: &b\n  x: 1\nother: 2\n", out var w);
        Assert.Equal("{\"other\":2}", json);
        Assert.Contains(w, x => x.Contains("anchors (&) are not supported"));
    }

    [Fact]
    public void Alias_IsRefusedAndNodeDropped()
    {
        var json = J("a: 1\nb: *a\nc: [*a, 3]\n", out var w);
        Assert.Equal("{\"a\":1,\"c\":[3]}", json);
        Assert.Contains(w, x => x.Contains("aliases (*) are not supported"));
    }

    [Fact]
    public void Tag_IsRefusedAndNodeDropped()
    {
        var json = J("a: !!str 5\nb: 6\n- ignored\n", out var w);
        Assert.StartsWith("{\"b\":6", json);
        Assert.Contains(w, x => x.Contains("tags (!) are not supported"));
    }

    [Fact]
    public void MergeKey_IsRefused()
    {
        var json = J("a:\n  <<: {x: 1}\n  y: 2\n", out var w);
        Assert.Equal("{\"a\":{\"y\":2}}", json);
        Assert.Contains(w, x => x.Contains("merge keys (<<) are not supported"));
    }

    [Fact]
    public void AnchoredSequenceItem_IsDropped()
    {
        var json = J("- &x a\n- b\n", out var w);
        Assert.Equal("[\"b\"]", json);
        Assert.NotEmpty(w);
    }

    [Fact]
    public void BillionLaughsStyle_DoesNotExpand()
    {
        var yaml = "a: &a [\"lol\",\"lol\"]\nb: &b [*a,*a,*a]\nc: &c [*b,*b,*b]\nd: [*c,*c,*c]\n";
        var node = MiniYamlReader.Read(yaml, out var w);
        Assert.NotNull(node);
        Assert.True(node!.ToJsonString().Length < 100);
        Assert.NotEmpty(w);
    }

    [Fact]
    public void DuplicateKey_LastWinsWithWarning()
    {
        var json = J("a: 1\na: 2\n", out var w);
        Assert.Equal("{\"a\":2}", json);
        Assert.Contains(w, x => x.Contains("duplicate key"));
    }

    [Fact]
    public void BadIndentation_WarnsAndContinues()
    {
        var json = J("a: 1\n    b: 2\nc: 3\n", out var w);
        Assert.Contains("\"c\":3", json);
        Assert.NotEmpty(w);
    }

    // ------------------------------------------------------------------ caps

    [Fact]
    public void Cap_Size2MB_ReturnsNull()
    {
        var big = "a: " + new string('x', MiniYamlReader.MaxBytes) + "\n";
        Assert.Null(MiniYamlReader.Read(big, out var w));
        Assert.Contains(w, x => x.Contains("2 MB"));
    }

    [Fact]
    public void Cap_Depth64_ReturnsNull()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 80; i++) sb.Append(new string(' ', i * 2)).Append('k').Append(i).Append(":\n");
        Assert.Null(MiniYamlReader.Read(sb.ToString(), out var w));
        Assert.Contains(w, x => x.Contains("depth"));
    }

    [Fact]
    public void Cap_FlowDepth_ReturnsNull()
    {
        Assert.Null(MiniYamlReader.Read(new string('[', 5000) + new string(']', 5000), out var w));
        Assert.Contains(w, x => x.Contains("depth"));
    }

    [Fact]
    public void Depth_Within64_IsAccepted()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 30; i++) sb.Append(new string(' ', i * 2)).Append('k').Append(i).Append(":\n");
        Assert.NotNull(MiniYamlReader.Read(sb.ToString(), out _));
    }

    [Fact]
    public void Cap_200kNodes_ReturnsNull()
    {
        var sb = new StringBuilder("[");
        for (var i = 0; i < 210_000; i++) sb.Append("1,");
        sb.Append(']');
        Assert.Null(MiniYamlReader.Read(sb.ToString(), out var w));
        Assert.Contains(w, x => x.Contains("200000 node"));
    }

    [Fact]
    public void RealisticOpenApiYaml_Parses()
    {
        var yaml = """
            openapi: 3.0.3
            info:
              title: Pet Store
              version: "1.0"
            paths:
              /pets/{id}:
                get:
                  tags: [pets]
                  summary: Get a pet
                  responses:
                    '200':
                      description: ok
                      content:
                        application/json:
                          schema:
                            $ref: '#/components/schemas/Pet'
            """;
        var node = MiniYamlReader.Read(yaml, out var w);
        Assert.Empty(w);
        Assert.Equal("#/components/schemas/Pet", node!["paths"]!["/pets/{id}"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>());
        Assert.Equal("1.0", node["info"]!["version"]!.GetValue<string>());
        Assert.Equal("pets", node["paths"]!["/pets/{id}"]!["get"]!["tags"]![0]!.GetValue<string>());
    }

    [Theory]
    [InlineData("a: \"unterminated\n")]
    [InlineData("a: 'x\n")]
    [InlineData("{a: [1, {b: }\n")]
    [InlineData("? complex\n: value\n")]
    [InlineData("- a\nb: c\n")]
    [InlineData("a:\n\t- tab\n")]
    [InlineData(":\n::\n- - - -\n")]
    [InlineData("a: \"\\q \\x4 \\uZZZZ\"\n")]
    [InlineData("|\n")]
    [InlineData("---\n---\n")]
    public void MalformedInput_NeverThrows(string yaml)
    {
        var ex = Record.Exception(() => MiniYamlReader.Read(yaml, out _));
        Assert.Null(ex);
    }

    [Fact]
    public void Deterministic_SameOutputTwice()
    {
        var yaml = "b: [1, 2]\na: {x: y}\nc: |\n  t\n";
        Assert.Equal(J(yaml), J(yaml));
        Assert.Equal("{\"b\":[1,2],\"a\":{\"x\":\"y\"},\"c\":\"t\\n\"}", J(yaml));
    }

    private static readonly string[] Fragments =
    {
        "a", ":", " ", "\n", "-", "- ", "  ", "[", "]", "{", "}", ",", "'", "\"", "\\", "#", "|", ">", "|-", ">+", "&x", "*x", "!t", "<<",
        "---", "...", "?", "\t", "1", "0x", "~", "true", "\\u00", "key: ", "  - ", "%",
    };

    [Property(MaxTest = 300)]
    public bool Fuzz_NeverThrows(int[] picks)
    {
        var sb = new StringBuilder();
        foreach (var p in picks ?? System.Array.Empty<int>()) sb.Append(Fragments[(int)((uint)p % (uint)Fragments.Length)]);
        try
        {
            var node = MiniYamlReader.Read(sb.ToString(), out var warnings);
            _ = node?.ToJsonString();
            return warnings != null;
        }
        catch
        {
            return false;
        }
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_RandomStrings_NeverThrow(NonNull<string> s)
    {
        try
        {
            var node = MiniYamlReader.Read(s.Get, out _);
            _ = node?.ToJsonString();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
