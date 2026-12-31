using System.Text;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Scripted <see cref="IGitCommandRunner"/> that records every argument array and checks the
/// §3.5.3 argument rules: paths only after "--", no option-like argument except whitelisted
/// literals, refs only as <c>{ref}^{commit}</c> in rev-parse, only resolved hashes in diff/show.
/// </summary>
internal sealed class FakeGitCommandRunner : IGitCommandRunner
{
    private static readonly HashSet<string> AllowedOptions = new(StringComparer.Ordinal)
    {
        "--literal-pathspecs", "-c", "-z", "-M", "--no-color", "--name-status", "--show-toplevel", "--verify", "--quiet",
        "--no-textconv", "--others", "--exclude-standard", "--cached", "--"
    };

    public FakeGitCommandRunner(string root) => Root = root;

    public string Root { get; }
    public List<(string Cwd, string[] Args)> Calls { get; } = new();
    public List<string> Violations { get; } = new();
    public Dictionary<string, string> Refs { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Blobs { get; } = new(StringComparer.Ordinal);
    public string NameStatus { get; set; } = string.Empty;
    public string Untracked { get; set; } = string.Empty;
    public string LsFiles { get; set; } = string.Empty;
    public bool NoRepository { get; set; }
    public bool GitMissing { get; set; }
    public int DiffExitCode { get; set; }
    public Action? OnCall { get; set; }

    public void AddBlob(string hash, string path, string text) => Blobs[hash + ":" + path] = text;

    public Task<(int ExitCode, string Output)?> RunAsync(string workingDirectory, CancellationToken ct, params string[] arguments)
    {
        ct.ThrowIfCancellationRequested();
        Calls.Add((workingDirectory, arguments.ToArray()));
        OnCall?.Invoke();
        Check(arguments);
        if (GitMissing) return Task.FromResult<(int, string)?>(null);
        return Task.FromResult<(int, string)?>(Respond(arguments));
    }

    private (int, string) Respond(string[] a)
    {
        var command = a.FirstOrDefault(x => x is "rev-parse" or "diff" or "ls-files" or "show");
        switch (command)
        {
            case "rev-parse" when a.Contains("--show-toplevel"):
                return NoRepository ? (128, "") : (0, Root.Replace('\\', '/') + "\n");
            case "rev-parse":
                var spec = a[^1];
                var name = spec.EndsWith("^{commit}", StringComparison.Ordinal) ? spec[..^"^{commit}".Length] : spec;
                return Refs.TryGetValue(name, out var hash) ? (0, hash + "\n") : (1, "");
            case "diff":
                return (DiffExitCode, DiffExitCode == 0 ? NameStatus : "");
            case "ls-files":
                return (0, a.Contains("--cached") ? LsFiles : Untracked);
            case "show":
                return Blobs.TryGetValue(a[^1], out var blob) ? (0, blob) : (128, "");
            default:
                return (1, "");
        }
    }

    private void Check(string[] a)
    {
        var separator = Array.IndexOf(a, "--");
        var end = separator < 0 ? a.Length : separator;
        for (var i = 0; i < end; i++)
        {
            var arg = a[i];
            if (arg.StartsWith('-') && !AllowedOptions.Contains(arg)) Violations.Add($"option-like argument '{arg}' in {string.Join(' ', a)}");
            if (arg == "-c" && (i + 1 >= a.Length || a[i + 1] != "core.quotePath=false")) Violations.Add("unexpected -c value");
        }

        var command = a.FirstOrDefault(x => x is "rev-parse" or "diff" or "ls-files" or "show");
        var commandIndex = Array.IndexOf(a, command);
        switch (command)
        {
            case "rev-parse" when a.Contains("--verify"):
                var spec = a[^1];
                if (!spec.EndsWith("^{commit}", StringComparison.Ordinal) || !GitRefValidator.IsSafeRefName(spec[..^"^{commit}".Length]))
                    Violations.Add($"ref not passed as safe ref^{{commit}}: {spec}");
                break;
            case "diff":
            case "ls-files":
                if (a[0] != "--literal-pathspecs") Violations.Add("pathspec command without --literal-pathspecs");
                if (!a.Contains("-z")) Violations.Add("missing -z");
                if (separator < 0 || separator != a.Length - 2) Violations.Add("path must follow --");
                if (command == "diff")
                {
                    foreach (var arg in a.Skip(commandIndex + 1).Take(end - commandIndex - 1).Where(x => !x.StartsWith('-')))
                    {
                        if (!GitRefValidator.IsResolvedHash(arg)) Violations.Add($"non-hash revision in diff: {arg}");
                    }
                }
                break;
            case "show":
                var target = a[^1];
                var colon = target.IndexOf(':');
                if (colon < 0 || !GitRefValidator.IsResolvedHash(target[..colon])) Violations.Add($"show without a resolved hash: {target}");
                if (colon >= 0 && !GitDiagramHistoryService.IsSafeRelativePath(target[(colon + 1)..])) Violations.Add($"unsafe show path: {target}");
                break;
        }
    }
}

/// <summary>The in-memory generator source, answering for whatever root folder it is asked about.</summary>
internal sealed class AnyRootFileSource : ICodebaseFileSource
{
    private readonly InMemoryCodebaseFileSource _inner;
    public AnyRootFileSource(IReadOnlyDictionary<string, string> files) => _inner = new InMemoryCodebaseFileSource(files);

