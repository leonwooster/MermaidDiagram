using System.Reflection;
using FsCheck.Xunit;
using MermaidDiagramApp.Models;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// v2.0 P2 generator: new modes (ProjectDependencies / ApiSequence / ApiEndpoints), Auto rules,
/// single-file import, embedded metadata + inputs hash, TS type aliases, tsconfig paths, CLI names,
/// settings keys, and the C8 guarantee that the v1.9 snapshot outputs stay byte-identical.
/// </summary>
public class CodebaseGeneratorV200Tests
{
    private static readonly string Root = InMemoryCodebaseFileSource.Root;

    internal const string PetsYaml = """
        openapi: 3.0.3
        info:
          title: Pet Store
          version: 1.0.0
        paths:
          /pets:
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
            post:
              tags: [pets]
              requestBody:
                content:
                  application/json:
                    schema:
                      $ref: '#/components/schemas/Pet'
              responses:
                '201':
                  description: created
          /stores/{id}:
            get:
              tags: [stores]
              responses:
                '200':
                  description: ok
        components:
          schemas:
            Pet:
              type: object
        """;

    internal const string OrdersJson = """
        {
          "openapi": "3.1.0",
          "info": { "title": "Orders", "version": "2" },
          "paths": {
            "/orders": { "get": { "responses": { "200": { "description": "ok" } } } }
          }
        }
        """;

    private const string Swagger2 = "swagger: \"2.0\"\ninfo:\n  title: Old\n  version: 1\npaths: {}\n";

    private static string Snapshot(string name) =>
        (string)typeof(CodebaseMermaidGeneratorServiceTests).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;

    private static string Expected(string snapshotName) => Snapshot(snapshotName).ReplaceLineEndings("\n") + "\n";

    private static async Task<(CodebaseGenerationResult Result, InMemoryCodebaseFileSource Source)> RunAsync(
        Dictionary<string, string> files, CodebaseGenerationOptions? options = null)
    {
        var source = new InMemoryCodebaseFileSource(files);
        var result = await new CodebaseMermaidGeneratorService(source).GenerateAsync(options ?? new CodebaseGenerationOptions(Root));
        return (result, source);
    }

    private static CodebaseGenerationOptions Options(CodebaseDiagramMode mode = CodebaseDiagramMode.Auto) => new(Root) { Mode = mode };

    private static Dictionary<string, string> With(Dictionary<string, string> files, params (string Path, string Text)[] extra)
    {
        var copy = new Dictionary<string, string>(files);
        foreach (var (path, text) in extra) copy[path] = text;
        return copy;
    }

    // ------------------------------------------------------------------ C8: old snapshots unchanged

    public static TheoryData<string, string, CodebaseDiagramMode> OldSnapshotCases => new()
    {
        { "er", "ErSnapshot", CodebaseDiagramMode.ErDiagram },
        { "class", "ClassSnapshot", CodebaseDiagramMode.ClassDiagram },
        { "dependency", "DependencySnapshot", CodebaseDiagramMode.DependencyGraph },
        { "folder", "FolderSnapshot", CodebaseDiagramMode.FolderArchitecture },
    };

    private static Dictionary<string, string> OldFixture(string name) => name switch
    {
        "er" => CodebaseMermaidGeneratorServiceTests.ErFixture(),
        "class" => CodebaseMermaidGeneratorServiceTests.ClassFixture(),
        "dependency" => CodebaseMermaidGeneratorServiceTests.DependencyFixture(),
        _ => CodebaseMermaidGeneratorServiceTests.FolderFixture()
    };

    [Theory]
    [MemberData(nameof(OldSnapshotCases))]
    public async Task OldSnapshots_ExplicitMode_AreByteIdentical(string fixture, string snapshot, CodebaseDiagramMode mode)
    {
        var (result, _) = await RunAsync(OldFixture(fixture), Options(mode) with { IncludeExternalDependencies = true });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(Expected(snapshot), result.MermaidSource);
    }

    [Theory]
    [MemberData(nameof(OldSnapshotCases))]
    public async Task OldSnapshots_AutoMode_ResolveTheSameAndAreIdentical(string fixture, string snapshot, CodebaseDiagramMode mode)
    {
        var (result, _) = await RunAsync(OldFixture(fixture), Options() with { IncludeExternalDependencies = true });

        Assert.Equal(mode, result.ResolvedMode);
        Assert.Equal(Expected(snapshot), result.MermaidSource);
    }

