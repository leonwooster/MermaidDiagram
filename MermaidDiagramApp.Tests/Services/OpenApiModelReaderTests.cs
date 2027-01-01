using System.Text;
using System.Text.Json.Nodes;
using FsCheck;
using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>OpenApiModelReader: detection, JSON/YAML reading, refs, ordering.</summary>
public class OpenApiModelReaderTests
{
    internal const string PetStoreYaml = """
        openapi: 3.0.3
        info:
          title: Pet Store
          version: 1.2.0
        servers:
          - url: https://api.example.com/v1
          - url: https://staging.example.com/v1
        tags:
          - name: pets
        paths:
          /pets/{id}:
            delete:
              tags: [pets]
              operationId: deletePet
              responses:
                '204':
                  description: gone
            get:
              tags: [pets]
              summary: Get a pet by id
              operationId: getPet
              responses:
                default:
                  $ref: '#/components/responses/Error'
                '200':
                  description: ok
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Pet'
          /pets:
            post:
              tags: [pets]
              summary: Create a pet
              requestBody:
                $ref: '#/components/requestBodies/NewPet'
              responses:
                '201':
                  description: created
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Pet'
            get:
              tags: [pets]
              summary: List pets
              responses:
                '200':
                  description: ok
                  content:
                    application/json:
                      schema:
                        type: array
                        items:
                          $ref: '#/components/schemas/Pet'
          /health:
            get:
              responses:
                '200':
                  description: ok
          /orders:
            post:
              tags: [store]
              requestBody:
                content:
                  application/xml:
                    schema:
                      $ref: 'common.yaml#/components/schemas/Order'
              responses:
                '200':
                  description: ok
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Order'
        components:
          requestBodies:
            NewPet:
              content:
                application/json:
                  schema:
                    $ref: '#/components/schemas/NewPet'
          responses:
            Error:
              description: error
              content:
                application/json:
                  schema:
                    $ref: '#/components/schemas/Error'
          schemas:
            Pet:
              type: object
            NewPet:
              type: object
            Order:
              type: object
            Error:
              type: object
        """;

    internal static OpenApiModel PetStore()
    {
        var model = OpenApiModelReader.TryReadText(PetStoreYaml, out var warnings);
        Assert.NotNull(model);
        return model!;
    }

    // ------------------------------------------------------------------ Detect

    [Theory]
    [InlineData("openapi: 3.0.0\n", OpenApiDetection.OpenApi3)]
    [InlineData("openapi: \"3.1.0\"\n", OpenApiDetection.OpenApi3)]
    [InlineData("# comment\n'openapi': '3.0.2'\n", OpenApiDetection.OpenApi3)]
    [InlineData("{\n  \"openapi\": \"3.0.1\",\n  \"info\": {}\n}", OpenApiDetection.OpenApi3)]
    [InlineData("{\"openapi\":\"3.0.0\",\"info\":{}}", OpenApiDetection.OpenApi3)]
    [InlineData("swagger: \"2.0\"\n", OpenApiDetection.Swagger2)]
    [InlineData("{\"swagger\": \"2.0\"}", OpenApiDetection.Swagger2)]
    [InlineData("openapi: 2.0\n", OpenApiDetection.None)]
    [InlineData("name: my-app\nversion: 3.0\n", OpenApiDetection.None)]
    [InlineData("description: openapi: 3.0 is great\n", OpenApiDetection.None)]
    [InlineData("", OpenApiDetection.None)]
    public void Detect_Cases(string text, OpenApiDetection expected)
    {
        Assert.Equal(expected, OpenApiModelReader.Detect(text));
    }

    [Fact]
    public void Detect_OnlyLooksAtFirst4KB()
    {
        var text = "x: " + new string('a', 5000) + "\nopenapi: 3.0.0\n";
        Assert.Equal(OpenApiDetection.None, OpenApiModelReader.Detect(text));
    }

    // ------------------------------------------------------------------ TryReadText

    [Fact]
    public void TryReadText_Swagger2_ReturnsNullWithWarning()
    {
        Assert.Null(OpenApiModelReader.TryReadText("swagger: \"2.0\"\ninfo:\n  title: x\n", out var w));
        Assert.Equal(new[] { "Swagger 2.0 is not supported; convert to OpenAPI 3" }, w);
    }

    [Fact]
    public void TryReadText_NotOpenApi_ReturnsNull()
    {
        Assert.Null(OpenApiModelReader.TryReadText("a: 1\n", out var w));
        Assert.Empty(w);
    }

    [Fact]
    public void TryReadText_Unparsable_ReturnsNullWithWarning()
    {
        Assert.Null(OpenApiModelReader.TryReadText("'unterminated\nopenapi: 3.0.0\n", out var w));
        Assert.NotEmpty(w);
    }

    [Fact]
    public void TryReadText_Yaml_HeaderFields()
    {
        var model = PetStore();
        Assert.Equal("Pet Store", model.Title);
        Assert.Equal("1.2.0", model.Version);
        Assert.Equal(new[] { "https://api.example.com/v1", "https://staging.example.com/v1" }, model.Servers);
        Assert.Equal(new[] { "Error", "NewPet", "Order", "Pet" }, model.Schemas);
    }