    public IEnumerable<CodebaseEntry> Enumerate(string root, Func<string, bool, bool> includeEntry, int maxDepth, CancellationToken ct) =>
        _inner.Enumerate(InMemoryCodebaseFileSource.Root, includeEntry, maxDepth, ct);

    public string? ReadText(string fullPath, long maxBytes) => _inner.ReadText(fullPath, maxBytes);
}

internal sealed class PrDiffFixedTimeProvider : TimeProvider
{
    private readonly DateTimeOffset _now;
    public PrDiffFixedTimeProvider(DateTimeOffset now) => _now = now;
    public override DateTimeOffset GetUtcNow() => _now;
}

/// <summary>PrDiagramDiffService (§3.5.5) with a fake git runner, an in-memory working tree and generator.</summary>
public sealed class PrDiagramDiffServiceTests
{
    private const string Fence = "```";
    private const string BaseHash = "1111111111111111111111111111111111111111";
    private const string HeadHash = "2222222222222222222222222222222222222222";
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mdd-v170-fakerepo"));
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeGitCommandRunner _git = new(Root);
    private readonly Dictionary<string, string> _disk = new(StringComparer.Ordinal);
    private readonly List<string> _reads = new();
    private Dictionary<string, string> _sourceFiles = CodebaseMermaidGeneratorServiceTests.ClassFixture();

    public PrDiagramDiffServiceTests()
    {
        _git.Refs["main"] = BaseHash;
        _git.Refs["feature"] = HeadHash;
    }

