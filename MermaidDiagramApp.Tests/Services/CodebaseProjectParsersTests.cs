using FsCheck.Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>v2.0 P2: .sln / .slnx / .csproj parsing, the project model and the project emitter.</summary>
public class CodebaseProjectParsersTests
{
    private const string FolderGuid = "2150E333-8FDC-42A3-9474-1A3956D46DE8";
    private const string CsGuid = "FAE04EC0-301F-11D3-BF4B-00C04F79EFBC";

    internal const string Sln = """
        Microsoft Visual Studio Solution File, Format Version 12.00
        # Visual Studio Version 17
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "src", "src", "{11111111-1111-1111-1111-111111111111}"
        EndProject
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "libs", "libs", "{22222222-2222-2222-2222-222222222222}"
        EndProject
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Shop.Web", "src\Shop.Web\Shop.Web.csproj", "{AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA}"
        EndProject
        Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Shop.Core", "src\libs\Shop.Core\Shop.Core.csproj", "{BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBBB}"
        EndProject
        Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Shop.Tests", "tests\Shop.Tests\Shop.Tests.csproj", "{CCCCCCCC-CCCC-CCCC-CCCC-CCCCCCCCCCCC}"
        EndProject
        Global
            GlobalSection(NestedProjects) = preSolution
                {AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA} = {11111111-1111-1111-1111-111111111111}
                {22222222-2222-2222-2222-222222222222} = {11111111-1111-1111-1111-111111111111}
                {BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBBB} = {22222222-2222-2222-2222-222222222222}
            EndGlobalSection
        EndGlobal
        """;

    internal const string WebCsproj = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net8.0</TargetFramework>
            <OutputType>Exe</OutputType>
          </PropertyGroup>
          <ItemGroup>
            <ProjectReference Include="..\libs\Shop.Core\Shop.Core.csproj" />
            <PackageReference Include="Serilog" Version="3.1.1" />
          </ItemGroup>
        </Project>
        """;

    internal const string CoreCsproj = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFrameworks>net8.0;netstandard2.0</TargetFrameworks>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Newtonsoft.Json">
              <Version>13.0.3</Version>
            </PackageReference>
          </ItemGroup>
        </Project>
        """;