    [Fact]
    public void Operations_OrderedByPathOrdinalThenMethodOrder()
    {
        var model = PetStore();
        Assert.Equal(
            new[] { "GET /health", "POST /orders", "GET /pets", "POST /pets", "GET /pets/{id}", "DELETE /pets/{id}" },
            model.Operations.Select(o => o.Method.ToUpperInvariant() + " " + o.Path));
    }

    [Fact]
    public void Operation_Fields()
    {
        var get = PetStore().Operations.Single(o => o.Path == "/pets/{id}" && o.Method == "get");
        Assert.Equal("getPet", get.OperationId);
        Assert.Equal("Get a pet by id", get.Summary);
        Assert.Equal(new[] { "pets" }, get.Tags);
        Assert.Null(get.RequestSchema);
        Assert.Equal(new[] { new OpenApiResponse("200", "Pet"), new OpenApiResponse("default", "Error") }, get.Responses);
    }

    [Fact]
    public void RequestBodyRef_ResolvesToSchemaName()
    {
        var post = PetStore().Operations.Single(o => o.Path == "/pets" && o.Method == "post");
        Assert.Equal("NewPet", post.RequestSchema);
        Assert.Equal("Pet", post.Responses.Single().Schema);
    }

    [Fact]
    public void ArrayOfRef_GetsBrackets()
    {
        var list = PetStore().Operations.Single(o => o.Path == "/pets" && o.Method == "get");
        Assert.Equal("Pet[]", list.Responses.Single().Schema);
    }

    [Fact]
    public void RemoteRef_IsRecordedNotFetched()
    {
        var model = PetStore();
        Assert.Equal(new[] { "common.yaml#/components/schemas/Order" }, model.RemoteRefs);
        Assert.Equal("Order", model.Operations.Single(o => o.Path == "/orders").RequestSchema);
        Assert.Contains(model.Warnings, w => w.Contains("remote $ref"));
    }

    [Fact]
    public void Untagged_HasEmptyTags()
    {
        Assert.Empty(PetStore().Operations.Single(o => o.Path == "/health").Tags);
    }

    [Fact]
    public void Json_And_Yaml_GiveSameModel()
    {
        const string json = """
            {
              "openapi": "3.1.0",
              "info": { "title": "Tiny", "version": "2" },
              "paths": {
                "/b": { "get": { "responses": { "200": { "description": "ok" } } } },
                "/a": { "put": { "tags": ["t"], "responses": { "200": { "description": "ok", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/A" } } } } } } }
              },
              "components": { "schemas": { "A": {} } }
            }
            """;
        const string yaml = """
            openapi: 3.1.0
            info: {title: Tiny, version: "2"}
            paths:
              /b:
                get:
                  responses: {'200': {description: ok}}
              /a:
                put:
                  tags: [t]
                  responses:
                    "200":
                      description: ok
                      content: {application/json: {schema: {$ref: '#/components/schemas/A'}}}
            components:
              schemas:
                A: {}
            """;
        var a = OpenApiModelReader.TryReadText(json, out _)!;
        var b = OpenApiModelReader.TryReadText(yaml, out _)!;
        Assert.Equal(Describe(a), Describe(b));
        Assert.Equal("Tiny|2|PUT /a t A|GET /b  -", Describe(a));
    }

    private static string Describe(OpenApiModel m) =>
        m.Title + "|" + m.Version + "|" + string.Join("|", m.Operations.Select(o =>
            o.Method.ToUpperInvariant() + " " + o.Path + " " + string.Join(",", o.Tags) + " " + (o.Responses.FirstOrDefault()?.Schema ?? "-")));

    [Fact]
    public void Read_NumericVersionKeepsText()
    {
        var model = OpenApiModelReader.TryReadText("openapi: 3.0.0\ninfo:\n  title: X\n  version: 1.0\npaths: {}\n", out _)!;
        Assert.Equal("1.0", model.Version);
    }

    [Fact]
    public void Read_MissingInfoAndPaths_Defaults()
    {
        var model = OpenApiModelReader.Read(JsonNode.Parse("{\"openapi\":\"3.0.0\"}")!);
        Assert.Equal("API", model.Title);
        Assert.Equal(string.Empty, model.Version);
        Assert.Empty(model.Operations);
        Assert.Contains(model.Warnings, w => w.Contains("no paths"));
    }

    [Fact]
    public void Read_NonObjectRoot_DoesNotThrow()
    {
        var model = OpenApiModelReader.Read(JsonNode.Parse("[1,2]")!);
        Assert.Empty(model.Operations);
        Assert.NotEmpty(model.Warnings);
    }