    private static string Full(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Disk(string relative, string text) => _disk[Full(relative)] = text;

    private PrDiagramDiffService Service() => new(_git,
        new CodebaseMermaidGeneratorService(new AnyRootFileSource(_sourceFiles)),
        path => { _reads.Add(path); return _disk.TryGetValue(path, out var text) ? text : null; },
        new PrDiffFixedTimeProvider(Now));

    private Task<PrDiffReport> RefDiff(string? path = null, string baseRef = "main", string? headRef = null) =>
        Service().RunAsync(new PrDiffRequest(PrDiffMode.RefDiff, path ?? Root, baseRef, headRef, null, CodebaseDiagramMode.Auto, null));

    private Task<PrDiffReport> Drift(string path, string? sourceDir = null, CodebaseDiagramMode mode = CodebaseDiagramMode.Auto, int? diagram = null) =>
        Service().RunAsync(new PrDiffRequest(PrDiffMode.DriftCheck, path, null, null, sourceDir, mode, diagram));

    private static string Md(params (string Heading, string Code)[] diagrams)
    {
        var builder = new StringBuilder("# Doc\n\nIntro prose.\n\n");
        foreach (var (heading, code) in diagrams)
        {
            builder.Append("## ").Append(heading).Append("\n\n").Append(Fence).Append("mermaid\n").Append(code).Append('\n').Append(Fence).Append("\n\n");
        }
        return builder.ToString();
    }

    private const string FlowV1 = "flowchart TD\n  A[Start] --> B[Pay]";
    private const string FlowV2 = "flowchart TD\n  A[Start] --> B[Pay 3DS]\n  B --> F[Fraud]";

    private void AssertNoViolations() => Assert.True(_git.Violations.Count == 0, string.Join("\n", _git.Violations));

    #region Mode A: files and diagrams

    [Fact]
    public async Task ModifiedFile_ReportsTheChangedDiagram()
    {
        _git.NameStatus = "M\0docs/a.md\0";
        _git.AddBlob(BaseHash, "docs/a.md", Md(("Checkout flow", FlowV1)));
        Disk("docs/a.md", Md(("Checkout flow", FlowV2)));

        var report = await RefDiff();

        Assert.Empty(report.Errors);
        var file = Assert.Single(report.Files);
        Assert.Equal("docs/a.md", file.Path);
        Assert.Equal(PrFileStatus.Modified, file.Status);
        var diagram = Assert.Single(file.Diagrams);
        Assert.Equal(0, diagram.Index);
        Assert.Equal("Checkout flow", diagram.Title);
        Assert.Equal("flowchart", diagram.DiagramType);
        Assert.Equal(FlowV1, diagram.BeforeCode);
        Assert.Equal(FlowV2, diagram.AfterCode);
        Assert.Equal(1, report.Totals.FilesChanged);
        Assert.Equal(1, report.Totals.DiagramsChanged);
        Assert.Equal(1, report.Totals.AddedNodes);
        Assert.Equal(1, report.Totals.ModifiedNodes);
        Assert.Equal(1, report.Totals.AddedEdges);
        Assert.Equal(BaseHash, report.BaseHash);
        Assert.Null(report.HeadHash);
        Assert.True(report.HeadIsWorkingTree);
        Assert.Equal(Root, report.RepositoryRoot);
        Assert.Equal(Now, report.GeneratedAt);
        AssertNoViolations();
    }

    [Fact]
    public async Task DiagramLine_IsTheFenceLine()
    {
        _git.NameStatus = "M\0a.md\0";
        _git.AddBlob(BaseHash, "a.md", Md(("Flow", FlowV1)));
        Disk("a.md", Md(("Flow", FlowV2)));
        var diagram = Assert.Single(Assert.Single((await RefDiff()).Files).Diagrams);
        Assert.Equal(7, diagram.Line);
    }

    [Fact]
    public async Task AddedFile_HasNoBefore_AndEverythingAdded()
    {
        _git.NameStatus = "A\0new.mmd\0";
        Disk("new.mmd", FlowV2);
        var report = await RefDiff();
        var file = Assert.Single(report.Files);
        Assert.Equal(PrFileStatus.Added, file.Status);
        var diagram = Assert.Single(file.Diagrams);
        Assert.Null(diagram.BeforeCode);
        Assert.Equal(3, diagram.Diff.Summary.AddedNodes);
        Assert.DoesNotContain(_git.Calls, c => c.Args.Contains("show"));
    }

    [Fact]
    public async Task DeletedFile_HasNoAfter_AndEverythingRemoved()
    {
        _git.NameStatus = "D\0old.mmd\0";
        _git.AddBlob(BaseHash, "old.mmd", FlowV1);
        var report = await RefDiff();
        var diagram = Assert.Single(Assert.Single(report.Files).Diagrams);
        Assert.Equal(PrFileStatus.Deleted, report.Files[0].Status);
        Assert.Null(diagram.AfterCode);
        Assert.Equal(2, diagram.Diff.Summary.RemovedNodes);
        Assert.Empty(_reads);
    }

    [Fact]
    public async Task RenamedFile_ReadsTheBaseVersionFromTheOldPath()
    {
        _git.NameStatus = "R090\0old/flow.mmd\0new/flow.mmd\0";
        _git.AddBlob(BaseHash, "old/flow.mmd", FlowV1);
        Disk("new/flow.mmd", FlowV2);
        var report = await RefDiff();
        var file = Assert.Single(report.Files);
        Assert.Equal(PrFileStatus.Renamed, file.Status);
        Assert.Equal("new/flow.mmd", file.Path);
        Assert.Equal("old/flow.mmd", file.OldPath);
        Assert.Contains(_git.Calls, c => c.Args.SequenceEqual(new[] { "show", "--no-textconv", BaseHash + ":old/flow.mmd" }));
        AssertNoViolations();
    }

    [Fact]
    public async Task RenameWithoutDiagramChange_IsNotListed()
    {
        _git.NameStatus = "R100\0a.mmd\0b.mmd\0";
        _git.AddBlob(BaseHash, "a.mmd", FlowV1);
        Disk("b.mmd", FlowV1);
        var report = await RefDiff();
        Assert.Empty(report.Files);
        Assert.Equal(1, report.FilesWithoutDiagramChanges);
    }

    [Fact]
    public async Task ProseOnlyChange_IsCountedNotListed()
    {
        _git.NameStatus = "M\0docs/a.md\0";
        _git.AddBlob(BaseHash, "docs/a.md", Md(("Flow", FlowV1)));
        Disk("docs/a.md", Md(("Flow", FlowV1)).Replace("Intro prose.", "Better intro prose."));
        var report = await RefDiff();
        Assert.Empty(report.Files);
        Assert.Equal(1, report.FilesWithoutDiagramChanges);
        Assert.Equal(0, report.Totals.DiagramsChanged);
    }

    [Fact]
    public async Task TwoDiagrams_OnlyTheChangedOneIsListed()
    {
        _git.NameStatus = "M\0a.md\0";
        _git.AddBlob(BaseHash, "a.md", Md(("First", "flowchart LR\n  X --> Y"), ("Second", FlowV1)));
        Disk("a.md", Md(("First", "flowchart LR\n  X --> Y"), ("Second", FlowV2)));
        var file = Assert.Single((await RefDiff()).Files);
        var diagram = Assert.Single(file.Diagrams);
        Assert.Equal(1, diagram.Index);
        Assert.Equal("Second", diagram.Title);
        Assert.Equal(1, file.UnchangedDiagramCount);
    }

    [Fact]
    public async Task NonStructuralType_IsKeptWhenItsTextChanged()
    {
        _git.NameStatus = "M\0pie.mmd\0";
        _git.AddBlob(BaseHash, "pie.mmd", "pie\n  \"a\" : 1");
        Disk("pie.mmd", "pie\n  \"a\" : 2");
        var diagram = Assert.Single(Assert.Single((await RefDiff()).Files).Diagrams);
        Assert.False(diagram.Diff.IsStructural);
        Assert.Equal("pie", diagram.DiagramType);
    }

    [Fact]
    public async Task Titles_FallBackToCommentThenDiagramNumber()
    {
        _git.NameStatus = "A\0a.mmd\0A\0b.mmd\0";
        Disk("a.mmd", "%% Login sequence\nsequenceDiagram\n  A->>B: hi");
        Disk("b.mmd", "flowchart TD\n  A --> B");
        var report = await RefDiff();
        Assert.Equal("Login sequence", report.Files[0].Diagrams[0].Title);
        Assert.Equal("Diagram 1", report.Files[1].Diagrams[0].Title);
    }

    [Fact]
    public async Task UntrackedFiles_AreAdded_InWorkingTreeMode()
    {
        _git.NameStatus = "M\0a.mmd\0";
        _git.Untracked = "new.md\0notes.txt\0a.mmd\0";
        _git.AddBlob(BaseHash, "a.mmd", FlowV1);
        Disk("a.mmd", FlowV2);
        Disk("new.md", Md(("New", "flowchart TD\n  N --> M")));
        var report = await RefDiff();
        Assert.Equal(new[] { "a.mmd", "new.md" }, report.Files.Select(f => f.Path));
        Assert.Equal(PrFileStatus.Added, report.Files[1].Status);
        Assert.Contains(_git.Calls, c => c.Args.Contains("ls-files") && c.Args.Contains("--others") && c.Args.Contains("--exclude-standard"));
        AssertNoViolations();
    }

    [Fact]
    public async Task HeadRef_ReadsBothSidesFromGit_AndSkipsUntracked()
    {
        _git.NameStatus = "M\0a.mmd\0";
        _git.AddBlob(BaseHash, "a.mmd", FlowV1);
        _git.AddBlob(HeadHash, "a.mmd", FlowV2);
        var report = await RefDiff(headRef: "feature");
        Assert.Single(report.Files);
        Assert.Equal(HeadHash, report.HeadHash);
        Assert.False(report.HeadIsWorkingTree);
        Assert.Empty(_reads);
        Assert.DoesNotContain(_git.Calls, c => c.Args.Contains("ls-files"));
        var diff = Assert.Single(_git.Calls, c => c.Args.Contains("diff"));
        Assert.Equal(new[] { "--literal-pathspecs", "-c", "core.quotePath=false", "diff", "--name-status", "-z", "-M", "--no-color", BaseHash, HeadHash, "--", "." }, diff.Args);
        AssertNoViolations();
    }

    [Fact]
    public async Task UnsupportedExtensions_AreIgnored()
    {
        _git.NameStatus = "M\0src/app.cs\0M\0readme.txt\0M\0flow.mermaid\0";
        _git.AddBlob(BaseHash, "flow.mermaid", FlowV1);
        Disk("flow.mermaid", FlowV2);
        var report = await RefDiff();
        Assert.Equal("flow.mermaid", Assert.Single(report.Files).Path);
        Assert.Equal(0, report.FilesWithoutDiagramChanges);
        Assert.DoesNotContain(_git.Calls, c => c.Args.Any(a => a.Contains("app.cs")));
    }

    [Fact]
    public async Task FolderPath_IsThePathspec_AndOtherFilesAreFiltered()
    {
        _git.NameStatus = "M\0docs/a.mmd\0M\0other/b.mmd\0M\0docsx/c.mmd\0";
        _git.AddBlob(BaseHash, "docs/a.mmd", FlowV1);
        Disk("docs/a.mmd", FlowV2);
        var report = await RefDiff(Full("docs"));
        Assert.Equal("docs/a.mmd", Assert.Single(report.Files).Path);
        var diff = Assert.Single(_git.Calls, c => c.Args.Contains("diff"));
        Assert.Equal(new[] { "--", "docs" }, diff.Args[^2..]);
        var untracked = Assert.Single(_git.Calls, c => c.Args.Contains("ls-files"));
        Assert.Equal(new[] { "--", "docs" }, untracked.Args[^2..]);
    }

    [Fact]
    public async Task FilePath_IsThePathspec_AndGitRunsFromItsFolderForTheRoot()
    {
        _git.NameStatus = "M\0docs/a.mmd\0";
        _git.AddBlob(BaseHash, "docs/a.mmd", FlowV1);
        Disk("docs/a.mmd", FlowV2);
        await RefDiff(Full("docs/a.mmd"));
        Assert.Equal(Full("docs"), _git.Calls[0].Cwd);
        Assert.Equal(new[] { "rev-parse", "--show-toplevel" }, _git.Calls[0].Args);
        Assert.Equal("docs/a.mmd", Assert.Single(_git.Calls, c => c.Args.Contains("diff")).Args[^1]);
        Assert.All(_git.Calls.Skip(1), c => Assert.Equal(Root, c.Cwd));
    }

    [Fact]
    public async Task OptionLikeFileNames_AreSkippedAtTheRoot_AndSafeInSubfolders()
    {
        _git.NameStatus = "A\0-rf.md\0A\0docs/-x.md\0";
        Disk("-rf.md", Md(("X", FlowV1)));
        Disk("docs/-x.md", Md(("X", FlowV1)));
        var report = await RefDiff();
        Assert.Equal("docs/-x.md", Assert.Single(report.Files).Path);
        Assert.Contains(report.Warnings, w => w.Contains("-rf.md"));
        Assert.DoesNotContain(_reads, r => r.EndsWith(Path.DirectorySeparatorChar + "-rf.md", StringComparison.Ordinal));
        AssertNoViolations();
    }

    [Fact]
    public async Task ChangedFileCap_TruncatesWithAWarning()
    {
        var builder = new StringBuilder();
        for (var i = 0; i < PrDiagramDiffService.MaxChangedFiles + 5; i++)
        {
            builder.Append("A\0f").Append(i.ToString("0000")).Append(".mmd\0");
        }
        _git.NameStatus = builder.ToString();
        var report = await RefDiff();
        Assert.True(report.Truncated);
        Assert.Contains(report.Warnings, w => w.Contains("only the first 500"));
        Assert.Equal(PrDiagramDiffService.MaxChangedFiles, _reads.Count);
    }

    [Fact]
    public async Task OversizeGitBlob_IsSkippedWithAWarning()
    {
        _git.NameStatus = "M\0big.mmd\0";
        _git.AddBlob(BaseHash, "big.mmd", "flowchart TD\n" + new string('x', PrDiagramDiffService.MaxFileBytes + 1));
        Disk("big.mmd", FlowV2);
        var report = await RefDiff();
        Assert.Empty(report.Files);
        Assert.Contains(report.Warnings, w => w.Contains("big.mmd"));
        Assert.Empty(report.Errors);
    }

    [Fact]
    public async Task OversizeWorkingTreeFile_IsSkipped()
    {
        _git.NameStatus = "A\0big.md\0";
        Disk("big.md", new string('x', PrDiagramDiffService.MaxFileBytes + 1));
        var report = await RefDiff();
        Assert.Empty(report.Files);
        Assert.Contains(report.Warnings, w => w.Contains("big.md"));
    }

    [Fact]
    public async Task TraversalPathsFromGit_AreNeverReadOrShown()
    {
        _git.NameStatus = "M\0../outside.md\0";
        Disk("../outside.md", FlowV2);
        var report = await RefDiff();
        Assert.Empty(report.Files);
        Assert.Empty(_reads);
        Assert.DoesNotContain(_git.Calls, c => c.Args.Contains("show"));
    }

    [Fact]
    public async Task RefsOnlyReachRevParse_AsCommitPeel()
    {
        _git.NameStatus = "M\0a.mmd\0";
        _git.AddBlob(BaseHash, "a.mmd", FlowV1);
        _git.AddBlob(HeadHash, "a.mmd", FlowV2);
        await RefDiff(baseRef: "main", headRef: "feature");
        var refCalls = _git.Calls.Where(c => c.Args.Any(a => a.Contains("main") || a.Contains("feature"))).ToList();
        Assert.Equal(2, refCalls.Count);
        Assert.Equal(new[] { "rev-parse", "--verify", "--quiet", "main^{commit}" }, refCalls[0].Args);
        Assert.Equal(new[] { "rev-parse", "--verify", "--quiet", "feature^{commit}" }, refCalls[1].Args);
        AssertNoViolations();
    }

    [Fact]
    public async Task Sha256Hashes_AreAccepted()
    {
        var sha256 = new string('a', 64);
        _git.Refs["main"] = sha256;
        _git.NameStatus = "M\0a.mmd\0";
        _git.AddBlob(sha256, "a.mmd", FlowV1);
        Disk("a.mmd", FlowV2);
        var report = await RefDiff();
        Assert.Equal(sha256, report.BaseHash);
        Assert.Single(report.Files);
    }

    #endregion

    #region Mode A: errors

    [Fact]
    public async Task UnknownRef_IsAnError_ExitOne()
    {
        var report = await RefDiff(baseRef: "nope");
        Assert.Contains(report.Errors, e => e.Contains("Couldn't resolve --base 'nope'"));
        Assert.Equal(1, report.Totals.ErrorCount);
        Assert.Equal(PrDiffExitCodes.Error, PrDiagramDiffService.GetExitCode(report, failOnDrift: false));
        Assert.DoesNotContain(_git.Calls, c => c.Args.Contains("diff"));
    }

    [Fact]
    public async Task UnknownHeadRef_IsAnError()
    {
        var report = await RefDiff(headRef: "missing");
        Assert.Contains(report.Errors, e => e.Contains("--head 'missing'"));
    }

    [Theory]
    [InlineData("--output=/tmp/pwned")]
    [InlineData("a..b")]
    [InlineData("-c")]
    public async Task UnsafeRef_IsRejectedBeforeAnyGitCall(string badRef)
    {
        var report = await RefDiff(baseRef: badRef);
        Assert.Contains(report.Errors, e => e.Contains("not a valid git ref"));
        Assert.Empty(_git.Calls);
    }

    [Fact]
    public async Task RevParseGarbage_IsNotTrustedAsAHash()
    {
        _git.Refs["main"] = "--output=x";
        var report = await RefDiff();
        Assert.Single(report.Errors);
        Assert.DoesNotContain(_git.Calls, c => c.Args.Contains("diff"));
    }

    [Fact]
    public async Task NotARepository_IsAnError()
    {
        _git.NoRepository = true;
        var report = await RefDiff();
        Assert.Contains(report.Errors, e => e.Contains("not inside a git repository"));
        Assert.Equal(1, PrDiagramDiffService.GetExitCode(report, false));
    }

    [Fact]
    public async Task GitMissing_IsAnError()
    {
        _git.GitMissing = true;
        var report = await RefDiff();
        Assert.Single(report.Errors);
        Assert.Single(_git.Calls);
    }

    [Fact]
    public async Task DiffFailure_IsAnError()
    {
        _git.DiffExitCode = 128;
        var report = await RefDiff();
        Assert.Contains(report.Errors, e => e.Contains("git diff failed"));
    }

    [Fact]
    public async Task Cancellation_BecomesAnError_NotAnException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var report = await Service().RunAsync(new PrDiffRequest(PrDiffMode.RefDiff, Root, "main", null, null, CodebaseDiagramMode.Auto, null), ct: cts.Token);
        Assert.Contains(report.Errors, e => e.Contains("cancelled"));
    }