    [Theory]
    [InlineData("er", "ErSnapshot", CodebaseDiagramMode.ErDiagram, 3)]
    [InlineData("class", "ClassSnapshot", CodebaseDiagramMode.ClassDiagram, 7)]
    [InlineData("dependency", "DependencySnapshot", CodebaseDiagramMode.DependencyGraph, 6)]
    public async Task OldModes_WithNewKindFiles_DrawTheSameDiagram_AndCountLikeV19(string fixture, string snapshot, CodebaseDiagramMode mode, int oldCount)
    {
        // .sln/.csproj/OpenAPI files are plain walked files for the old modes (as in v1.9): they are
        // listed in "N files" exactly as before, never parsed into the diagram, never counted as skipped.
        var files = With(OldFixture(fixture),
            ("Shop.sln", CodebaseProjectParsersTests.Sln),
            ("src/App/App.csproj", "<Project>\0binary</Project>"),
            ("api/openapi.yaml", PetsYaml));

        foreach (var options in new[] { Options(mode), Options() })
        {
            var (result, _) = await RunAsync(files, options with { IncludeExternalDependencies = true });
            var expected = Expected(snapshot).Replace($", {oldCount} files)", $", {oldCount + 3} files)", StringComparison.Ordinal);

            Assert.Equal(mode, result.ResolvedMode);
            Assert.Equal(expected, result.MermaidSource);
            Assert.Equal(oldCount + 3, result.Stats.FilesScanned);
            Assert.DoesNotContain(result.Warnings, w => w.Contains("OpenAPI", StringComparison.Ordinal) || w.Contains(".csproj", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task OldModes_UnreadableSideFiles_DoNotChangeSkipCounts()
    {
        var baseline = await RunAsync(CodebaseMermaidGeneratorServiceTests.ClassFixture(), Options(CodebaseDiagramMode.ClassDiagram));
        var withSide = await RunAsync(With(CodebaseMermaidGeneratorServiceTests.ClassFixture(), ("x/X.csproj", "\0\0"), ("y.json", "\0")), Options());

        Assert.Equal(baseline.Result.Stats.FilesSkipped, withSide.Result.Stats.FilesSkipped);
        Assert.Equal(baseline.Result.Stats.FilesScanned + 2, withSide.Result.Stats.FilesScanned);
    }

    [Fact]
    public async Task ExplicitOldMode_DoesNotReadSideFiles()
    {
        var (_, source) = await RunAsync(With(CodebaseMermaidGeneratorServiceTests.ClassFixture(), ("App.csproj", "<Project />"), ("openapi.yaml", PetsYaml)), Options(CodebaseDiagramMode.ClassDiagram));

        Assert.DoesNotContain("App.csproj", source.ReadFiles);
        Assert.DoesNotContain("openapi.yaml", source.ReadFiles);
    }

    [Fact]
    public async Task EmbedMetadataOff_IsTheDefault()
    {
        var (result, _) = await RunAsync(CodebaseMermaidGeneratorServiceTests.ClassFixture());
        Assert.DoesNotContain("mermaid-import", result.MermaidSource);
        Assert.False(new CodebaseGenerationOptions("x").EmbedImportMetadata);
        Assert.Null(new CodebaseGenerationOptions("x").SourceFile);
    }

    // ------------------------------------------------------------------ Project dependencies

    [Fact]
    public async Task ProjectDependencies_FromFolder()
    {
        var files = With(CodebaseProjectParsersTests.SolutionFixture(), ("README.md", "# shop"), ("src/Shop.Web/Program.cs", "class Program {}"));
        var (result, _) = await RunAsync(files, Options(CodebaseDiagramMode.ProjectDependencies) with { IncludeExternalDependencies = true });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.StartsWith("%% Generated by MermaidDiagram from \"shop\" (Project Dependencies, 4 files)\nflowchart LR\n", result.MermaidSource);
        Assert.Contains("n1[\"Shop.Core<br/>net8.0, netstandard2.0\"]", result.MermaidSource);
        Assert.Contains("  n3 --> n1\n", result.MermaidSource);
        Assert.Contains("-.-> x1", result.MermaidSource);
        Assert.Equal(4, result.Stats.FilesScanned);
        Assert.Equal(6, result.Stats.NodeCount);
    }

    [Fact]
    public async Task ProjectDependencies_WithoutExternals_HasNoPackages()
    {
        var (result, _) = await RunAsync(CodebaseProjectParsersTests.SolutionFixture(), Options(CodebaseDiagramMode.ProjectDependencies));
        Assert.DoesNotContain("x1", result.MermaidSource);
    }

    [Fact]
    public async Task ProjectDependencies_NoProjects_FailsWithMessage()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { ["a.cs"] = "class A {}" }, Options(CodebaseDiagramMode.ProjectDependencies));
        Assert.False(result.Success);
        Assert.Equal("No .sln, .slnx or .csproj projects were found.", result.ErrorMessage);
    }

    [Fact]
    public async Task ProjectDependencies_CycleWarning_Surfaces()
    {
        var files = new Dictionary<string, string>
        {
            ["A/A.csproj"] = "<Project><ItemGroup><ProjectReference Include=\"..\\B\\B.csproj\" /></ItemGroup></Project>",
            ["B/B.csproj"] = "<Project><ItemGroup><ProjectReference Include=\"..\\A\\A.csproj\" /></ItemGroup></Project>",
        };
        var (result, _) = await RunAsync(files);

        Assert.Equal(CodebaseDiagramMode.ProjectDependencies, result.ResolvedMode);
        Assert.Contains("Project reference cycle: A → B → A", result.Warnings);
    }

    // ------------------------------------------------------------------ OpenAPI

    [Fact]
    public async Task ApiSequence_FromYamlSpec()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { ["api/openapi.yaml"] = PetsYaml, ["src/a.cs"] = "class A {}" }, Options(CodebaseDiagramMode.ApiSequence));

        Assert.True(result.Success, result.ErrorMessage);
        var lines = result.MermaidSource.Split('\n');
        Assert.Equal("%% Generated by MermaidDiagram from \"Pet Store\" (API Sequence, 1 file)", lines[0]);
        Assert.Equal("sequenceDiagram", lines[1]);
        Assert.Equal("  actor a1 as Client", lines[2]);
        Assert.Contains("  participant a2 as pets", lines);
        Assert.Contains("  participant a3 as stores", lines);
        Assert.Contains("  a1->>+a2: GET /pets", lines);
        Assert.EndsWith("\n", result.MermaidSource);
        Assert.Equal(1, result.Stats.FilesScanned);
        Assert.Equal(new[] { "api/openapi.yaml" }, result.InputFiles);
    }

