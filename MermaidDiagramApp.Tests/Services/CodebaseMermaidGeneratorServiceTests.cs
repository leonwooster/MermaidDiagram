using System.Text.RegularExpressions;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// In-memory <see cref="ICodebaseFileSource"/> with a call log: every directory it enumerates and
/// every file it reads is recorded, so tests can prove skipped trees were never touched.
/// A value containing '\0' behaves like a binary file.
/// </summary>
internal sealed class InMemoryCodebaseFileSource : ICodebaseFileSource
{
    public const string Root = "/virtual/shop";

    private readonly SortedDictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _directories = new(StringComparer.Ordinal);

    public InMemoryCodebaseFileSource(IReadOnlyDictionary<string, string> files, params string[] emptyDirectories)
    {
        foreach (var (path, content) in files)
        {
            _files[path] = content;
            var slash = path.LastIndexOf('/');
            while (slash > 0)
            {
                _directories.Add(path.Substring(0, slash));
                slash = path.LastIndexOf('/', slash - 1);
            }
        }

        foreach (var directory in emptyDirectories) _directories.Add(directory);
    }

    public List<string> EnumeratedDirectories { get; } = new();
    public List<string> ReadFiles { get; } = new();
    public Action<string>? OnEntry { get; set; }

    public IEnumerable<CodebaseEntry> Enumerate(string root, Func<string, bool, bool> includeEntry, int maxDepth, CancellationToken ct)
    {
        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((string.Empty, 0));
        while (stack.Count > 0)
        {
            var (directory, depth) = stack.Pop();
            EnumeratedDirectories.Add(directory);
            var children = _directories.Where(d => Parent(d) == directory).Select(d => (Path: d, IsDirectory: true))
                .Concat(_files.Keys.Where(f => Parent(f) == directory).Select(f => (Path: f, IsDirectory: false)))
                .OrderBy(c => c.Path, StringComparer.Ordinal)
                .ToList();
            var subdirectories = new List<(string, int)>();
            foreach (var (path, isDirectory) in children)
            {
                ct.ThrowIfCancellationRequested();
                OnEntry?.Invoke(path);
                if (!includeEntry(path, isDirectory)) continue;
                yield return new CodebaseEntry(root + "/" + path, path, isDirectory, depth + 1);
                if (isDirectory && depth + 1 < maxDepth) subdirectories.Add((path, depth + 1));
            }

            for (var i = subdirectories.Count - 1; i >= 0; i--) stack.Push(subdirectories[i]);
        }
    }

    public string? ReadText(string fullPath, long maxBytes)
    {
        // Callers may pass Root as given or after Path.GetFullPath (C:\virtual\shop on Windows)
        var relative = fullPath.Replace('\\', '/');
        foreach (var prefix in new[] { Root + "/", Path.GetFullPath(Root).Replace('\\', '/').TrimEnd('/') + "/" })
        {
            if (!relative.StartsWith(prefix, StringComparison.Ordinal)) continue;
            relative = relative.Substring(prefix.Length);
            break;
        }
        ReadFiles.Add(relative);
        if (!_files.TryGetValue(relative, out var content)) return null;
        if (content.Length > maxBytes) return null;
        if (content.AsSpan(0, System.Math.Min(content.Length, 8192)).IndexOf('\0') >= 0) return null;
        return content;
    }

    private static string Parent(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path.Substring(0, slash);
    }
}

/// <summary>Snapshot, limit, skip, cancellation and Auto-detection tests for the codebase generator.</summary>
public class CodebaseMermaidGeneratorServiceTests
{
    private static readonly Regex IdRegex = new("^[A-Za-z][A-Za-z0-9_]*$");

    // ------------------------------------------------------------------ fixtures

    internal static Dictionary<string, string> ErFixture() => new()
    {
        ["prisma/schema.prisma"] = """
            // Shop schema
            generator client {
              provider = "prisma-client-js"
            }

            enum Role {
              USER
              ADMIN
            }

            model User {
              id      Int      @id @default(autoincrement())
              email   String   @unique
              role    Role     @default(USER)
              posts   Post[]
              profile Profile?
            }

            model Post {
              id       Int    @id
              title    String // "model Fake {"
              author   User   @relation(fields: [authorId], references: [id])
              authorId Int
              tags     Tag[]
            }

            model Profile {
              id     Int     @id
              bio    String?
              user   User    @relation(fields: [userId], references: [id])
              userId Int     @unique
            }

            model Tag {
              id    Int    @id
              name  String
              posts Post[]
            }
            """,
        ["db/001_init.sql"] = """
            -- CREATE TABLE ignored_in_comment (id int);
            CREATE TABLE IF NOT EXISTS users (id INT PRIMARY KEY, name VARCHAR(100) NOT NULL);
            CREATE TABLE "audit.log" (
              id SERIAL PRIMARY KEY,
              user_id INT REFERENCES users(id),
              note TEXT DEFAULT 'CREATE TABLE nope (x int)'
            );
            """,
        ["README.md"] = "# Shop",
    };