    [Fact]
    public async Task NullRequest_IsAnError()
    {
        var report = await Service().RunAsync(null!);
        Assert.Single(report.Errors);
    }

    [Fact]
    public async Task Progress_IsReported()
    {
        _git.NameStatus = "M\0a.mmd\0";
        _git.AddBlob(BaseHash, "a.mmd", FlowV1);
        Disk("a.mmd", FlowV2);
        var messages = new List<string>();
        await Service().RunAsync(new PrDiffRequest(PrDiffMode.RefDiff, Root, "main", null, null, CodebaseDiagramMode.Auto, null), new SyncProgress(messages));
        Assert.Contains(messages, m => m.Contains("a.mmd"));
    }

    private sealed class SyncProgress : IProgress<string>
    {
        private readonly List<string> _messages;
        public SyncProgress(List<string> messages) => _messages = messages;
        public void Report(string value) => _messages.Add(value);
    }

    #endregion

    #region Mode B: drift

    private async Task<string> GenerateAsync(Dictionary<string, string>? files = null)
    {
        var generator = new CodebaseMermaidGeneratorService(new AnyRootFileSource(files ?? _sourceFiles));
        var result = await generator.GenerateAsync(new CodebaseGenerationOptions(Full("src")) { Mode = CodebaseDiagramMode.ClassDiagram });
        Assert.True(result.Success, result.ErrorMessage);
        return result.MermaidSource;
    }