    internal const string TestsCsproj = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
          <ItemGroup>
            <ProjectReference Include="../../src/Shop.Web/Shop.Web.csproj" />
            <ProjectReference Include="..\..\src\libs\Shop.Core\Shop.Core.csproj" />
            <PackageReference Include="xunit" Version="2.9.2" />
          </ItemGroup>
        </Project>
        """;

    internal static Dictionary<string, string> SolutionFixture() => new()
    {
        ["Shop.sln"] = Sln,
        ["src/Shop.Web/Shop.Web.csproj"] = WebCsproj,
        ["src/libs/Shop.Core/Shop.Core.csproj"] = CoreCsproj,
        ["tests/Shop.Tests/Shop.Tests.csproj"] = TestsCsproj,
    };

    // ------------------------------------------------------------------ .sln

    [Fact]
    public void ParseSolution_ReadsProjects_SkipsSolutionFolders()
    {
        var projects = CodebaseProjectParsers.ParseSolution(Sln);

        Assert.Equal(new[] { "Shop.Web", "Shop.Core", "Shop.Tests" }, projects.Select(p => p.Name));
        Assert.DoesNotContain(projects, p => p.TypeGuid == FolderGuid);
        Assert.Equal("src/Shop.Web/Shop.Web.csproj", projects[0].RelativePath);
        Assert.Equal(CsGuid, projects[0].TypeGuid);
        Assert.Equal("AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA", projects[0].ProjectGuid);
    }

    [Fact]
    public void ParseSolution_LowerCaseGuids_AreNormalised()
    {
        var text = "Project(\"{fae04ec0-301f-11d3-bf4b-00c04f79efbc}\") = \"A\", \"A\\A.csproj\", \"{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa}\"\nEndProject\n";
        var project = Assert.Single(CodebaseProjectParsers.ParseSolution(text));
        Assert.Equal(CsGuid, project.TypeGuid);
        Assert.Equal("A/A.csproj", project.RelativePath);
    }

    [Fact]
    public void ParseSolutionFile_ResolvesFolderPathsFromNesting()
    {
        var info = CodebaseProjectParsers.ParseSolutionFile(Sln, "Shop.sln");

        Assert.Empty(info.Warnings);
        Assert.Equal("src", info.Projects.Single(p => p.Name == "Shop.Web").FolderPath);
        Assert.Equal("src/libs", info.Projects.Single(p => p.Name == "Shop.Core").FolderPath);
        Assert.Null(info.Projects.Single(p => p.Name == "Shop.Tests").FolderPath);
    }

    [Fact]
    public void ParseSolutionFile_ResolvesRelativeToSolutionFolder()
    {
        var info = CodebaseProjectParsers.ParseSolutionFile(Sln, "build/Shop.sln");
        Assert.Contains(info.Projects, p => p.RootRelativePath == "build/src/Shop.Web/Shop.Web.csproj");
    }

    [Fact]
    public void ParseSolutionFile_DropsProjectsOutsideTheRoot()
    {
        var text = $"Project(\"{{{CsGuid}}}\") = \"Out\", \"..\\..\\Other\\Out.csproj\", \"{{AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA}}\"\nEndProject\n"
                   + $"Project(\"{{{CsGuid}}}\") = \"Abs\", \"C:\\x\\Abs.csproj\", \"{{BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBBB}}\"\nEndProject\n"
                   + $"Project(\"{{{CsGuid}}}\") = \"In\", \"In\\In.csproj\", \"{{CCCCCCCC-CCCC-CCCC-CCCC-CCCCCCCCCCCC}}\"\nEndProject\n";
        var info = CodebaseProjectParsers.ParseSolutionFile(text, "sub/App.sln");

        Assert.Equal(new[] { "sub/In/In.csproj" }, info.Projects.Select(p => p.RootRelativePath));
        Assert.Equal(2, info.Warnings.Count);
        Assert.All(info.Warnings, w => Assert.Contains("outside the scanned folder", w));
    }

    [Fact]
    public void ParseSolution_Slnx_ReadsFoldersAndProjects()
    {
        const string slnx = """
            <Solution>
              <Folder Name="/src/">
                <Project Path="src/Api/Api.csproj" />
              </Folder>
              <Folder Name="/src/libs/">
                <Project Path="src\libs\Core\Core.csproj" Id="{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa}" />
              </Folder>
              <Project Path="tools/Tool/Tool.csproj" />
            </Solution>
            """;

        var projects = CodebaseProjectParsers.ParseSolution(slnx);
        Assert.Equal(new[] { "Api", "Core", "Tool" }, projects.Select(p => p.Name));
        Assert.Equal("src/libs/Core/Core.csproj", projects[1].RelativePath);

        var info = CodebaseProjectParsers.ParseSolutionFile(slnx, "All.slnx");
        Assert.Equal("src", info.Projects[0].FolderPath);
        Assert.Equal("src/libs", info.Projects[1].FolderPath);
        Assert.Null(info.Projects[2].FolderPath);
    }

    [Fact]
    public void ParseSolution_SlnxWithDtd_IsRefused()
    {
        const string slnx = "<?xml version=\"1.0\"?><!DOCTYPE Solution [<!ENTITY x \"boom\">]><Solution><Project Path=\"a/A.csproj\" /></Solution>";
        var info = CodebaseProjectParsers.ParseSolutionFile(slnx, "A.slnx");

        Assert.Empty(info.Projects);
        Assert.Contains(info.Warnings, w => w.Contains("DTDs are not allowed"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a solution")]
    [InlineData("Project(\"{broken\") = \"A\"")]
    [InlineData("<Solution><Project")]
    public void ParseSolution_MalformedInput_GivesNoProjects(string text)
    {
        Assert.Empty(CodebaseProjectParsers.ParseSolution(text));
    }

    // ------------------------------------------------------------------ .csproj

    [Fact]
    public void ParseCsProject_ReadsFrameworkOutputAndReferences()
    {
        var info = CodebaseProjectParsers.ParseCsProject(WebCsproj, "src/Shop.Web/Shop.Web.csproj");

        Assert.Equal("Shop.Web", info.Name);
        Assert.Equal(new[] { "net8.0" }, info.TargetFrameworks);
        Assert.Equal("Exe", info.OutputType);
        Assert.Equal(new[] { "src/libs/Shop.Core/Shop.Core.csproj" }, info.ProjectReferences);
        Assert.Equal(new[] { new CsPackageReference("Serilog", "3.1.1") }, info.PackageReferences);
        Assert.Empty(info.Warnings);
    }

    [Fact]
    public void ParseCsProject_MultiTargetAndChildVersion()
    {
        var info = CodebaseProjectParsers.ParseCsProject(CoreCsproj, "src/libs/Shop.Core/Shop.Core.csproj");

        Assert.Equal(new[] { "net8.0", "netstandard2.0" }, info.TargetFrameworks);
        Assert.Null(info.OutputType);
        Assert.Equal(new[] { new CsPackageReference("Newtonsoft.Json", "13.0.3") }, info.PackageReferences);
    }

    [Fact]
    public void ParseCsProject_AssemblyNameWins_AndOldStyleNamespaceWorks()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup>
                <AssemblyName>Legacy.Core</AssemblyName>
                <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>
                <OutputType>Library</OutputType>
              </PropertyGroup>
              <ItemGroup><ProjectReference Include="..\Other\Other.csproj"><Project>{guid}</Project></ProjectReference></ItemGroup>
            </Project>
            """;
        var info = CodebaseProjectParsers.ParseCsProject(xml, "a/b/Legacy.csproj");