    internal static Dictionary<string, string> ClassFixture() => new()
    {
        ["src/Domain/IRepository.cs"] = """
            namespace Shop.Domain;

            public interface IRepository<T> where T : EntityBase
            {
                T? Find(int id);
                IReadOnlyList<T> All { get; }
            }
            """,
        ["src/Domain/EntityBase.cs"] = """
            namespace Shop.Domain
            {
                public abstract class EntityBase
                {
                    public int Id { get; protected set; }
                    protected virtual string Describe() => "class Fake : Nope {}";
                }
            }
            """,
        ["src/Domain/Order.cs"] = """
            using System;
            using Shop.Data;

            namespace Shop.Domain;

            /// <summary>An order. Mentions class Ghost in a comment.</summary>
            public sealed partial class Order : EntityBase, IComparable<Order>
            {
                private readonly List<OrderLine> _lines = new();
                public Customer Customer { get; set; } = null!;
                public OrderStatus Status { get; private set; }
                public decimal Total() => _lines.Sum(l => l.Price);
                public int CompareTo(Order? other) => $"{Id:D4}".CompareTo(other?.Id.ToString());

                public record OrderLine(string Sku, decimal Price);
            }
            """,
        ["src/Domain/Order.Notes.cs"] = """
            namespace Shop.Domain;

            public partial class Order
            {
                internal string? Notes;
            }
            """,
        ["src/Domain/Customer.cs"] = "namespace Shop.Domain;\n\npublic record Customer(string Name, string Email);\n",
        ["src/Domain/OrderStatus.cs"] = "namespace Shop.Domain;\n\npublic enum OrderStatus { New, Paid = 2, Shipped }\n",
        ["src/Data/OrderRepository.cs"] = """
            using Shop.Domain;

            namespace Shop.Data;

            public class OrderRepository : IRepository<Order>
            {
                public Order? Find(int id) => null;
                public IReadOnlyList<Order> All => Array.Empty<Order>();
            }
            """,
    };

    internal static Dictionary<string, string> DependencyFixture() => new()
    {
        ["src/app.ts"] = """
            import { util } from './lib/util';
            import lib from './lib';
            import React from 'react';
            // import './commented';
            const legacy = require('./legacy.js');
            const label = `import x from './not-real'`;
            """,
        ["src/lib/index.ts"] = "export * from './util';\n",
        ["src/lib/util.ts"] = "import type { Opts } from '../types';\nexport const util = 1;\n",
        ["src/types.ts"] = "export interface Opts { a: string }\n",
        ["src/legacy.js"] = "module.exports = {};\n",
        ["tests/app.test.ts"] = "import { app } from '../src/app';\nimport { describe } from 'vitest';\n",
    };

    internal static Dictionary<string, string> FolderFixture() => new()
    {
        ["README.md"] = "# Shop",
        ["docs/guide.md"] = "Guide",
        ["src/main.py"] = "print('hi')\n",
        ["src/utils/__init__.py"] = string.Empty,
        ["src/utils/helpers.py"] = "def helper():\n    return 1\n",
        ["assets/logo.png"] = "\u0089PNG\0\0binary",
        ["node_modules/left-pad/index.js"] = "module.exports = 1;",
        [".github/workflows/ci.yml"] = "on: push",
    };

    internal static IEnumerable<(string Name, Dictionary<string, string> Files, CodebaseDiagramMode Mode)> DumpFixtures()
    {
        yield return ("er", ErFixture(), CodebaseDiagramMode.Auto);
        yield return ("class", ClassFixture(), CodebaseDiagramMode.Auto);
        yield return ("dependency", DependencyFixture(), CodebaseDiagramMode.Auto);
        yield return ("folder", FolderFixture(), CodebaseDiagramMode.Auto);
    }

    // ------------------------------------------------------------------ snapshots

    private const string ErSnapshot = """
        %% Generated by MermaidDiagram from "shop" (ER Diagram, 3 files)
        erDiagram
          Post {
            int id PK
            string title
            int authorId FK
          }
          Profile {
            int id PK
            string bio
            int userId FK, UK
          }
          Tag {
            int id PK
            string name
          }
          User {
            int id PK
            string email UK
            string role
          }
          e5["audit.log"] {
            serial id PK
            int user_id FK
            text note
          }
          users {
            int id PK
            varchar name
          }
          Post }o--o{ Tag : "tags"
          User ||--o{ Post : "author"
          User ||--o| Profile : "user"
          users ||--o{ e5 : "user_id"
        """;

    private const string ClassSnapshot = """
        %% Generated by MermaidDiagram from "shop" (Class Diagram, 7 files)
        classDiagram
          class c1["Customer"] {
            <<record>>
            +string Name
            +string Email
          }
          class c2["EntityBase"] {
            <<abstract>>
            +int Id
            #Describe() string
          }
          class c3~T~["IRepository"] {
            <<interface>>
            +Find(int id) T?
            +IReadOnlyList~T~ All
          }
          class c4["Order"] {
            ~string? Notes
            -List~OrderLine~ _lines
            +Customer Customer
            +OrderStatus Status
            +Total() decimal
            +CompareTo(Order? other) int
          }
          class c5["Order.OrderLine"] {
            <<record>>
            +string Sku
            +decimal Price
          }
          class c6["OrderRepository"] {
            +Find(int id) Order?
            +IReadOnlyList~Order~ All
          }
          class c7["OrderStatus"] {
            <<enum>>
            New
            Paid
            Shipped
          }
          class c8["IComparable"] {
            <<interface>>
          }
          c2 <|-- c4
          c3 <|.. c6
          c4 --> c1 : Customer
          c4 "1" --> "*" c5 : _lines
          c4 --> c7 : Status
          c6 "1" --> "*" c4 : All
          c8 <|.. c4
        """;