    private static string WithMarker(string code, string marker = "<!-- mermaid-drift: source=../src mode=class -->") =>
        "# Architecture\n\n" + marker + "\n" + Fence + "mermaid\n" + code + "\n" + Fence + "\n";

    [Fact]
    public async Task Drift_Clean_WhenCommittedEqualsGenerated()
    {
        Disk("docs/arch.md", WithMarker(await GenerateAsync()));
        var report = await Drift(Full("docs/arch.md"));
        var check = Assert.Single(report.DriftChecks);
        Assert.Equal(DriftStatus.Clean, check.Status);
        Assert.Equal("docs/arch.md", check.File);
        Assert.Equal(3, check.Line);
        Assert.Equal("../src", check.Source);
        Assert.Equal(CodebaseDiagramMode.ClassDiagram, check.Mode);
        Assert.False(check.Diff!.Summary.HasChanges);
        Assert.Equal(PrDiffExitCodes.Clean, PrDiagramDiffService.GetExitCode(report, false));
        Assert.Equal(0, report.Totals.DriftCount);
    }

    [Fact]
    public async Task Drift_OrdinalRenumbering_IsNotDrift()
    {
        var generated = await GenerateAsync();
        // As if the diagram had been generated when another class sorted first: every id shifted by one
        var renumbered = System.Text.RegularExpressions.Regex.Replace(generated, @"\bc(\d+)\b", m => "c" + (int.Parse(m.Groups[1].Value) + 1))
            .Replace("7 files", "9 files");
        Assert.NotEqual(generated, renumbered);
        Disk("docs/arch.md", WithMarker(renumbered));
        var check = Assert.Single((await Drift(Full("docs/arch.md"))).DriftChecks);
        Assert.Equal(DriftStatus.Clean, check.Status);
    }

