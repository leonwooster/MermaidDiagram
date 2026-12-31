using System.Text.Json;
using MermaidDiagramApp.Services;
using Xunit;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Tests for SnippetLibraryService: the eight built-in Mermaid templates, search, custom snippet
/// persistence in snippets.json (always in a per-test temp folder), and insertion formatting.
/// </summary>
public sealed class SnippetLibraryServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _filePath;

    public SnippetLibraryServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "SnippetLibraryTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _filePath = Path.Combine(_root, "snippets.json");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best effort
        }
    }

    private SnippetLibraryService CreateService() => new(_filePath);

    #region Built-in templates

    [Theory]
    [InlineData("builtin-sequence", "sequenceDiagram")]
    [InlineData("builtin-flowchart", "flowchart TD")]
    [InlineData("builtin-erd", "erDiagram")]
    [InlineData("builtin-architecture-c4", "C4Context")]
    [InlineData("builtin-gantt", "gantt")]
    [InlineData("builtin-state", "stateDiagram-v2")]
    [InlineData("builtin-mindmap", "mindmap")]
    [InlineData("builtin-class", "classDiagram")]
    public void BuiltIns_IncludeEveryStarterTemplate(string id, string diagramKeyword)
    {
        var snippet = Assert.Single(SnippetLibraryService.BuiltInSnippets, s => s.Id == id);

        Assert.True(snippet.IsBuiltIn);
        Assert.StartsWith(diagramKeyword, snippet.Content);
        Assert.False(string.IsNullOrWhiteSpace(snippet.Title));
        Assert.False(string.IsNullOrWhiteSpace(snippet.Category));
        Assert.False(string.IsNullOrWhiteSpace(snippet.Description));
    }

    [Fact]
    public void BuiltIns_AreExactlyEightWithUniqueIdsAndTitles()
    {
        var builtIns = SnippetLibraryService.BuiltInSnippets;

        Assert.Equal(8, builtIns.Count);
        Assert.Equal(8, builtIns.Select(s => s.Id).Distinct().Count());
        Assert.Equal(8, builtIns.Select(s => s.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(builtIns, s => Assert.StartsWith(SnippetLibraryService.BuiltInIdPrefix, s.Id));
    }

    [Fact]
    public void BuiltIns_AreRawMermaidWithUnixNewlines()
    {
        Assert.All(SnippetLibraryService.BuiltInSnippets, s =>
        {
            Assert.DoesNotContain("```", s.Content);
            Assert.DoesNotContain("\r", s.Content);
            Assert.False(s.Content.StartsWith(" "), $"{s.Id} starts with indentation");
            Assert.Contains("\n", s.Content);
        });
    }

    [Fact]
    public void GetAllSnippets_NoFile_ReturnsBuiltInsOnlyAndCreatesNoFile()
    {
        var all = CreateService().GetAllSnippets();

        Assert.Equal(SnippetLibraryService.BuiltInSnippets, all);
        Assert.False(File.Exists(_filePath));
    }

    #endregion

    #region Search

    [Theory]
    [InlineData("sequence", "builtin-sequence")]      // title
    [InlineData("SEQUENCE", "builtin-sequence")]      // case-insensitive
    [InlineData("planning", "builtin-gantt")]         // category
    [InlineData("brainstorm", "builtin-mindmap")]     // description
    [InlineData("stateDiagram-v2", "builtin-state")]  // content
    [InlineData("Person(customer", "builtin-architecture-c4")]
    public void Search_MatchesTitleCategoryDescriptionAndContent(string query, string expectedId)
    {
        var results = CreateService().Search(query);

        Assert.Contains(results, s => s.Id == expectedId);
    }

    [Fact]
    public void Search_AllWordsMustMatch()
    {
        var results = CreateService().Search("database tables");

        var only = Assert.Single(results);
        Assert.Equal("builtin-erd", only.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Search_EmptyQuery_ReturnsEverything(string? query)
    {
        Assert.Equal(8, CreateService().Search(query).Count);
    }

    [Fact]
    public void Search_NoMatch_ReturnsEmpty()
    {
        Assert.Empty(CreateService().Search("zzz-no-such-snippet"));
    }

    [Fact]
    public void Search_FindsCustomSnippets()
    {
        var service = CreateService();
        service.SaveCustomSnippet("Login flow", "Auth", "OAuth handshake", "sequenceDiagram\n  A->>B: token");

        var results = service.Search("oauth");

        Assert.Equal("Login flow", Assert.Single(results).Title);
    }

    #endregion

    #region Custom snippets: save / reload / delete

    [Fact]
    public void SaveCustomSnippet_AddsAfterBuiltInsAndPersists()
    {
        var service = CreateService();

        var saved = service.SaveCustomSnippet("  My flow ", " Team ", " Our deploy flow ", "flowchart LR\n  A --> B");

        Assert.False(saved.IsBuiltIn);
        Assert.StartsWith(SnippetLibraryService.CustomIdPrefix, saved.Id);
        Assert.Equal("My flow", saved.Title);
        Assert.Equal("Team", saved.Category);
        Assert.Equal("Our deploy flow", saved.Description);
        Assert.Equal(saved, service.GetAllSnippets()[^1]);
        Assert.True(File.Exists(_filePath));
    }

    [Fact]
    public void SaveCustomSnippet_ReloadsInANewInstance()
    {
        var first = CreateService();
        var a = first.SaveCustomSnippet("First", "Custom", "one", "graph TD\n  A-->B");
        var b = first.SaveCustomSnippet("Second", "Custom", "two", "pie\n  \"A\": 1");

        // Next app launch
        var reloaded = CreateService().GetCustomSnippets();

        Assert.Equal(new[] { a, b }, reloaded);
    }

    [Fact]
    public void SaveCustomSnippet_DirectoryConstructor_UsesSnippetsJsonInside()
    {
        var service = new SnippetLibraryService(_root);

        service.SaveCustomSnippet("In folder", "Custom", "", "graph TD\n  A-->B");

        Assert.Equal(_filePath, service.FilePath);
        Assert.True(File.Exists(_filePath));
    }

    [Fact]
    public void SaveCustomSnippet_CreatesMissingFolder()
    {
        var nested = Path.Combine(_root, "Data", "nested", "snippets.json");
        var service = new SnippetLibraryService(nested);

        service.SaveCustomSnippet("Nested", "Custom", "", "graph TD\n  A-->B");

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void SaveCustomSnippet_FencedContent_IsStoredRaw()
    {
        var saved = CreateService().SaveCustomSnippet("Fenced", "Custom", "", "```mermaid\r\ngraph TD\r\n  A-->B\r\n```\r\n");

        Assert.Equal("graph TD\n  A-->B", saved.Content);
    }

    [Fact]
    public void SaveCustomSnippet_BlankCategory_UsesCustom()
    {
        var saved = CreateService().SaveCustomSnippet("No category", "  ", "", "graph TD\n  A-->B");

        Assert.Equal(SnippetLibraryService.DefaultCustomCategory, saved.Category);
    }

    [Theory]
    [InlineData("", "graph TD")]
    [InlineData("   ", "graph TD")]
    [InlineData("Title", "")]
    [InlineData("Title", "  \n ")]
    [InlineData("Title", "```mermaid\n```")]
    public void SaveCustomSnippet_MissingTitleOrContent_Throws(string title, string content)
    {
        var service = CreateService();

        Assert.Throws<ArgumentException>(() => service.SaveCustomSnippet(title, "Custom", "", content));
        Assert.Empty(service.GetCustomSnippets());
    }

    [Fact]
    public void SaveCustomSnippet_IdCollision_GetsAFreshId()
    {
        var ids = new Queue<string>(new[] { "custom-1", "custom-1", "builtin-sequence", "custom-2" });
        var service = new SnippetLibraryService(_filePath, () => ids.Dequeue());

        var first = service.SaveCustomSnippet("A", "Custom", "", "graph TD\n  A-->B");
        var second = service.SaveCustomSnippet("B", "Custom", "", "graph TD\n  A-->B");

        Assert.Equal("custom-1", first.Id);
        Assert.Equal("custom-2", second.Id);
    }

    [Fact]
    public void SaveCustomSnippet_WritesVersionedReadableJson()
    {
        CreateService().SaveCustomSnippet("Quotes \"and\" <tags>", "Custom", "ünïcödé", "graph TD\n  A[\"x\"]-->B");

        using var doc = JsonDocument.Parse(File.ReadAllText(_filePath));
        Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
        var item = Assert.Single(doc.RootElement.GetProperty("snippets").EnumerateArray());
        Assert.Equal("Quotes \"and\" <tags>", item.GetProperty("title").GetString());
        Assert.Equal("ünïcödé", item.GetProperty("description").GetString());
        Assert.Contains("ünïcödé", File.ReadAllText(_filePath));
    }

    [Fact]
    public void DeleteCustomSnippet_RemovesAndPersists()
    {
        var service = CreateService();
        var keep = service.SaveCustomSnippet("Keep", "Custom", "", "graph TD\n  A-->B");
        var remove = service.SaveCustomSnippet("Remove", "Custom", "", "graph TD\n  C-->D");

        Assert.True(service.DeleteCustomSnippet(remove.Id));

        Assert.Equal(new[] { keep }, service.GetCustomSnippets());
        Assert.Equal(new[] { keep }, CreateService().GetCustomSnippets());
    }

    [Theory]
    [InlineData("builtin-sequence")]
    [InlineData("builtin-class")]
    public void DeleteCustomSnippet_BuiltIn_IsRefused(string id)
    {
        var service = CreateService();

        Assert.False(service.DeleteCustomSnippet(id));
        Assert.Equal(8, service.GetAllSnippets().Count);
    }

    [Theory]
    [InlineData("custom-does-not-exist")]
    [InlineData("")]
    [InlineData(null)]
    public void DeleteCustomSnippet_Missing_ReturnsFalse(string? id)
    {
        Assert.False(CreateService().DeleteCustomSnippet(id!));
    }

    [Fact]
    public void Reload_PicksUpChangesFromAnotherInstance()
    {
        var service = CreateService();
        Assert.Empty(service.GetCustomSnippets());

        CreateService().SaveCustomSnippet("Other window", "Custom", "", "graph TD\n  A-->B");
        service.Reload();

        Assert.Equal("Other window", Assert.Single(service.GetCustomSnippets()).Title);
    }

    #endregion

    #region Corrupt / unusual files

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{ \"snippets\": [ ")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("{ \"snippets\": 3 }")]
    [InlineData("")]
    public void CorruptFile_FallsBackToBuiltInsAndKeepsABackup(string content)
    {
        File.WriteAllText(_filePath, content);

        var service = CreateService();
        var all = service.GetAllSnippets();

        Assert.Equal(8, all.Count);
        Assert.False(File.Exists(_filePath));
        Assert.True(File.Exists(_filePath + ".corrupt"));
        Assert.Equal(content, File.ReadAllText(_filePath + ".corrupt"));
    }

    [Fact]
    public void CorruptFile_ThenSave_WritesAFreshFile()
    {
        File.WriteAllText(_filePath, "{ broken");
        var service = CreateService();

        service.SaveCustomSnippet("Fresh", "Custom", "", "graph TD\n  A-->B");

        Assert.Equal("Fresh", Assert.Single(CreateService().GetCustomSnippets()).Title);
    }

    [Fact]
    public void BareArrayFormat_IsAccepted()
    {
        File.WriteAllText(_filePath, """
            [
              { "id": "custom-a", "title": "Array item", "category": "X", "description": "d", "content": "graph TD\r\n  A-->B" }
            ]
            """);

        var snippet = Assert.Single(CreateService().GetCustomSnippets());

        Assert.Equal("custom-a", snippet.Id);
        Assert.Equal("graph TD\n  A-->B", snippet.Content);
    }

    [Fact]
    public void InvalidEntries_AreSkipped_DuplicateAndBuiltInIdsReplaced()
    {
        File.WriteAllText(_filePath, """
            {
              // comments and trailing commas are tolerated
              "version": 1,
              "snippets": [
                { "id": "custom-x", "title": "Good", "content": "graph TD" },
                { "id": "custom-x", "title": "Duplicate id", "content": "graph LR" },
                { "id": "builtin-sequence", "title": "Spoofed built-in", "content": "graph TB" },
                { "title": "No id", "content": "pie" },
                { "id": "custom-y", "title": "", "content": "graph TD" },
                { "id": "custom-z", "title": "No content" },
                { "id": 5, "title": 7, "content": true },
                "just a string",
              ]
            }
            """);

        var snippets = CreateService().GetCustomSnippets();

        Assert.Equal(new[] { "Good", "Duplicate id", "Spoofed built-in", "No id" }, snippets.Select(s => s.Title));
        Assert.Equal(snippets.Count, snippets.Select(s => s.Id).Distinct().Count());
        Assert.All(snippets, s => Assert.False(s.IsBuiltIn));
        Assert.All(snippets, s => Assert.DoesNotContain(SnippetLibraryService.BuiltInIdPrefix, s.Id));
        Assert.Equal(SnippetLibraryService.DefaultCustomCategory, snippets[0].Category);
        Assert.Equal(string.Empty, snippets[0].Description);
        Assert.Equal("custom-x", snippets[0].Id);
    }

    [Fact]
    public void UnreadableFile_FallsBackToBuiltIns()
    {
        // A directory where the file should be: reading it throws, the service must not
        Directory.CreateDirectory(_filePath);

        var service = CreateService();

        Assert.Equal(8, service.GetAllSnippets().Count);
        // Saving fails on disk but the snippet is kept for this session
        var saved = service.SaveCustomSnippet("Memory only", "Custom", "", "graph TD\n  A-->B");
        Assert.Contains(saved, service.GetAllSnippets());
    }

    [Fact]
    public void Constructor_RequiresPath()
    {
        Assert.Throws<ArgumentException>(() => new SnippetLibraryService(" "));
    }

    #endregion

    #region FormatForInsertion

    private static MermaidSnippet Snippet(string content) => new("custom-t", "T", "C", "D", content, false);

    [Fact]
    public void FormatForInsertion_Markdown_WrapsInMermaidFence()
    {
        var text = SnippetLibraryService.FormatForInsertion(Snippet("graph TD\n  A-->B"), isMarkdownDocument: true);

        Assert.Equal("```mermaid\ngraph TD\n  A-->B\n```\n", text);
    }

    [Fact]
    public void FormatForInsertion_MermaidFile_IsRawSyntax()
    {
        var text = SnippetLibraryService.FormatForInsertion(Snippet("graph TD\n  A-->B"), isMarkdownDocument: false);

        Assert.Equal("graph TD\n  A-->B\n", text);
    }

    [Theory]
    [InlineData("```mermaid\ngraph TD\n  A-->B\n```")]
    [InlineData("```mermaid\r\ngraph TD\r\n  A-->B\r\n```\r\n")]
    [InlineData("\n\n```Mermaid\ngraph TD\n  A-->B\n```\n\n")]
    [InlineData("~~~mermaid\ngraph TD\n  A-->B\n~~~")]
    [InlineData("````\ngraph TD\n  A-->B\n````")]
    public void FormatForInsertion_AlreadyFenced_IsNotDoubleFenced(string content)
    {
        var markdown = SnippetLibraryService.FormatForInsertion(Snippet(content), isMarkdownDocument: true);
        var raw = SnippetLibraryService.FormatForInsertion(Snippet(content), isMarkdownDocument: false);

        Assert.Equal("```mermaid\ngraph TD\n  A-->B\n```\n", markdown);
        Assert.Equal("graph TD\n  A-->B\n", raw);
    }

    [Fact]
    public void FormatForInsertion_ContentWithBackticks_UsesALongerFence()
    {
        var text = SnippetLibraryService.FormatForInsertion(Snippet("graph TD\n```\n  A-->B"), isMarkdownDocument: true);

        Assert.StartsWith("````mermaid\n", text);
        Assert.EndsWith("\n````\n", text);
    }

    [Fact]
    public void FormatForInsertion_CrLfContent_IsNormalized()
    {
        var text = SnippetLibraryService.FormatForInsertion(Snippet("graph TD\r\n  A-->B\r\n"), isMarkdownDocument: true);

        Assert.DoesNotContain("\r", text);
        Assert.Equal("```mermaid\ngraph TD\n  A-->B\n```\n", text);
    }

    [Fact]
    public void FormatForInsertion_AllBuiltIns_ProduceOneFence()
    {
        foreach (var snippet in SnippetLibraryService.BuiltInSnippets)
        {
            var text = SnippetLibraryService.FormatForInsertion(snippet, isMarkdownDocument: true);
            var lines = text.TrimEnd('\n').Split('\n');

            Assert.Equal("```mermaid", lines[0]);
            Assert.Equal("```", lines[^1]);
            Assert.Equal(2, lines.Count(l => l.StartsWith("```")));
        }
    }

    [Fact]
    public void FormatForInsertion_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => SnippetLibraryService.FormatForInsertion(null!, true));
    }

    [Theory]
    [InlineData("graph TD\n  A-->B", "graph TD\n  A-->B")]
    [InlineData("```mermaid\nA\n```", "A")]
    [InlineData("```mermaid\nA\n", "```mermaid\nA\n")]           // unclosed: left alone
    [InlineData("```mermaid\nA\n~~~", "```mermaid\nA\n~~~")]     // mismatched closer
    [InlineData("````mermaid\nA\n```", "````mermaid\nA\n```")]   // closer shorter than opener
    [InlineData("", "")]
    public void StripFence_OnlyRemovesAMatchingSurroundingFence(string input, string expected)
    {
        Assert.Equal(expected, SnippetLibraryService.StripFence(input));
    }

    #endregion
}