        Assert.Equal("Legacy.Core", info.Name);
        Assert.Equal("Library", info.OutputType);
        Assert.Equal(new[] { "a/Other/Other.csproj" }, info.ProjectReferences);
    }

    [Fact]
    public void ParseCsProject_RootEscapingReference_IsDroppedWithWarning()
    {
        const string xml = "<Project><ItemGroup><ProjectReference Include=\"..\\..\\..\\outside\\X.csproj\" /><ProjectReference Include=\"..\\Ok\\Ok.csproj\" /></ItemGroup></Project>";
        var info = CodebaseProjectParsers.ParseCsProject(xml, "src/App/App.csproj");

        Assert.Equal(new[] { "src/Ok/Ok.csproj" }, info.ProjectReferences);
        Assert.Contains(info.Warnings, w => w.Contains("outside the scanned folder"));
    }

    [Theory]
    [InlineData("C:\\abs\\X.csproj")]
    [InlineData("/abs/X.csproj")]
    [InlineData("\\\\server\\share\\X.csproj")]
    [InlineData("file://host/X.csproj")]
    public void ParseCsProject_RootedReferences_AreDropped(string include)
    {
        var xml = $"<Project><ItemGroup><ProjectReference Include=\"{include}\" /></ItemGroup></Project>";
        var info = CodebaseProjectParsers.ParseCsProject(xml, "App/App.csproj");

        Assert.Empty(info.ProjectReferences);
        Assert.Single(info.Warnings);
    }

    [Fact]
    public void ParseCsProject_MsBuildPropertiesInReference_AreSkippedWithWarning()
    {
        const string xml = "<Project><ItemGroup><ProjectReference Include=\"$(RepoRoot)src\\X.csproj\" /></ItemGroup></Project>";
        var info = CodebaseProjectParsers.ParseCsProject(xml, "App/App.csproj");

        Assert.Empty(info.ProjectReferences);
        Assert.Contains(info.Warnings, w => w.Contains("MSBuild properties"));
    }

    [Fact]
    public void ParseCsProject_DuplicateReferences_AreMergedCaseInsensitively()
    {
        const string xml = "<Project><ItemGroup><ProjectReference Include=\"..\\Lib\\Lib.csproj\" /><ProjectReference Include=\"../lib/LIB.csproj\" /></ItemGroup></Project>";
        Assert.Single(CodebaseProjectParsers.ParseCsProject(xml, "App/App.csproj").ProjectReferences);
    }

    [Fact]
    public void ParseCsProject_Xxe_ExternalEntityIsRefused()
    {
        var secret = Path.Combine(Path.GetTempPath(), "md200-xxe-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(secret, "TOP-SECRET");
        try
        {
            var uri = new Uri(secret).AbsoluteUri;
            var xml = $"<?xml version=\"1.0\"?><!DOCTYPE Project [<!ENTITY xxe SYSTEM \"{uri}\">]><Project><PropertyGroup><AssemblyName>&xxe;</AssemblyName></PropertyGroup></Project>";
            var info = CodebaseProjectParsers.ParseCsProject(xml, "Evil/Evil.csproj");

            Assert.Equal("Evil", info.Name);
            Assert.DoesNotContain("TOP-SECRET", info.Name);
            Assert.Contains(info.Warnings, w => w.Contains("DTDs are not allowed"));
        }
        finally
        {
            File.Delete(secret);
        }
    }

    [Fact]
    public void ParseCsProject_BillionLaughs_IsRefusedQuickly()
    {
        var xml = "<?xml version=\"1.0\"?><!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;\"><!ENTITY lol3 \"&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;\">]><Project><PropertyGroup><AssemblyName>&lol3;</AssemblyName></PropertyGroup></Project>";
        var info = CodebaseProjectParsers.ParseCsProject(xml, "Bomb/Bomb.csproj");

        Assert.Equal("Bomb", info.Name);
        Assert.NotEmpty(info.Warnings);
    }

    [Fact]
    public void ReaderSettings_AreHardened()
    {
        var settings = CodebaseProjectParsers.CreateReaderSettings();
        Assert.Equal(System.Xml.DtdProcessing.Prohibit, settings.DtdProcessing);
        Assert.Equal(2_000_000, settings.MaxCharactersInDocument);
    }

    [Fact]
    public void ParseCsProject_OversizeDocument_IsSkipped()
    {
        var xml = "<Project>" + new string(' ', CodebaseProjectParsers.MaxDocumentCharacters) + "</Project>";
        var info = CodebaseProjectParsers.ParseCsProject(xml, "Big/Big.csproj");

        Assert.Equal("Big", info.Name);
        Assert.Contains(info.Warnings, w => w.Contains("2,000,000"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<Project>")]
    [InlineData("<<<>>>")]
    [InlineData("{ \"json\": true }")]
    public void ParseCsProject_Malformed_NeverThrows(string xml)
    {
        var info = CodebaseProjectParsers.ParseCsProject(xml, "X/X.csproj");
        Assert.Equal("X", info.Name);
        Assert.NotEmpty(info.Warnings);
    }

    // ------------------------------------------------------------------ model + emitter

    [Fact]
    public void BuildProjectModel_LinksProjectsAndAppliesSolutionFolders()
    {
        var model = CodebaseProjectParsers.BuildProjectModel(SolutionFixture().Select(p => (p.Key, p.Value)));

        Assert.Equal(4, model.FileCount);
        Assert.Equal(3, model.Projects.Count);
        Assert.Equal(3, model.Edges.Count);
        Assert.Equal("src/libs", model.Projects.Single(p => p.Name == "Shop.Core").FolderPath);
        Assert.Empty(model.Cycles);
        Assert.Empty(model.Warnings);
    }

    [Fact]
    public void BuildProjectModel_UnscannedReference_BecomesPlaceholderNode()
    {
        var model = CodebaseProjectParsers.BuildProjectModel(new[] { ("App/App.csproj", "<Project><ItemGroup><ProjectReference Include=\"..\\Lib\\Lib.csproj\" /></ItemGroup></Project>") });

        Assert.Equal(new[] { "App", "Lib" }, model.Projects.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Single(model.Edges);
    }

    [Fact]
    public void BuildProjectModel_Cycle_IsWarned()
    {
        var files = new[]
        {
            ("A/A.csproj", "<Project><ItemGroup><ProjectReference Include=\"..\\B\\B.csproj\" /></ItemGroup></Project>"),
            ("B/B.csproj", "<Project><ItemGroup><ProjectReference Include=\"..\\C\\C.csproj\" /></ItemGroup></Project>"),
            ("C/C.csproj", "<Project><ItemGroup><ProjectReference Include=\"..\\A\\A.csproj\" /></ItemGroup></Project>"),
        };
        var model = CodebaseProjectParsers.BuildProjectModel(files);

        Assert.Equal("A → B → C → A", Assert.Single(model.Cycles));
        Assert.Contains("Project reference cycle: A → B → C → A", model.Warnings);
    }

    [Fact]
    public void BuildProjectModel_SelfReference_IsIgnored()
    {
        var model = CodebaseProjectParsers.BuildProjectModel(new[] { ("A/A.csproj", "<Project><ItemGroup><ProjectReference Include=\"A.csproj\" /></ItemGroup></Project>") });
        Assert.Empty(model.Edges);
        Assert.Empty(model.Cycles);
    }

    private const string ProjectsSnapshot = """
        %% Generated by MermaidDiagram from "shop" (Project Dependencies, 4 files)
        flowchart LR
          n2["Shop.Tests<br/>net8.0"]
          subgraph g1["src"]
            n3["Shop.Web<br/>net8.0"]
            subgraph g2["libs"]
              n1["Shop.Core<br/>net8.0, netstandard2.0"]
            end
          end
          x1["Newtonsoft.Json"]
          x2["Serilog"]
          x3["xunit"]
          n2 --> n1
          n2 --> n3
          n3 --> n1
          n1 -.-> x1
          n2 -.-> x3
          n3 -.-> x2
        """;

    [Fact]
    public void EmitProjects_ExactSnapshot_WithExternals()
    {
        var model = CodebaseProjectParsers.BuildProjectModel(SolutionFixture().Select(p => (p.Key, p.Value)));
        var header = CodebaseMermaidGeneratorService.BuildHeader("shop", CodebaseDiagramMode.ProjectDependencies, model.FileCount);
        var result = CodebaseMermaidEmitter.EmitProjects(header, model, includeExternal: true, maxNodes: 150);

        Assert.Equal(ProjectsSnapshot.ReplaceLineEndings("\n") + "\n", result.Text);
        Assert.Equal(6, result.NodeCount);
        Assert.Equal(6, result.EdgeCount);
    }

    [Fact]
    public void EmitProjects_WithoutExternals_HasNoPackageNodes()
    {
        var model = CodebaseProjectParsers.BuildProjectModel(SolutionFixture().Select(p => (p.Key, p.Value)));
        var result = CodebaseMermaidEmitter.EmitProjects("%% h", model, includeExternal: false, maxNodes: 150);

        Assert.DoesNotContain("x1", result.Text);
        Assert.DoesNotContain("-.->", result.Text);
        Assert.Equal(3, result.NodeCount);
    }

    [Fact]
    public void EmitProjects_EscapesLabels_SingleBr()
    {
        var model = CodebaseProjectParsers.BuildProjectModel(new[] { ("A/A.csproj", "<Project><PropertyGroup><AssemblyName>A\"&lt;B&gt;#</AssemblyName><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>") });
        var result = CodebaseMermaidEmitter.EmitProjects("%% h", model, false, 150);

        Assert.Contains("n1[\"A#quot;#lt;B#gt;#35;<br/>net8.0\"]", result.Text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(result.Text, "<br/>"));
    }

    [Fact]
    public void EmitProjects_CapsNodesWithWarning()
    {
        var files = Enumerable.Range(1, 15).Select(i => ($"P{i:00}/P{i:00}.csproj", "<Project />")).ToList();
        var model = CodebaseProjectParsers.BuildProjectModel(files);
        var result = CodebaseMermaidEmitter.EmitProjects("%% h", model, false, 10);

        Assert.Equal(10, result.NodeCount);
        Assert.Contains("Showing 10 of 15 projects (most connected)", result.Warnings);
    }

    [Fact]
    public void EmitProjects_EmptyModel_IsEmpty()
    {
        Assert.True(CodebaseMermaidEmitter.EmitProjects("%% h", new ProjectModel(), true, 150).IsEmpty);
    }

    [Fact]
    public void EmitProjects_AllIds_AreCanonicalGeneratorIds()
    {
        var model = CodebaseProjectParsers.BuildProjectModel(SolutionFixture().Select(p => (p.Key, p.Value)));
        var text = CodebaseMermaidEmitter.EmitProjects("%% h", model, true, 150).Text;
        var ids = System.Text.RegularExpressions.Regex.Matches(text, @"(?m)^\s*(?:subgraph\s+)?(?<id>[A-Za-z]\w*)\[").Select(m => m.Groups["id"].Value);

        Assert.All(ids, id => Assert.Matches("^[ngx][0-9]+$", id));
    }

    [Fact]
    public void BuildProjectModel_IsOrderIndependent()
    {
        var forward = SolutionFixture().Select(p => (p.Key, p.Value)).ToList();
        var reversed = Enumerable.Reverse(forward).ToList();

        var a = CodebaseMermaidEmitter.EmitProjects("%% h", CodebaseProjectParsers.BuildProjectModel(forward), true, 150).Text;
        var b = CodebaseMermaidEmitter.EmitProjects("%% h", CodebaseProjectParsers.BuildProjectModel(reversed), true, 150).Text;
        Assert.Equal(a, b);
    }

    // ------------------------------------------------------------------ fuzz

    [Property(MaxTest = 200)]
    public bool Fuzz_ParseSolution_NeverThrows(string text)
    {
        _ = CodebaseProjectParsers.ParseSolution(text ?? string.Empty);
        _ = CodebaseProjectParsers.ParseSolutionFile("Project(\"{" + CsGuid + "}\") = \"" + (text ?? string.Empty), text ?? string.Empty);
        _ = CodebaseProjectParsers.ParseSolution("<Solution>" + (text ?? string.Empty));
        return true;
    }

    [Property(MaxTest = 200)]
    public bool Fuzz_ParseCsProject_NeverThrows(string text, string path)
    {
        var info = CodebaseProjectParsers.ParseCsProject(text ?? string.Empty, path ?? string.Empty);
        var nested = CodebaseProjectParsers.ParseCsProject("<Project><ItemGroup><ProjectReference Include=\"" + System.Security.SecurityElement.Escape(text ?? string.Empty) + "\" /></ItemGroup></Project>", "a/b/c.csproj");
        return info.Name.Length > 0 && nested.ProjectReferences.All(r => !r.StartsWith("..", StringComparison.Ordinal));
    }

    [Property(MaxTest = 100)]
    public bool Fuzz_BuildProjectModel_NeverThrows(string a, string b)
    {
        var model = CodebaseProjectParsers.BuildProjectModel(new[] { ("x/" + (a ?? "") + ".csproj", b ?? string.Empty), ("s.sln", a ?? string.Empty) });
        _ = CodebaseMermaidEmitter.EmitProjects("%% h", model, true, 10);
        return true;
    }
}