    [Fact]
    public async Task Drift_ClassInsertedAtTheFront_IsDriftOnlyForTheNewClass()
    {
        var committed = await GenerateAsync();
        _sourceFiles = new Dictionary<string, string>(_sourceFiles) { ["src/Domain/Address.cs"] = "namespace Shop.Domain;\npublic class Address { public string Street { get; set; } }\n" };
        Disk("docs/arch.md", WithMarker(committed));
        var report = await Drift(Full("docs/arch.md"));
        var check = Assert.Single(report.DriftChecks);
        Assert.Equal(DriftStatus.Drift, check.Status);
        var added = Assert.Single(check.Diff!.Nodes, n => n.Kind == DiagramChangeKind.Added);
        Assert.Equal("Address", added.Id);
        Assert.Equal(0, check.Diff.Summary.RemovedNodes);
        Assert.Equal(0, check.Diff.Summary.ModifiedNodes);
        Assert.All(check.CanonicalTextDiff!.Lines.Where(l => l.Kind != DiffLineKind.Unchanged), l => Assert.Contains(l.Text.Trim(), new[] { "class «Address»[\"Address\"] {", "+string Street", "}" }));
    }

    [Fact]
    public async Task Drift_MemberAdded_IsDrift_ExitTwo()
    {
        var committed = await GenerateAsync();
        var files = new Dictionary<string, string>(_sourceFiles);
        files["src/Domain/Customer.cs"] = "namespace Shop.Domain;\n\npublic record Customer(string Name, string Email, string Phone);\n";
        _sourceFiles = files;
        Disk("docs/arch.md", WithMarker(committed));

        var report = await Drift(Full("docs/arch.md"));
        var check = Assert.Single(report.DriftChecks);
        Assert.Equal(DriftStatus.Drift, check.Status);
        Assert.True(check.CanonicalTextDiff!.Summary.HasChanges);
        Assert.Contains(check.CanonicalTextDiff.Lines, l => l.Kind == DiffLineKind.Added && l.Text.Contains("Phone"));
        Assert.Contains("differs", check.Message);
        Assert.Equal(1, report.Totals.DriftCount);
        Assert.Equal(PrDiffExitCodes.Drift, PrDiagramDiffService.GetExitCode(report, false));
    }