    private const string DependencySnapshot = """
        %% Generated by MermaidDiagram from "shop" (Dependency Graph, 6 files)
        flowchart LR
          classDef external stroke-dasharray: 4 3
          subgraph g1["src"]
            m1["src/app"]
            m2["src/legacy"]
            m3["src/lib/index"]
            m4["src/lib/util"]
            m5["src/types"]
          end
          subgraph g2["tests"]
            m6["tests/app.test"]
          end
          m7["react"]:::external
          m8["vitest"]:::external
          m1 --> m2
          m1 --> m3
          m1 --> m4
          m1 --> m7
          m3 --> m4
          m4 --> m5
          m6 --> m1
          m6 --> m8
        """;

    private const string FolderSnapshot = """
        %% Generated by MermaidDiagram from "shop" (Folder Architecture, 6 files)
        flowchart TD
          root["shop"]
          f1["README.md"]
          subgraph d1["assets/"]
            direction TB
            f2["logo.png"]
          end
          subgraph d2["docs/"]
            direction TB
            f3["guide.md"]
          end
          subgraph d3["src/"]
            direction TB
            f4["main.py"]
            subgraph d4["utils/"]
              direction TB
              f5["__init__.py"]
              f6["helpers.py"]
            end
          end
          root --> f1
          root --> d1
          root --> d2
          root --> d3
        """;

    public static TheoryData<string, CodebaseDiagramMode> SnapshotCases => new()
    {
        { "er", CodebaseDiagramMode.ErDiagram },
        { "class", CodebaseDiagramMode.ClassDiagram },
        { "dependency", CodebaseDiagramMode.DependencyGraph },
        { "folder", CodebaseDiagramMode.FolderArchitecture },
    };