    [Fact]
    public async Task ApiEndpoints_FromJsonSpec()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { ["orders.json"] = OrdersJson }, Options(CodebaseDiagramMode.ApiEndpoints));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.StartsWith("%% Generated by MermaidDiagram from \"Orders\" (API Endpoints, 1 file)\nflowchart LR\n", result.MermaidSource);
        Assert.Contains("e1[\"GET /orders\"]", result.MermaidSource);
    }

    [Fact]
    public async Task Api_ChoosesTheSpecWithMostOperations_AndWarns()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { ["a/orders.json"] = OrdersJson, ["b/pets.yaml"] = PetsYaml }, Options(CodebaseDiagramMode.ApiEndpoints));

        Assert.StartsWith("%% Generated by MermaidDiagram from \"Pet Store\"", result.MermaidSource);
        Assert.Contains("Found 2 OpenAPI specifications; using b/pets.yaml.", result.Warnings);
    }

    [Fact]
    public async Task Api_Swagger2_IsWarnedAndExplicitModeFails()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { ["swagger.yaml"] = Swagger2 }, Options(CodebaseDiagramMode.ApiSequence));

        Assert.False(result.Success);
        Assert.Equal("No OpenAPI 3 specification with operations was found (.json, .yaml or .yml).", result.ErrorMessage);
        Assert.Contains(result.Warnings, w => w.Contains("Swagger 2.0 is not supported; convert to OpenAPI 3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Api_IgnoresPackageJsonAndNonSpecs()
    {
        var (result, source) = await RunAsync(new Dictionary<string, string> { ["package.json"] = "{\"openapi\":\"3.0.0\"}", ["config.yml"] = "a: 1\n" }, Options(CodebaseDiagramMode.ApiSequence));

        Assert.False(result.Success);
        Assert.DoesNotContain("package.json", source.ReadFiles);
        Assert.Contains("config.yml", source.ReadFiles);
    }

    // ------------------------------------------------------------------ Auto rules

    [Fact]
    public async Task Auto_OpenApiWinsOverProjects_BeforeFolderFallback()
    {
        var files = With(CodebaseProjectParsersTests.SolutionFixture(), ("api/openapi.yaml", PetsYaml));
        var (result, _) = await RunAsync(files);
        Assert.Equal(CodebaseDiagramMode.ApiEndpoints, result.ResolvedMode);
    }

    [Fact]
    public async Task Auto_TwoProjects_GiveProjectDependencies()
    {
        var (result, _) = await RunAsync(CodebaseProjectParsersTests.SolutionFixture());
        Assert.Equal(CodebaseDiagramMode.ProjectDependencies, result.ResolvedMode);
        Assert.StartsWith("%% Generated by MermaidDiagram from \"shop\" (Project Dependencies, 4 files)", result.MermaidSource);
    }

    [Fact]
    public async Task Auto_OneProject_StaysFolderArchitecture()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { ["App/App.csproj"] = "<Project />", ["App/readme.md"] = "x" });
        Assert.Equal(CodebaseDiagramMode.FolderArchitecture, result.ResolvedMode);
        Assert.Contains("(Folder Architecture, 2 files)", result.MermaidSource);
    }

    [Fact]
    public async Task Auto_ExistingRulesRunFirst()
    {
        var files = With(CodebaseMermaidGeneratorServiceTests.ClassFixture(), ("api/openapi.yaml", PetsYaml), ("A/A.csproj", "<Project />"), ("B/B.csproj", "<Project />"));
        var (result, _) = await RunAsync(files);
        Assert.Equal(CodebaseDiagramMode.ClassDiagram, result.ResolvedMode);
    }

    [Theory]
    [InlineData(0, 0, 0, 1, 0, CodebaseDiagramMode.ApiEndpoints)]
    [InlineData(0, 0, 0, 1, 5, CodebaseDiagramMode.ApiEndpoints)]
    [InlineData(0, 0, 0, 0, 2, CodebaseDiagramMode.ProjectDependencies)]
    [InlineData(0, 0, 0, 0, 1, CodebaseDiagramMode.FolderArchitecture)]
    [InlineData(5, 0, 0, 1, 2, CodebaseDiagramMode.ClassDiagram)]
    [InlineData(0, 0, 3, 1, 2, CodebaseDiagramMode.DependencyGraph)]
    [InlineData(0, 2, 0, 1, 2, CodebaseDiagramMode.ErDiagram)]
    public void DetectMode_NewRules(int types, int sqlTables, int importEdges, int operations, int projects, CodebaseDiagramMode expected)
    {
        var inventory = new CodebaseInventory(10, 0, sqlTables, types, 0, importEdges) { OpenApiOperationCount = operations, ProjectCount = projects };
        Assert.Equal(expected, CodebaseMermaidGeneratorService.DetectMode(inventory));
    }

    [Theory]
    [InlineData(CodebaseDiagramMode.ProjectDependencies, "Project Dependencies")]
    [InlineData(CodebaseDiagramMode.ApiSequence, "API Sequence")]
    [InlineData(CodebaseDiagramMode.ApiEndpoints, "API Endpoints")]
    public void DisplayNames_ForNewModes(CodebaseDiagramMode mode, string expected) =>
        Assert.Equal(expected, CodebaseMermaidGeneratorService.GetDisplayName(mode));

    [Fact]
    public void EnumOrdinals_AreAppendOnly()
    {
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, Enum.GetValues<CodebaseDiagramMode>().Select(m => (int)m));
        Assert.Equal(CodebaseDiagramMode.FolderArchitecture, (CodebaseDiagramMode)4);
        Assert.Equal(CodebaseDiagramMode.ApiEndpoints, (CodebaseDiagramMode)7);
    }

    // ------------------------------------------------------------------ single-file import

    [Fact]
    public async Task SingleFile_ParsesOnlyThatFile()
    {
        var files = CodebaseMermaidGeneratorServiceTests.ClassFixture();
        var (result, source) = await RunAsync(files, new CodebaseGenerationOptions(Root + "/src/Domain")
        {
            SourceFile = Root + "/src/Domain/Order.cs",
            Mode = CodebaseDiagramMode.ClassDiagram
        });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.StartsWith("%% Generated by MermaidDiagram from \"Order.cs\" (Class Diagram, 1 file)\nclassDiagram\n", result.MermaidSource);
        Assert.Contains("[\"Order\"]", result.MermaidSource);
        Assert.DoesNotContain("OrderRepository", result.MermaidSource);
        Assert.Equal(new[] { "src/Domain/Order.cs" }, source.ReadFiles);
        Assert.Empty(source.EnumeratedDirectories);
        Assert.Equal(new[] { "Order.cs" }, result.InputFiles);
    }

    [Fact]
    public async Task SingleFile_OpenApiYaml_AutoGivesEndpoints()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { ["api/pets.yaml"] = PetsYaml }, new CodebaseGenerationOptions(Root + "/api") { SourceFile = Root + "/api/pets.yaml" });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(CodebaseDiagramMode.ApiEndpoints, result.ResolvedMode);
        Assert.StartsWith("%% Generated by MermaidDiagram from \"Pet Store\" (API Endpoints, 1 file)", result.MermaidSource);
    }

    [Fact]
    public async Task SingleFile_Solution_ReadsItsListedProjects()
    {
        var (result, source) = await RunAsync(CodebaseProjectParsersTests.SolutionFixture(), new CodebaseGenerationOptions(Root) { SourceFile = Root + "/Shop.sln" });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(CodebaseDiagramMode.ProjectDependencies, result.ResolvedMode);
        Assert.StartsWith("%% Generated by MermaidDiagram from \"Shop.sln\" (Project Dependencies, 4 files)", result.MermaidSource);
        Assert.Contains("src/Shop.Web/Shop.Web.csproj", source.ReadFiles);
        Assert.Contains("  n3 --> n1\n", result.MermaidSource);
    }

    [Fact]
    public async Task SingleFile_Csproj_DrawsItsReferences()
    {
        var (result, _) = await RunAsync(CodebaseProjectParsersTests.SolutionFixture(),
            new CodebaseGenerationOptions(Root + "/tests/Shop.Tests") { SourceFile = Root + "/tests/Shop.Tests/Shop.Tests.csproj", Mode = CodebaseDiagramMode.ProjectDependencies });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("(Project Dependencies, 1 file)", result.MermaidSource);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(result.MermaidSource, " --> ").Count);
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("tsconfig.json")]
    [InlineData("logo.png")]
    public async Task SingleFile_UnsupportedType_Fails(string name)
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { [name] = "x" }, new CodebaseGenerationOptions(Root) { SourceFile = Root + "/" + name });
        Assert.False(result.Success);
        Assert.StartsWith("Choose a supported file", result.ErrorMessage);
    }

    [Fact]
    public async Task SingleFile_MissingFile_Fails()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string>(), new CodebaseGenerationOptions(Root) { SourceFile = Root + "/missing.cs" });
        Assert.False(result.Success);
        Assert.StartsWith("Couldn't read the file", result.ErrorMessage);
    }

    [Fact]
    public async Task SingleFile_OnDisk_Works()
    {
        var root = Path.Combine(Path.GetTempPath(), "md200-single-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "Shapes.cs");
            File.WriteAllText(file, "public class Shape {} public class Circle : Shape {} public class Square : Shape {}");
            var result = await new CodebaseMermaidGeneratorService().GenerateAsync(new CodebaseGenerationOptions(root) { SourceFile = file });

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(CodebaseDiagramMode.ClassDiagram, result.ResolvedMode);
            Assert.Contains("\"Shapes.cs\"", result.MermaidSource.Split('\n')[0]);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void SingleFileSource_SplitsRootAndName()
    {
        var source = new SingleFileCodebaseFileSource("/a/b/c.yaml", new InMemoryCodebaseFileSource(new Dictionary<string, string>()));
        Assert.Equal(("/a/b", "c.yaml", true), (source.Root, source.FileName, source.IsSupported));
        Assert.Single(source.Enumerate(source.Root, (_, _) => true, 1, CancellationToken.None));
        Assert.Empty(source.Enumerate(source.Root, (_, _) => false, 1, CancellationToken.None));
        Assert.Equal(13, SingleFileCodebaseFileSource.SupportedExtensions.Count);
    }

    // ------------------------------------------------------------------ metadata + inputs hash

    [Fact]
    public async Task EmbedMetadata_WritesLine2WithResolvedModeAndHash()
    {
        var (result, _) = await RunAsync(CodebaseMermaidGeneratorServiceTests.ClassFixture(), Options() with { EmbedImportMetadata = true });

        var lines = result.MermaidSource.Split('\n');
        Assert.StartsWith("%% Generated by MermaidDiagram from \"shop\" (Class Diagram, 7 files)", lines[0]);
        Assert.StartsWith("%% mermaid-import: v=1 ", lines[1]);
        Assert.Equal("classDiagram", lines[2]);
        Assert.True(ImportMetadataService.TryParse(result.MermaidSource, out var meta, out var error), error);
        Assert.Equal(CodebaseDiagramMode.ClassDiagram, meta.Mode);
        Assert.Equal(ImportSourceKind.Folder, meta.Kind);
        Assert.Equal(Root, meta.Source);
        Assert.Equal(result.InputsHash, meta.InputsHash);
        Assert.Matches("^[0-9a-f]{16}$", result.InputsHash);

        // Without the line the rest is the v1.9 snapshot.
        Assert.Equal(Expected("ClassSnapshot"), string.Join("\n", lines.Where((_, i) => i != 1)));
    }

    [Fact]
    public async Task EmbedMetadata_SingleFile_IsKindFile()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { ["api/pets.yaml"] = PetsYaml },
            new CodebaseGenerationOptions(Root + "/api") { SourceFile = Root + "/api/pets.yaml", Mode = CodebaseDiagramMode.ApiSequence, EmbedImportMetadata = true });

        Assert.True(ImportMetadataService.TryParse(result.MermaidSource, out var meta, out _));
        Assert.Equal((ImportSourceKind.File, Root + "/api/pets.yaml", CodebaseDiagramMode.ApiSequence), (meta.Kind, meta.Source, meta.Mode));
        Assert.Equal("sequenceDiagram", result.MermaidSource.Split('\n')[2]);
    }

    [Fact]
    public async Task InputsHash_MatchesTheSpecFormula()
    {
        var files = CodebaseMermaidGeneratorServiceTests.ClassFixture();
        var (result, _) = await RunAsync(files, Options(CodebaseDiagramMode.ClassDiagram));
        var expected = ImportMetadataService.ComputeInputsHash(files.Where(f => f.Key.EndsWith(".cs", StringComparison.Ordinal)).Select(f => (f.Key, (string?)ImportMetadataService.Sha256Hex(f.Value))));

        Assert.Equal(expected, result.InputsHash);
        Assert.Equal(files.Keys.Where(k => k.EndsWith(".cs", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal), result.InputFiles);
    }

    [Fact]
    public async Task InputsHash_IsDeterministic_ChangesWithContributingFilesOnly()
    {
        var files = CodebaseMermaidGeneratorServiceTests.ClassFixture();
        files["notes.txt"] = "v1";
        var a = (await RunAsync(files, Options(CodebaseDiagramMode.ClassDiagram))).Result.InputsHash;
        var b = (await RunAsync(files.Reverse().ToDictionary(p => p.Key, p => p.Value), Options(CodebaseDiagramMode.ClassDiagram))).Result.InputsHash;
        files["notes.txt"] = "v2";
        var c = (await RunAsync(files, Options(CodebaseDiagramMode.ClassDiagram))).Result.InputsHash;
        files["src/Domain/Customer.cs"] += "// edit\n";
        var d = (await RunAsync(files, Options(CodebaseDiagramMode.ClassDiagram))).Result.InputsHash;

        Assert.Equal(a, b);
        Assert.Equal(a, c);
        Assert.NotEqual(a, d);
    }

    [Fact]
    public async Task InputsHash_FolderMode_DependsOnNamesNotContent()
    {
        var files = CodebaseMermaidGeneratorServiceTests.FolderFixture();
        var a = (await RunAsync(files, Options(CodebaseDiagramMode.FolderArchitecture))).Result.InputsHash;
        files["docs/guide.md"] = "changed";
        var b = (await RunAsync(files, Options(CodebaseDiagramMode.FolderArchitecture))).Result.InputsHash;
        files["docs/new.md"] = "new";
        var c = (await RunAsync(files, Options(CodebaseDiagramMode.FolderArchitecture))).Result.InputsHash;

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    // ------------------------------------------------------------------ detected inputs

    [Fact]
    public async Task DetectInputs_CountsKindsWithoutParsing()
    {
        var files = With(CodebaseProjectParsersTests.SolutionFixture(), ("api/openapi.yaml", PetsYaml), ("src/a.cs", "class A {}"), ("src/b.cs", "class B {}"), ("web/x.ts", ""), ("other.yaml", "a: 1"));
        var source = new InMemoryCodebaseFileSource(files);
        var detected = await new CodebaseMermaidGeneratorService(source).DetectInputsAsync(new CodebaseGenerationOptions(Root));

        Assert.Equal((2, 1, 1, 3, 1), (detected.CSharpFiles, detected.ScriptFiles, detected.Solutions, detected.Projects, detected.OpenApiSpecs));
        Assert.Equal("Found: 2 C# files, 1 TS/JS file, 1 solution, 3 projects, 1 OpenAPI spec", detected.ToDisplayText());
        Assert.DoesNotContain("src/a.cs", source.ReadFiles);
    }

    [Fact]
    public void DetectedInputs_EmptyText() =>
        Assert.Equal("Found: no supported files", CodebaseDetectedInputs.Empty.ToDisplayText());

    // ------------------------------------------------------------------ TS type aliases + tsconfig paths

    [Fact]
    public async Task TsTypeAlias_ObjectLiteral_BecomesTypeClass()
    {
        var files = new Dictionary<string, string>
        {
            ["src/models.ts"] = "export type User = {\n  id: number;\n  name?: string,\n  tags: string[]\n};\ntype Id = string | number;\ntype Both = { a: string } & { b: string };\nexport type Box<T> = { value: T };\n",
        };
        var (result, _) = await RunAsync(files, Options(CodebaseDiagramMode.ClassDiagram));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("class c2[\"User\"] {\n    <<type>>\n    +number id\n    +string name\n", result.MermaidSource);
        Assert.Contains("class c1~T~[\"Box\"] {\n    <<type>>", result.MermaidSource);
        Assert.DoesNotContain("\"Id\"", result.MermaidSource);
        Assert.DoesNotContain("\"Both\"", result.MermaidSource);
    }

    [Fact]
    public void TsTypeAlias_ImportTypeIsNotAnAlias()
    {
        var types = CodebaseTypeParsers.ParseTypeScript("import type { Opts } from './o';\nexport type { Opts };\nconst type = 1;\n", "a.ts");
        Assert.Empty(types);
    }

    [Fact]
    public void TsTypeAlias_ImplementedByClass_IsRealization()
    {
        var text = "type Shape = { area(): number };\nclass Circle implements Shape { area(): number { return 1; } }\nclass Square implements Shape { area(): number { return 2; } }\n";
        var model = CodebaseTypeParsers.BuildTypeModel(new[] { CodebaseSourceFile.Parse("s.ts", CodebaseSourceKind.JavaScript, text) });
        Assert.Equal(2, model.Relations.Count(r => r.Kind == TypeRelationKind.Realization));
    }

    private static DependencyModel Graph(params (string Path, string Text)[] files)
    {
        var sources = files
            .Where(f => CodebaseSourceFile.Classify(f.Path) != CodebaseSourceKind.None)
            .Select(f => CodebaseSourceFile.Parse(f.Path, CodebaseSourceFile.Classify(f.Path), f.Text));
        return CodebaseImportParsers.BuildDependencyModel(sources, files.Select(f => f.Path).ToList(), false);
    }

    [Fact]
    public void TsConfigPaths_WildcardResolves_AndWarningGoes()
    {
        var model = Graph(
            ("tsconfig.json", "{\n  // comment\n  \"compilerOptions\": { \"baseUrl\": \".\", \"paths\": { \"@/*\": [\"src/*\"], }, },\n}"),
            ("src/app.ts", "import { x } from '@/lib/x';"),
            ("src/lib/x.ts", "export const x = 1;"));

        Assert.Contains(("f:src/app.ts", "f:src/lib/x.ts"), model.Edges);
        Assert.DoesNotContain(CodebaseImportParsers.PathAliasWarning, model.Warnings);
    }

    [Fact]
    public void TsConfigPaths_ExactPatternAndIndexFile()
    {
        var model = Graph(
            ("web/tsconfig.json", "{ \"compilerOptions\": { \"baseUrl\": \"src\", \"paths\": { \"config\": [\"settings/index\"], \"@ui/*\": [\"components/*\"] } } }"),
            ("web/src/main.ts", "import c from 'config';\nimport b from '@ui/button';"),
            ("web/src/settings/index.ts", ""),
            ("web/src/components/button/index.tsx", ""));

        Assert.Contains(("f:web/src/main.ts", "f:web/src/settings/index.ts"), model.Edges);
        Assert.Contains(("f:web/src/main.ts", "f:web/src/components/button/index.tsx"), model.Edges);
    }

    [Fact]
    public void TsConfigPaths_UnresolvedAlias_KeepsWarning()
    {
        var model = Graph(
            ("tsconfig.json", "{ \"compilerOptions\": { \"paths\": { \"@/*\": [\"src/*\"] } } }"),
            ("src/a.ts", "import { x } from '@/lib/x';\nimport { y } from '@/missing';"),
            ("src/lib/x.ts", ""));

        Assert.Contains(("f:src/a.ts", "f:src/lib/x.ts"), model.Edges);
        Assert.Contains(CodebaseImportParsers.PathAliasWarning, model.Warnings);
    }

    [Fact]
    public void TsConfigPaths_LongestPrefixWins_AndRootEscapeIsIgnored()
    {
        var config = CodebaseImportParsers.ParseTsConfigPaths("{ \"compilerOptions\": { \"paths\": { \"@/*\": [\"src/*\"], \"@/core/*\": [\"core/*\"], \"up/*\": [\"../../*\"] } } }", "tsconfig.json");
        var files = new HashSet<string>(new[] { "core/a.ts", "src/core/a.ts" }, StringComparer.Ordinal);

        Assert.Equal("core/a.ts", CodebaseImportParsers.ResolvePathAlias("@/core/a", config, files, out var matched));
        Assert.True(matched);
        Assert.Null(CodebaseImportParsers.ResolvePathAlias("up/x", config, files, out var escaped));
        Assert.True(escaped);
        Assert.Null(CodebaseImportParsers.ResolvePathAlias("react", config, files, out var notMatched));
        Assert.False(notMatched);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{ \"compilerOptions\": { \"paths\": [] } }")]
    [InlineData("{ \"compilerOptions\": { \"paths\": { \"a/**/b\": [\"x\"] } } }")]
    [InlineData("[1,2]")]
    public void TsConfigPaths_UnusableConfig_IsNull(string text)
    {
        Assert.Null(CodebaseImportParsers.ParseTsConfigPaths(text, "tsconfig.json"));
    }

    // ------------------------------------------------------------------ CLI names + settings

    [Theory]
    [InlineData("projects", CodebaseDiagramMode.ProjectDependencies)]
    [InlineData("project-deps", CodebaseDiagramMode.ProjectDependencies)]
    [InlineData("SLN", CodebaseDiagramMode.ProjectDependencies)]
    [InlineData("api-sequence", CodebaseDiagramMode.ApiSequence)]
    [InlineData("openapi-sequence", CodebaseDiagramMode.ApiSequence)]
    [InlineData("api-endpoints", CodebaseDiagramMode.ApiEndpoints)]
    [InlineData(" openapi ", CodebaseDiagramMode.ApiEndpoints)]
    public void CliNames_ParseNewModes(string text, CodebaseDiagramMode expected)
    {
        Assert.True(CliPrDiffOptionsParser.TryParseGeneratorMode(text, out var mode));
        Assert.Equal(expected, mode);
    }

    [Theory]
    [InlineData(CodebaseDiagramMode.ProjectDependencies, "projects")]
    [InlineData(CodebaseDiagramMode.ApiSequence, "api-sequence")]
    [InlineData(CodebaseDiagramMode.ApiEndpoints, "api-endpoints")]
    public void CliNames_CanonicalNames(CodebaseDiagramMode mode, string expected) =>
        Assert.Equal(expected, CliPrDiffOptionsParser.GetGeneratorModeName(mode));

    [Fact]
    public void Cli_SourceDirWithNewMode_IsValid_AndUnknownModeListsNewNames()
    {
        var ok = CliPrDiffOptionsParser.Parse(new[] { "--diff-pr", "readme.md", "--source-dir", "src", "--mode", "openapi" }, Path.GetTempPath(), false, _ => true, _ => true);
        var bad = CliPrDiffOptionsParser.Parse(new[] { "--diff-pr", "readme.md", "--source-dir", "src", "--mode", "uml" }, Path.GetTempPath(), false, _ => true, _ => true);

        Assert.True(ok.IsValid, ok.ErrorMessage);
        Assert.Equal(CodebaseDiagramMode.ApiEndpoints, ok.GeneratorMode);
        Assert.Contains("projects, api-sequence or api-endpoints", bad.ErrorMessage);
    }

    [Fact]
    public void Settings_NewKeys_DefaultsAndRoundTrip()
    {
        var store = new InMemoryKeyValueStore();
        var service = new GeneratorSettingsService(store);
        var defaults = service.Load();
        Assert.Equal((true, false, "folder"), (defaults.EmbedMetadata, defaults.IncludeExternal, defaults.SourceKind));

        service.Save(GeneratorSettings.Default with { EmbedMetadata = false, IncludeExternal = true, SourceKind = "FILE", Mode = CodebaseDiagramMode.ApiSequence });
        var loaded = service.Load();

        Assert.Equal((false, true, "file", CodebaseDiagramMode.ApiSequence), (loaded.EmbedMetadata, loaded.IncludeExternal, loaded.SourceKind, loaded.Mode));
        Assert.True(store.TryGetValue(GeneratorSettingsService.EmbedMetadataKey, out var embed));
        Assert.Equal(false, embed);
        Assert.Equal("Generator.EmbedMetadata", GeneratorSettingsService.EmbedMetadataKey);
        Assert.Equal("Generator.IncludeExternal", GeneratorSettingsService.IncludeExternalKey);
        Assert.Equal("Generator.SourceKind", GeneratorSettingsService.SourceKindKey);
    }

    [Theory]
    [InlineData("file", "file")]
    [InlineData(" File ", "file")]
    [InlineData("folder", "folder")]
    [InlineData("zip", "folder")]
    [InlineData(3.0, "folder")]
    public void Settings_SourceKind_IsLenient(object stored, string expected)
    {
        var store = new InMemoryKeyValueStore();
        store.Set(GeneratorSettingsService.SourceKindKey, stored);
        Assert.Equal(expected, new GeneratorSettingsService(store).Load().SourceKind);
    }

    // ------------------------------------------------------------------ fuzz

    [Property(MaxTest = 60)]
    public bool Fuzz_GeneratorWithRandomSideFiles_NeverThrows(string sln, string csproj, string yaml)
    {
        var files = new Dictionary<string, string>
        {
            ["a.sln"] = sln ?? string.Empty,
            ["p/p.csproj"] = csproj ?? string.Empty,
            ["api.yaml"] = "openapi: 3.0.0\n" + (yaml ?? string.Empty),
            ["api.json"] = yaml ?? string.Empty,
        };
        foreach (var mode in new[] { CodebaseDiagramMode.Auto, CodebaseDiagramMode.ProjectDependencies, CodebaseDiagramMode.ApiSequence, CodebaseDiagramMode.ApiEndpoints })
        {
            var result = new CodebaseMermaidGeneratorService(new InMemoryCodebaseFileSource(files)).GenerateAsync(Options(mode) with { EmbedImportMetadata = true }).GetAwaiter().GetResult();
            if (result.Success && !result.MermaidSource.StartsWith("%% Generated by MermaidDiagram from \"", StringComparison.Ordinal)) return false;
        }

        return true;
    }

    [Property(MaxTest = 100)]
    public bool Fuzz_TsAliasAndTsConfig_NeverThrow(string text)
    {
        _ = CodebaseTypeParsers.ParseTypeScript("type A = {" + (text ?? string.Empty), "a.ts");
        _ = CodebaseTypeParsers.ParseTypeScript(text ?? string.Empty, "a.ts");
        var config = CodebaseImportParsers.ParseTsConfigPaths(text, "tsconfig.json");
        _ = CodebaseImportParsers.ResolvePathAlias(text ?? string.Empty, config, new HashSet<string>(), out _);
        return true;
    }
}