    [Fact]
    public async Task Drift_GeneratorFailure_IsAnError()
    {
        Disk("docs/arch.md", WithMarker("classDiagram\n  class c1[\"A\"]"));
        _sourceFiles = new Dictionary<string, string> { ["readme.txt"] = "no code" };
        var report = await Drift(Full("docs/arch.md"));
        var check = Assert.Single(report.DriftChecks);
        Assert.Equal(DriftStatus.Error, check.Status);
        Assert.StartsWith("Generator failed:", check.Message);
        Assert.Equal(1, report.Totals.ErrorCount);
        Assert.Equal(PrDiffExitCodes.Error, PrDiagramDiffService.GetExitCode(report, false));
    }

    [Fact]
    public async Task Drift_SourceOutsideTheRepository_IsAnError()
    {
        Disk("docs/arch.md", WithMarker("classDiagram", "<!-- mermaid-drift: source=../../elsewhere mode=class -->"));
        var check = Assert.Single((await Drift(Full("docs/arch.md"))).DriftChecks);
        Assert.Equal(DriftStatus.Error, check.Status);
        Assert.Equal("Drift source is outside the repository", check.Message);
    }

    [Fact]
    public async Task Drift_ErrorOutranksDrift()
    {
        var committed = await GenerateAsync();
        Disk("docs/arch.md", WithMarker(committed + "\n  class c99[\"Stale\"]") + "\n" + WithMarker("classDiagram", "<!-- mermaid-drift: source=../../x mode=class -->"));
        var report = await Drift(Full("docs/arch.md"));
        Assert.Equal(new[] { DriftStatus.Drift, DriftStatus.Error }, report.DriftChecks.Select(c => c.Status));
        Assert.Equal(PrDiffExitCodes.Error, PrDiagramDiffService.GetExitCode(report, false));
    }

    [Fact]
    public async Task Drift_MarkerErrors_AreReportErrors()
    {
        Disk("docs/arch.md", WithMarker("classDiagram", "<!-- mermaid-drift: mode=class -->"));
        var report = await Drift(Full("docs/arch.md"));
        Assert.Empty(report.DriftChecks);
        Assert.Contains(report.Errors, e => e.Contains("needs source="));
        Assert.Equal(1, PrDiagramDiffService.GetExitCode(report, false));
    }

    [Fact]
    public async Task Drift_FolderScan_UsesLsFiles_AndCollectsNotes()
    {
        var generated = await GenerateAsync();
        _git.LsFiles = "docs/arch.md\0docs/plain.md\0docs/gen.md\0src/Domain/Order.cs\0";
        Disk("docs/arch.md", WithMarker(generated));
        Disk("docs/plain.md", "# Plain\n");
        Disk("docs/gen.md", "# Gen\n\n" + Fence + "mermaid\n" + generated + "\n" + Fence + "\n");

        var report = await Drift(Full("docs"));
        Assert.Single(report.DriftChecks);
        Assert.Contains(report.Notes, n => n.StartsWith("docs/gen.md:3:") && n.Contains("without a drift marker"));
        var lsFiles = Assert.Single(_git.Calls, c => c.Args.Contains("ls-files"));
        Assert.Equal(new[] { "--literal-pathspecs", "-c", "core.quotePath=false", "ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", "docs" }, lsFiles.Args);
        Assert.DoesNotContain(_reads, r => r.EndsWith(".cs", StringComparison.Ordinal));
        Assert.Equal(0, PrDiagramDiffService.GetExitCode(report, false));
        AssertNoViolations();
    }