    [Fact]
    public void Read_WrongTypesEverywhere_DoesNotThrow()
    {
        var node = JsonNode.Parse("""
            {"openapi":"3.0.0","info":[1],"servers":{"a":1},"paths":{"/x":{"get":{"tags":"t","responses":[1],"requestBody":5}},"/y":[],"/z":{"post":"no"}},"components":{"schemas":[]}}
            """)!;
        var model = OpenApiModelReader.Read(node);
        Assert.Equal("API", model.Title);
        var op = Assert.Single(model.Operations);
        Assert.Equal("get", op.Method);
        Assert.Empty(op.Tags);
        Assert.Empty(op.Responses);
        Assert.Null(op.RequestSchema);
    }

    [Fact]
    public void Read_SelfReferentialRefs_DoNotLoop()
    {
        var node = JsonNode.Parse("""
            {"openapi":"3.0.0","paths":{"/x":{"get":{"responses":{"200":{"$ref":"#/components/responses/A"}}}}},
             "components":{"responses":{"A":{"$ref":"#/components/responses/A"}}}}
            """)!;
        var model = OpenApiModelReader.Read(node);
        Assert.Equal(new[] { new OpenApiResponse("200", null) }, model.Operations[0].Responses);
        Assert.Contains(model.Warnings, w => w.Contains("too long"));
    }

    [Fact]
    public void Read_AllOfAndEscapedPointer()
    {
        var node = JsonNode.Parse("""
            {"openapi":"3.0.0","paths":{"/x":{"post":{
              "requestBody":{"content":{"application/vnd.api+json":{"schema":{"allOf":[{"type":"object"},{"$ref":"#/components/schemas/A~1B"}]}}}},
              "responses":{"200":{"content":{"text/plain":{"schema":{"type":"string"}}}}}}}}}
            """)!;
        var op = OpenApiModelReader.Read(node).Operations.Single();
        Assert.Equal("A/B", op.RequestSchema);
        Assert.Null(op.Responses.Single().Schema);
    }

    [Fact]
    public void Read_SummaryWhitespaceIsNormalised_AndEmptyDropped()
    {
        var model = OpenApiModelReader.TryReadText("openapi: 3.0.0\npaths:\n  /x:\n    get:\n      summary: \"  a\\n  b  \"\n      operationId: ''\n", out _)!;
        Assert.Equal("a b", model.Operations[0].Summary);
        Assert.Null(model.Operations[0].OperationId);
    }

    [Fact]
    public void Read_ResponsesSortedOrdinal()
    {
        var model = OpenApiModelReader.TryReadText("openapi: 3.0.0\npaths:\n  /x:\n    get:\n      responses:\n        default: {}\n        '404': {}\n        '200': {}\n        2XX: {}\n", out _)!;
        Assert.Equal(new[] { "200", "2XX", "404", "default" }, model.Operations[0].Responses.Select(r => r.Status));
    }

    [Fact]
    public void Read_IsDeterministic()
    {
        var a = PetStore();
        var b = PetStore();
        Assert.Equal(a.Operations.Select(o => o.ToString()), b.Operations.Select(o => o.ToString()));
        Assert.Equal(a.Warnings, b.Warnings);
    }

    [Fact]
    public void TryReadText_YamlWithAnchors_WarnsButReads()
    {
        var model = OpenApiModelReader.TryReadText("openapi: 3.0.0\ninfo:\n  title: &t Anchored\npaths: {}\n", out var w);
        Assert.NotNull(model);
        Assert.Equal("API", model!.Title);
        Assert.Contains(w, x => x.Contains("anchors"));
    }

    [Fact]
    public void TryReadText_Oversized_ReturnsNull()
    {
        var text = "openapi: 3.0.0\nx: " + new string('a', OpenApiModelReader.MaxTextChars) + "\n";
        Assert.Null(OpenApiModelReader.TryReadText(text, out var w));
        Assert.Contains(w, x => x.Contains("2 MB"));
    }

    [Fact]
    public void TryReadText_BrokenJson_FallsBackToYaml()
    {
        var model = OpenApiModelReader.TryReadText("{\"openapi\": \"3.0.0\", info: {title: Loose}, \"paths\": {}}", out _);
        Assert.NotNull(model);
        Assert.Equal("Loose", model!.Title);
    }

    private static readonly string[] Fragments =
    {
        "openapi: 3.0.0\n", "paths:\n", "  /p:\n", "    get:\n", "      tags: [a]\n", "      responses:\n", "        '200':\n",
        "          $ref: '#/components/responses/R'\n", "components:\n", "  schemas:\n", "    S: {}\n", "{", "}", "[", "]", "\"", ":", "\n", " ",
        "$ref: x.yaml\n", "      requestBody: 5\n",
    };

    [Property(MaxTest = 200)]
    public bool Fuzz_TryReadText_NeverThrows(int[] picks)
    {
        var sb = new StringBuilder("openapi: 3.0.0\n");
        foreach (var p in picks ?? System.Array.Empty<int>()) sb.Append(Fragments[(int)((uint)p % (uint)Fragments.Length)]);
        try
        {
            OpenApiModelReader.TryReadText(sb.ToString(), out var w);
            OpenApiModelReader.Detect(sb.ToString());
            return w != null;
        }
        catch
        {
            return false;
        }
    }
}