    [Theory]
    [MemberData(nameof(SnapshotCases))]
    public async Task Snapshot_ExactMermaidPerMode(string fixture, CodebaseDiagramMode mode)
    {
        var (files, expected) = fixture switch
        {
            "er" => (ErFixture(), ErSnapshot),
            "class" => (ClassFixture(), ClassSnapshot),
            "dependency" => (DependencyFixture(), DependencySnapshot),
            _ => (FolderFixture(), FolderSnapshot)
        };

        var (result, _) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { Mode = mode, IncludeExternalDependencies = true });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(mode, result.ResolvedMode);
        Assert.Equal(expected.ReplaceLineEndings("\n") + "\n", result.MermaidSource);
        AssertSyntaxSmoke(result.MermaidSource, mode);
        TryWriteSnapshot(mode, result.MermaidSource);
    }

    [Theory]
    [MemberData(nameof(SnapshotCases))]
    public async Task Auto_DetectsModeForEachFixtureRepository(string fixture, CodebaseDiagramMode expected)
    {
        var files = fixture switch
        {
            "er" => ErFixture(),
            "class" => ClassFixture(),
            "dependency" => DependencyFixture(),
            _ => FolderFixture()
        };

        var (result, _) = await RunAsync(files);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(expected, result.ResolvedMode);
        Assert.StartsWith($"%% Generated by MermaidDiagram from \"shop\" ({CodebaseMermaidGeneratorService.GetDisplayName(expected)}, ", result.MermaidSource);
        AssertSyntaxSmoke(result.MermaidSource, expected);
    }

    [Theory]
    [InlineData(1, 0, 0, 0, 0, CodebaseDiagramMode.ErDiagram)]
    [InlineData(0, 2, 9, 9, 9, CodebaseDiagramMode.ErDiagram)]
    [InlineData(0, 1, 5, 0, 0, CodebaseDiagramMode.ClassDiagram)]
    [InlineData(0, 0, 3, 1, 0, CodebaseDiagramMode.ClassDiagram)]
    [InlineData(0, 0, 3, 0, 3, CodebaseDiagramMode.DependencyGraph)]
    [InlineData(0, 0, 4, 0, 2, CodebaseDiagramMode.FolderArchitecture)]
    [InlineData(0, 0, 2, 5, 0, CodebaseDiagramMode.FolderArchitecture)]
    [InlineData(0, 0, 0, 0, 0, CodebaseDiagramMode.FolderArchitecture)]
    public void DetectMode_FirstMatchWins(int prismaModels, int sqlTables, int types, int inheritance, int importEdges, CodebaseDiagramMode expected)
    {
        var inventory = new CodebaseInventory(10, prismaModels, sqlTables, types, inheritance, importEdges);
        Assert.Equal(expected, CodebaseMermaidGeneratorService.DetectMode(inventory));
    }

    [Fact]
    public async Task Output_IsDeterministic_AndUsesFolderNameNotPath()
    {
        var forward = ClassFixture();
        var reversed = forward.Reverse().ToDictionary(p => p.Key, p => p.Value);

        var (first, _) = await RunAsync(forward);
        var (second, _) = await RunAsync(reversed);

        Assert.Equal(first.MermaidSource, second.MermaidSource);
        Assert.DoesNotContain("/virtual", first.MermaidSource);
        Assert.DoesNotMatch(@"\d{4}-\d{2}-\d{2}", first.MermaidSource);
        Assert.Equal("%% Generated by MermaidDiagram from \"shop\" (Class Diagram, 7 files)", first.MermaidSource.Split('\n')[0]);
    }

    [Theory]
    [InlineData(@"C:\src\shop", "shop")]
    [InlineData(@"C:\src\shop\", "shop")]
    [InlineData("/home/me/my app/", "my app")]
    [InlineData(@"D:\", "D:")]
    public void FolderName_IsLastSegment(string root, string expected)
    {
        Assert.Equal(expected, CodebaseMermaidGeneratorService.GetFolderName(root));
    }

    [Fact]
    public void Header_EscapesQuotesAndPluralises()
    {
        Assert.Equal("%% Generated by MermaidDiagram from \"a'b\" (ER Diagram, 1 file)", CodebaseMermaidGeneratorService.BuildHeader("a\"b", CodebaseDiagramMode.ErDiagram, 1));
    }

    // ------------------------------------------------------------------ limits

    [Fact]
    public async Task MaxFiles_TruncatesWithWarning()
    {
        var files = Enumerable.Range(0, 15).ToDictionary(i => $"f{i:D2}.txt", _ => "x");
        var (result, _) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { MaxFiles = 10 });

        Assert.True(result.Stats.Truncated);
        Assert.Equal(10, result.Stats.FilesScanned);
        Assert.Contains("Stopped after 10 files. Narrow the folder or raise the limit.", result.Warnings);
    }

    [Fact]
    public async Task MaxFiles_DefaultWarningUsesThousandsSeparator()
    {
        var files = Enumerable.Range(0, 2001).ToDictionary(i => $"f{i:D4}.txt", _ => "x");
        var (result, _) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { Mode = CodebaseDiagramMode.FolderArchitecture });

        Assert.True(result.Stats.Truncated);
        Assert.Contains("Stopped after 2,000 files. Narrow the folder or raise the limit.", result.Warnings);
    }

    [Fact]
    public async Task MaxDepth_DoesNotEnterDeeperFolders()
    {
        var files = new Dictionary<string, string>
        {
            ["a.txt"] = "x",
            ["l1/b.txt"] = "x",
            ["l1/l2/c.txt"] = "x",
            ["l1/l2/l3/d.txt"] = "x",
        };

        var (result, source) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { MaxDepth = 2, Mode = CodebaseDiagramMode.FolderArchitecture });

        Assert.Equal(2, result.Stats.FilesScanned);
        Assert.Contains("b.txt", result.MermaidSource);
        Assert.DoesNotContain("c.txt", result.MermaidSource);
        Assert.DoesNotContain("l1/l2", source.EnumeratedDirectories);
    }

    [Fact]
    public async Task MaxNodes_ClassDiagramKeepsMostConnectedTypes()
    {
        var files = new Dictionary<string, string>
        {
            ["Hub.cs"] = "public class Hub { }\n" + string.Join("\n", Enumerable.Range(1, 6).Select(i => $"public class Spoke{i} : Hub {{ }}")),
            ["Lonely.cs"] = string.Join("\n", Enumerable.Range(1, 8).Select(i => $"public class Lonely{i} {{ }}")),
        };

        var (result, _) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { MaxNodes = 10 });

        Assert.Equal(CodebaseDiagramMode.ClassDiagram, result.ResolvedMode);
        Assert.Contains("Showing 10 of 15 types (most connected)", result.Warnings);
        Assert.Equal(10, result.Stats.NodeCount);
        Assert.Contains("[\"Hub\"]", result.MermaidSource);
        Assert.Contains("[\"Spoke6\"]", result.MermaidSource);
        Assert.Equal(6, result.Stats.EdgeCount);
        AssertSyntaxSmoke(result.MermaidSource, CodebaseDiagramMode.ClassDiagram);
    }

    [Fact]
    public async Task MaxNodes_DependencyGraphGroupsByFolder()
    {
        var files = new Dictionary<string, string>();
        for (var i = 0; i < 6; i++)
        {
            files[$"src/a/f{i}.ts"] = $"import './f{(i + 1) % 6}';\nimport '../b/g{i}';\n";
            files[$"src/b/g{i}.ts"] = "import '../c/h';\n";
        }

        files["src/c/h.ts"] = "export const h = 1;\n";

        var (result, _) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { MaxNodes = 10, Mode = CodebaseDiagramMode.DependencyGraph });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("Grouped by folder to fit 10 nodes", result.Warnings);
        Assert.Equal(3, result.Stats.NodeCount);
        Assert.Contains("[\"src/a/\"]", result.MermaidSource);
        Assert.Contains("[\"src/b/\"]", result.MermaidSource);
        Assert.Contains("[\"src/c/\"]", result.MermaidSource);
        Assert.Equal(2, result.Stats.EdgeCount);
        AssertSyntaxSmoke(result.MermaidSource, CodebaseDiagramMode.DependencyGraph);
    }

    [Fact]
    public async Task MaxNodes_FolderSummarisesDeepestFoldersFirst()
    {
        var files = new Dictionary<string, string> { ["top.txt"] = "x" };
        for (var i = 0; i < 6; i++) files[$"src/deep/inner/f{i}.txt"] = "x";
        for (var i = 0; i < 4; i++) files[$"src/s{i}.txt"] = "x";
        files["src/deep/inner/more/x.txt"] = "x";

        // 17 nodes unsummarised; "inner" (deepest with a gain) is summarised to reach 11.
        var (fits, _) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { MaxNodes = 11, Mode = CodebaseDiagramMode.FolderArchitecture });
        Assert.Equal(11, fits.Stats.NodeCount);
        Assert.Contains("    subgraph d2[\"deep/\"]\n      direction TB\n      subgraph d3[\"inner/\"]\n        direction TB\n        f6[\"+ 6 files\"]\n        d4[\"+ 1 folder\"]\n      end\n", fits.MermaidSource);
        Assert.Contains("Summarised 1 folder to fit 11 nodes", fits.Warnings);
        AssertSyntaxSmoke(fits.MermaidSource, CodebaseDiagramMode.FolderArchitecture);

        // One node fewer: "deep" is summarised next, hiding "inner".
        var (tighter, _) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { MaxNodes = 10, Mode = CodebaseDiagramMode.FolderArchitecture });
        Assert.Equal(9, tighter.Stats.NodeCount);
        Assert.DoesNotContain("inner/", tighter.MermaidSource);
        Assert.Contains("[\"s0.txt\"]", tighter.MermaidSource);
        Assert.Contains("Summarised 2 folders to fit 10 nodes", tighter.Warnings);
    }

    [Fact]
    public async Task BinaryAndOversizeSourceFiles_AreSkippedAndCounted()
    {
        var files = new Dictionary<string, string>
        {
            ["ok.cs"] = "public class Ok { }",
            ["binary.cs"] = "public class Bin { }\0\0",
            ["huge.cs"] = "public class Huge { }" + new string(' ', 4000),
        };

        var (result, source) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { MaxFileBytes = 2048, Mode = CodebaseDiagramMode.ClassDiagram });

        Assert.Equal(1, result.Stats.FilesScanned);
        Assert.Equal(2, result.Stats.FilesSkipped);
        Assert.Contains("[\"Ok\"]", result.MermaidSource);
        Assert.DoesNotContain("Bin", result.MermaidSource);
        Assert.DoesNotContain("Huge", result.MermaidSource);
        Assert.Contains("binary.cs", source.ReadFiles);
    }

    [Fact]
    public async Task AlwaysSkippedAndDotDirectories_AreNeverEnumerated()
    {
        var files = new Dictionary<string, string>
        {
            ["src/a.ts"] = "import './b';",
            ["src/b.ts"] = "export const b = 1;",
            ["node_modules/react/index.js"] = "module.exports = {};",
            ["node_modules/react/lib/deep.js"] = "x",
            ["src/node_modules/x/y.js"] = "x",
            ["BIN/Debug/app.dll"] = "x",
            [".git/config"] = "x",
            [".vscode/settings.json"] = "{}",
            ["packages/p/index.ts"] = "x",
        };

        var (result, source) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { Mode = CodebaseDiagramMode.FolderArchitecture });

        Assert.DoesNotContain(source.EnumeratedDirectories, d => d.Contains("node_modules", StringComparison.Ordinal) || d.StartsWith(".", StringComparison.Ordinal) || d.StartsWith("BIN", StringComparison.Ordinal) || d.StartsWith("packages", StringComparison.Ordinal));
        Assert.Equal(new[] { string.Empty, "src" }, source.EnumeratedDirectories);
        Assert.Equal(6, result.Stats.DirectoriesSkipped);
        Assert.Equal(2, result.Stats.FilesScanned);
        Assert.Contains("node_modules", CodebaseMermaidGeneratorService.AlwaysSkippedDirectories);
        Assert.Equal(11, CodebaseMermaidGeneratorService.AlwaysSkippedDirectories.Count);
    }

    [Fact]
    public async Task GitIgnore_PrunesIgnoredFoldersUnlessDisabled()
    {
        var files = new Dictionary<string, string>
        {
            [".gitignore"] = "generated/\n*.log\n",
            ["src/.gitignore"] = "!keep.log\n",
            ["src/a.txt"] = "x",
            ["src/keep.log"] = "x",
            ["debug.log"] = "x",
            ["generated/out/x.txt"] = "x",
        };

        var (respected, source) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { Mode = CodebaseDiagramMode.FolderArchitecture });
        Assert.DoesNotContain("generated", source.EnumeratedDirectories);
        Assert.DoesNotContain("debug.log", respected.MermaidSource);
        Assert.Contains("keep.log", respected.MermaidSource);
        Assert.Equal(1, respected.Stats.DirectoriesSkipped);
        Assert.Equal(1, respected.Stats.FilesSkipped);

        var (ignored, _) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { Mode = CodebaseDiagramMode.FolderArchitecture, RespectGitIgnore = false });
        Assert.Contains("debug.log", ignored.MermaidSource);
        Assert.Contains("generated/", ignored.MermaidSource);
    }

    [Fact]
    public async Task Cancellation_BeforeStartThrows()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var service = new CodebaseMermaidGeneratorService(new InMemoryCodebaseFileSource(ClassFixture()));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GenerateAsync(new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root), null, cts.Token));
    }

    [Fact]
    public async Task Cancellation_DuringWalkStopsPromptly()
    {
        using var cts = new CancellationTokenSource();
        var files = Enumerable.Range(0, 500).ToDictionary(i => $"d{i % 10}/f{i}.txt", _ => "x");
        var source = new InMemoryCodebaseFileSource(files);
        var visited = 0;
        source.OnEntry = _ =>
        {
            if (++visited == 20) cts.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CodebaseMermaidGeneratorService(source).GenerateAsync(new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root), null, cts.Token));
        Assert.InRange(visited, 20, 22);
    }

    [Fact]
    public async Task Progress_IsReportedEvery50Files()
    {
        var files = Enumerable.Range(0, 120).ToDictionary(i => $"f{i:D3}.txt", _ => "x");
        var reports = new List<CodebaseScanProgress>();
        var progress = new SynchronousProgress(reports.Add);

        await new CodebaseMermaidGeneratorService(new InMemoryCodebaseFileSource(files)).GenerateAsync(new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root), progress);

        Assert.Equal(new[] { 50, 100, 120 }, reports.Select(r => r.FilesScanned));
        Assert.Equal("f049.txt", reports[0].CurrentPath);
    }

    [Theory]
    [InlineData(CodebaseDiagramMode.ErDiagram, "No Prisma models or SQL CREATE TABLE statements were found.")]
    [InlineData(CodebaseDiagramMode.ClassDiagram, "No classes, interfaces, records or enums were found.")]
    [InlineData(CodebaseDiagramMode.DependencyGraph, "No imports between the scanned files were found.")]
    public async Task ExplicitModeWithNothingToDraw_FailsWithMessage(CodebaseDiagramMode mode, string message)
    {
        var (result, _) = await RunAsync(new Dictionary<string, string> { ["readme.md"] = "hi" }, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { Mode = mode });

        Assert.False(result.Success);
        Assert.Equal(message, result.ErrorMessage);
        Assert.Equal(string.Empty, result.MermaidSource);
        Assert.Equal(mode, result.ResolvedMode);
    }

    [Fact]
    public async Task EmptyFolder_FailsInAutoMode()
    {
        var (result, _) = await RunAsync(new Dictionary<string, string>());
        Assert.False(result.Success);
        Assert.Equal("The folder has no files to show.", result.ErrorMessage);
    }

    [Fact]
    public async Task BlankOrMissingRoot_AsksForAnExistingFolder()
    {
        var blank = await new CodebaseMermaidGeneratorService().GenerateAsync(new CodebaseGenerationOptions("  "));
        var missing = await new CodebaseMermaidGeneratorService().GenerateAsync(new CodebaseGenerationOptions(Path.Combine(Path.GetTempPath(), "md-gen-missing-" + Guid.NewGuid().ToString("N"))));

        Assert.Equal("Choose an existing folder.", blank.ErrorMessage);
        Assert.Equal("Choose an existing folder.", missing.ErrorMessage);
        Assert.False(missing.Success);
    }

    [Fact]
    public void Options_ClampEveryLimit()
    {
        var low = new CodebaseGenerationOptions("x") { MaxDepth = 0, MaxFiles = 1, MaxNodes = -5, MaxFileBytes = 1 };
        var high = new CodebaseGenerationOptions("x") { MaxDepth = 99, MaxFiles = int.MaxValue, MaxNodes = 9999, MaxFileBytes = long.MaxValue };
        var defaults = new CodebaseGenerationOptions("x");

        Assert.Equal((1, 10, 10, 1024L), (low.MaxDepth, low.MaxFiles, low.MaxNodes, low.MaxFileBytes));
        Assert.Equal((20, 20000, 500, 64L * 1024 * 1024), (high.MaxDepth, high.MaxFiles, high.MaxNodes, high.MaxFileBytes));
        Assert.Equal((6, 2000, 150, 512L * 1024, true, false), (defaults.MaxDepth, defaults.MaxFiles, defaults.MaxNodes, defaults.MaxFileBytes, defaults.RespectGitIgnore, defaults.IncludeExternalDependencies));
        Assert.Equal(CodebaseDiagramMode.Auto, defaults.Mode);
    }

    [Fact]
    public async Task Er_AliasesUnsafeNamesAndCapsAttributes()
    {
        var columns = string.Join(",\n", Enumerable.Range(1, 15).Select(i => $"  c{i} INT"));
        var files = new Dictionary<string, string>
        {
            ["schema.sql"] = $"CREATE TABLE `order-items` (\n{columns}\n);\nCREATE TABLE \"2fa codes\" (id INT PRIMARY KEY);\n",
        };

        var (result, _) = await RunAsync(files);

        Assert.Equal(CodebaseDiagramMode.ErDiagram, result.ResolvedMode);
        Assert.Contains("  e1[\"2fa codes\"] {", result.MermaidSource);
        Assert.Contains("  e2[\"order-items\"] {", result.MermaidSource);
        Assert.Contains("    string _more_3_columns", result.MermaidSource);
        Assert.DoesNotContain("c13", result.MermaidSource);
        AssertSyntaxSmoke(result.MermaidSource, CodebaseDiagramMode.ErDiagram);
    }

    [Fact]
    public async Task Class_CapsMembersAndQuotesLabels()
    {
        var members = string.Join("\n", Enumerable.Range(1, 11).Select(i => $"    public int P{i} {{ get; set; }}"));
        var files = new Dictionary<string, string> { ["Big.cs"] = $"public class Big\n{{\n{members}\n}}\n" };

        var (result, _) = await RunAsync(files, new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root) { Mode = CodebaseDiagramMode.ClassDiagram });

        Assert.Contains("    +int P8\n    +3 more…\n", result.MermaidSource);
        Assert.DoesNotContain("P9", result.MermaidSource);
    }

    [Fact]
    public void Labels_EscapeQuotesAndEntityCharacters()
    {
        Assert.Equal("a #quot;b#quot; C#35; #lt;T#gt; #96;x#96;", CodebaseMermaidEmitter.EscapeLabel("a \"b\" C# <T> `x`"));
    }

    // ------------------------------------------------------------------ physical file source

    [Fact]
    public async Task PhysicalSource_PrunesAndHonoursGitIgnoreOnDisk()
    {
        var root = Path.Combine(Path.GetTempPath(), "md-gen-" + Guid.NewGuid().ToString("N"), "shop");
        try
        {
            void Write(string relative, string content)
            {
                var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
            }

            Write(".gitignore", "secret/\n");
            Write(".git/info/exclude", "*.tmp\n");
            Write("src/Models/Animal.cs", "namespace Zoo;\npublic abstract class Animal { public string Name { get; set; } = \"\"; }\n");
            Write("src/Models/Dog.cs", "namespace Zoo;\npublic class Dog : Animal { public Owner Owner { get; set; } = null!; }\n");
            Write("src/Models/Owner.cs", "namespace Zoo;\npublic class Owner { public List<Dog> Dogs { get; } = new(); }\n");
            Write("src/scratch.tmp", "class Ignored {}");
            Write("secret/Hidden.cs", "public class Hidden {}");
            Write("node_modules/pkg/Evil.cs", "public class Evil {}");
            File.WriteAllBytes(Path.Combine(root, "src", "Blob.cs"), new byte[] { 0x63, 0x6C, 0x61, 0x00, 0x73, 0x73 });

            var result = await new CodebaseMermaidGeneratorService().GenerateAsync(new CodebaseGenerationOptions(root));

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(CodebaseDiagramMode.ClassDiagram, result.ResolvedMode);
            Assert.StartsWith("%% Generated by MermaidDiagram from \"shop\" (Class Diagram, 4 files)\nclassDiagram\n", result.MermaidSource);
            Assert.DoesNotContain("Hidden", result.MermaidSource);
            Assert.DoesNotContain("Evil", result.MermaidSource);
            Assert.DoesNotContain("Ignored", result.MermaidSource);
            Assert.Contains("<|-- ", result.MermaidSource);
            Assert.Contains("\"1\" --> \"*\"", result.MermaidSource);
            Assert.Equal(2, result.Stats.FilesSkipped); // Blob.cs (binary) + scratch.tmp (info/exclude)
            Assert.True(result.Stats.DirectoriesSkipped >= 3); // .git, node_modules, secret
            AssertSyntaxSmoke(result.MermaidSource, CodebaseDiagramMode.ClassDiagram);
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void PhysicalSource_ReadText_DetectsBinaryAndSize()
    {
        var dir = Path.Combine(Path.GetTempPath(), "md-gen-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var text = Path.Combine(dir, "a.cs");
            var binary = Path.Combine(dir, "b.cs");
            var utf16 = Path.Combine(dir, "c.cs");
            File.WriteAllText(text, "class A {}");
            File.WriteAllBytes(binary, new byte[] { 1, 2, 0, 3 });
            File.WriteAllText(utf16, "class C {}", System.Text.Encoding.Unicode);
            var source = new PhysicalCodebaseFileSource();

            Assert.Equal("class A {}", source.ReadText(text, 1024));
            Assert.Null(source.ReadText(text, 5));
            Assert.Null(source.ReadText(binary, 1024));
            Assert.Equal("class C {}", source.ReadText(utf16, 1024));
            Assert.Null(source.ReadText(Path.Combine(dir, "missing.cs"), 1024));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PhysicalSource_DoesNotFollowSymlinks()
    {
        var root = Path.Combine(Path.GetTempPath(), "md-gen-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "real"));
        File.WriteAllText(Path.Combine(root, "real", "a.txt"), "x");
        try
        {
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(root, "loop"), root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                return; // Symlinks need privileges on some Windows setups; nothing to verify then.
            }

            var entries = new PhysicalCodebaseFileSource().Enumerate(root, (_, _) => true, 20, CancellationToken.None).Select(e => e.RelativePath).ToList();

            Assert.Equal(new[] { "real", "real/a.txt" }, entries);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Mermaid smoke check: generated header, the expected diagram line, every id matches
    /// ^[A-Za-z][A-Za-z0-9_]*$, brackets balance and every line has an even number of quotes.
    /// </summary>
    internal static void AssertSyntaxSmoke(string mermaid, CodebaseDiagramMode mode)
    {
        var lines = mermaid.TrimEnd('\n').Split('\n');
        Assert.Matches(@"^%% Generated by MermaidDiagram from ""[^""]*"" \((ER Diagram|Class Diagram|Dependency Graph|Folder Architecture), \d+ files?\)$", lines[0]);
        var expectedHeader = mode switch
        {
            CodebaseDiagramMode.ErDiagram => "erDiagram",
            CodebaseDiagramMode.ClassDiagram => "classDiagram",
            CodebaseDiagramMode.DependencyGraph => "flowchart LR",
            _ => "flowchart TD"
        };
        Assert.Equal(expectedHeader, lines[1]);

        var ids = new List<string>();
        foreach (var line in lines.Skip(2))
        {
            Assert.True(line.Count(c => c == '"') % 2 == 0, $"Unbalanced quotes: {line}");
            var unquoted = Regex.Replace(line, "\"[^\"]*\"", "\"\"");
            Assert.True(unquoted.Count(c => c == '[') == unquoted.Count(c => c == ']'), $"Unbalanced []: {line}");
            Assert.True(unquoted.Count(c => c == '(') == unquoted.Count(c => c == ')'), $"Unbalanced (): {line}");

            Match m;
            if ((m = Regex.Match(line, @"^\s*(?:class|subgraph)\s+([^\s\[~{]+)")).Success) ids.Add(m.Groups[1].Value);
            else if ((m = Regex.Match(unquoted, @"^\s*(\S+)\s+(?:<\|--|<\|\.\.|-->|""""\s+-->|\|\|--o\{|\|\|--o\||\|\|--\|\||\}o--o\{)\s+(?:""""\s+)?(\S+)")).Success)
            {
                ids.Add(m.Groups[1].Value);
                ids.Add(m.Groups[2].Value);
            }
            else if ((m = Regex.Match(line, @"^\s{2}([^\s\[{}]+)(?:\[| \{|$)")).Success && mode != CodebaseDiagramMode.ClassDiagram && !line.Trim().StartsWith("classDef", StringComparison.Ordinal) && line.Trim() != "end")
            {
                ids.Add(m.Groups[1].Value);
            }
        }

        Assert.NotEmpty(ids);
        foreach (var id in ids) Assert.Matches(IdRegex, id);

        var blocks = lines.Where(l => !Regex.IsMatch(l, @"[|}]o--o[{|]|\|\|--[o|][{|]")).Select(l => Regex.Replace(l, "\"[^\"]*\"", "\"\"")).ToList();
        Assert.Equal(blocks.Sum(l => l.Count(c => c == '{')), blocks.Sum(l => l.Count(c => c == '}')));
        Assert.Equal(lines.Count(l => Regex.IsMatch(l, @"^\s*subgraph\s")), lines.Count(l => l.Trim() == "end"));
    }

    /// <summary>Best effort: Pass 2's Chrome QA renders these files. Never fails a test.</summary>
    private static void TryWriteSnapshot(CodebaseDiagramMode mode, string mermaid)
    {
        try
        {
            const string workFolder = "/workspace/mermaid-v160-work";
            if (!Directory.Exists(workFolder)) return;
            var folder = Path.Combine(workFolder, "generator-snapshots");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, mode + ".mmd"), mermaid);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Snapshot not written: {ex.Message}");
        }
    }

    private sealed class SynchronousProgress : IProgress<CodebaseScanProgress>
    {
        private readonly Action<CodebaseScanProgress> _report;

        public SynchronousProgress(Action<CodebaseScanProgress> report) => _report = report;

        public void Report(CodebaseScanProgress value) => _report(value);
    }

    private static async Task<(CodebaseGenerationResult Result, InMemoryCodebaseFileSource Source)> RunAsync(
        Dictionary<string, string> files, CodebaseGenerationOptions? options = null, params string[] emptyDirectories)
    {
        var source = new InMemoryCodebaseFileSource(files, emptyDirectories);
        var result = await new CodebaseMermaidGeneratorService(source).GenerateAsync(options ?? new CodebaseGenerationOptions(InMemoryCodebaseFileSource.Root));
        return (result, source);
    }
}