    [Fact]
    public async Task Drift_NoMarkers_GivesANote_AndExitZero()
    {
        Disk("docs/plain.md", "# Plain\n");
        var report = await Drift(Full("docs/plain.md"));
        Assert.Empty(report.DriftChecks);
        Assert.Contains(report.Notes, n => n.Contains("No drift markers found"));
        Assert.Equal(0, PrDiagramDiffService.GetExitCode(report, false));
    }

    [Fact]
    public async Task Drift_WithoutRepository_UsesTheScannedFolderAsRoot()
    {
        _git.NoRepository = true;
        Disk("docs/arch.md", WithMarker(await GenerateAsync(), "<!-- mermaid-drift: source=src mode=class -->"));
        var report = await Drift(Full("docs/arch.md"));
        Assert.Equal(Full("docs"), report.RepositoryRoot);
        Assert.Equal(DriftStatus.Clean, Assert.Single(report.DriftChecks).Status);

        Disk("docs/arch.md", WithMarker("classDiagram", "<!-- mermaid-drift: source=../src mode=class -->"));
        var outside = await Drift(Full("docs/arch.md"));
        Assert.Equal(DriftStatus.Error, Assert.Single(outside.DriftChecks).Status);
    }

    [Fact]
    public async Task Drift_UnreadableFile_IsAnError()
    {
        var report = await Drift(Full("docs/missing.md"));
        Assert.Contains(report.Errors, e => e.Contains("Couldn't read docs/missing.md"));
    }

    [Fact]
    public async Task ExplicitSourceDir_PicksTheGeneratedDiagramByDefault()
    {
        var generated = await GenerateAsync();
        Disk("docs/arch.md", Md(("Hand drawn", "flowchart TD\n  A --> B"), ("Generated", generated)));
        var report = await Drift(Full("docs/arch.md"), Full("src"), CodebaseDiagramMode.ClassDiagram);
        var check = Assert.Single(report.DriftChecks);
        Assert.Equal(1, check.DiagramIndex);
        Assert.Equal(DriftStatus.Clean, check.Status);
        Assert.Equal("src", check.Source);
    }

    [Fact]
    public async Task ExplicitSourceDir_DiagramNumberSelects()
    {
        var generated = await GenerateAsync();
        Disk("docs/arch.md", Md(("Hand drawn", "flowchart TD\n  A --> B"), ("Generated", generated)));
        var check = Assert.Single((await Drift(Full("docs/arch.md"), Full("src"), CodebaseDiagramMode.ClassDiagram, 1)).DriftChecks);
        Assert.Equal(0, check.DiagramIndex);
        Assert.Equal(DriftStatus.Drift, check.Status);
    }

    [Fact]
    public async Task ExplicitSourceDir_DiagramOutOfRange_IsAnError()
    {
        Disk("docs/arch.md", Md(("Only", FlowV1)));
        var report = await Drift(Full("docs/arch.md"), Full("src"), CodebaseDiagramMode.ClassDiagram, 3);
        Assert.Contains(report.Errors, e => e.Contains("--diagram 3 is out of range"));
        Assert.Empty(report.DriftChecks);
    }

    [Fact]
    public async Task ExplicitSourceDir_FileWithoutDiagrams_IsAnError()
    {
        Disk("docs/arch.md", "# nothing\n");
        var report = await Drift(Full("docs/arch.md"), Full("src"));
        Assert.Contains(report.Errors, e => e.Contains("has no mermaid diagram"));
    }

    #endregion

    #region Exit codes

    [Theory]
    [InlineData(PrDiffMode.RefDiff, 0, 0, 0, false, 0)]
    [InlineData(PrDiffMode.RefDiff, 3, 0, 0, false, 0)]
    [InlineData(PrDiffMode.RefDiff, 3, 0, 0, true, 2)]
    [InlineData(PrDiffMode.RefDiff, 0, 0, 0, true, 0)]
    [InlineData(PrDiffMode.RefDiff, 3, 0, 1, true, 1)]
    [InlineData(PrDiffMode.DriftCheck, 0, 0, 0, false, 0)]
    [InlineData(PrDiffMode.DriftCheck, 1, 1, 0, false, 2)]
    [InlineData(PrDiffMode.DriftCheck, 1, 1, 0, true, 2)]
    [InlineData(PrDiffMode.DriftCheck, 1, 1, 1, false, 1)]
    [InlineData(PrDiffMode.DriftCheck, 0, 0, 2, false, 1)]
    public void ExitCodeMatrix(PrDiffMode mode, int diagramsChanged, int drift, int errors, bool failOnDrift, int expected)
    {
        var report = new PrDiffReport(mode, Root, null, null, null, null, Array.Empty<PrFileChange>(), Array.Empty<DriftCheckResult>(),
            new PrDiffTotals(0, diagramsChanged, 0, 0, 0, 0, 0, 0, drift, errors), Array.Empty<string>(), false, Now);
        Assert.Equal(expected, PrDiagramDiffService.GetExitCode(report, failOnDrift));
    }

    [Fact]
    public void ExitCode_NullReport_IsError() => Assert.Equal(1, PrDiagramDiffService.GetExitCode(null!, false));

    #endregion
}
