using Xunit;
using MermaidDiagramApp.Services;
using System;
using System.IO;
using System.Linq;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Unit tests for command-line file argument parsing used when MermaidDiagramApp.exe is
/// launched with files (e.g. double-clicking a .md file in Explorer).
/// Real temporary files are used so existence checks and path resolution are exercised.
/// </summary>
public class CommandLineFileArgumentsTests : IDisposable
{
    private readonly string _root;
    private readonly string _exePath;

    public CommandLineFileArgumentsTests()
    {
        _root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "MermaidCliTests_" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(_root);
        _exePath = Path.Combine(_root, "app", "MermaidDiagramApp.exe");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string CreateFile(params string[] relativeParts)
    {
        var path = Path.Combine(new[] { _root }.Concat(relativeParts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "# Heading\n\nSome text");
        return Path.GetFullPath(path);
    }

    private static string Quote(string value) => "\"" + value + "\"";

    // ---------------------------------------------------------------
    // No arguments
    // ---------------------------------------------------------------

    [Fact]
    public void Parse_NullArgs_ReturnsEmpty()
    {
        var result = CommandLineFileArguments.Parse((string[]?)null, _root);

        Assert.Empty(result.FilePaths);
        Assert.Empty(result.Errors);
        Assert.False(result.HasFileRequests);
        Assert.False(result.NewWindow);
    }

    [Fact]
    public void Parse_EmptyArgs_ReturnsEmpty()
    {
        var result = CommandLineFileArguments.Parse(Array.Empty<string>(), _root);

        Assert.False(result.HasFileRequests);
    }

    [Fact]
    public void Parse_OnlyExePath_ReturnsEmpty()
    {
        var result = CommandLineFileArguments.Parse(new[] { _exePath }, _root, skipFirstArgument: true);

        Assert.False(result.HasFileRequests);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_EmptyCommandLineString_ReturnsEmpty()
    {
        Assert.False(CommandLineFileArguments.Parse("   ", _root).HasFileRequests);
        Assert.False(CommandLineFileArguments.Parse((string?)null, _root).HasFileRequests);
    }

    // ---------------------------------------------------------------
    // Single .md path
    // ---------------------------------------------------------------

    [Fact]
    public void Parse_SingleAbsoluteMdPath_ReturnsFile()
    {
        var file = CreateFile("doc.md");

        var result = CommandLineFileArguments.Parse(new[] { _exePath, file }, _root, skipFirstArgument: true);

        Assert.Equal(new[] { file }, result.FilePaths);
        Assert.Empty(result.Errors);
        Assert.Equal(new[] { file }, result.RequestedPaths);
    }

    [Theory]
    [InlineData("doc.markdown")]
    [InlineData("diagram.mmd")]
    [InlineData("builder.mmdx")]
    [InlineData("UPPER.MD")]
    public void Parse_SupportedExtensions_AreAccepted(string fileName)
    {
        var file = CreateFile(fileName);

        var result = CommandLineFileArguments.Parse(new[] { file }, _root);

        Assert.Equal(new[] { file }, result.FilePaths);
    }

    // ---------------------------------------------------------------
    // Quoted paths / paths with spaces
    // ---------------------------------------------------------------

    [Fact]
    public void Parse_QuotedPathWithSpaces_FromRawCommandLine_ReturnsFile()
    {
        var file = CreateFile("My Documents", "read me now.md");
        // This is exactly what Explorer produces for: "<exe>" "%1"
        var commandLine = $"{Quote(_exePath)} {Quote(file)}";

        var result = CommandLineFileArguments.Parse(commandLine, _root, skipFirstArgument: true);

        Assert.Equal(new[] { file }, result.FilePaths);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_ArgumentWithLiteralSurroundingQuotes_IsUnquoted()
    {
        var file = CreateFile("folder with spaces", "a b.md");

        var result = CommandLineFileArguments.Parse(new[] { Quote(file) }, _root);

        Assert.Equal(new[] { file }, result.FilePaths);
    }

    [Fact]
    public void Parse_PathWithSpacesInArgv_ReturnsFile()
    {
        var file = CreateFile("dir one", "file two.md");

        var result = CommandLineFileArguments.Parse(new[] { _exePath, file }, _root, skipFirstArgument: true);

        Assert.Equal(new[] { file }, result.FilePaths);
    }

    // ---------------------------------------------------------------
    // Unicode
    // ---------------------------------------------------------------

    [Fact]
    public void Parse_UnicodePath_ReturnsFile()
    {
        var file = CreateFile("Dokumente ÄÖÜ", "日本語 ノート ñ é.md");

        var result = CommandLineFileArguments.Parse($"{Quote(_exePath)} {Quote(file)}", _root, skipFirstArgument: true);

        Assert.Equal(new[] { file }, result.FilePaths);
    }

    // ---------------------------------------------------------------
    // Relative paths
    // ---------------------------------------------------------------

    [Fact]
    public void Parse_RelativePath_ResolvesAgainstCurrentDirectory()
    {
        var file = CreateFile("docs", "relative.md");

        var result = CommandLineFileArguments.Parse(new[] { Path.Combine("docs", "relative.md") }, _root);

        Assert.Equal(new[] { file }, result.FilePaths);
        Assert.True(Path.IsPathFullyQualified(result.FilePaths[0]));
    }

    [Fact]
    public void Parse_RelativePathWithParentSegments_IsNormalized()
    {
        var file = CreateFile("a", "target.md");
        var cwd = Path.Combine(_root, "b");
        Directory.CreateDirectory(cwd);

        var result = CommandLineFileArguments.Parse(new[] { Path.Combine("..", "a", "target.md") }, cwd);

        Assert.Equal(new[] { file }, result.FilePaths);
    }

    [Fact]
    public void Parse_DotSlashDashFileName_IsTreatedAsFile()
    {
        var file = CreateFile("-dash.md");

        var result = CommandLineFileArguments.Parse(new[] { "." + Path.DirectorySeparatorChar + "-dash.md" }, _root);

        Assert.Equal(new[] { file }, result.FilePaths);
    }

    // ---------------------------------------------------------------
    // Multiple files
    // ---------------------------------------------------------------

    [Fact]
    public void Parse_MultipleFiles_PreservesOrder()
    {
        var first = CreateFile("one.md");
        var second = CreateFile("sub dir", "two.markdown");
        var third = CreateFile("three.mmd");

        var commandLine = $"{Quote(_exePath)} {Quote(first)} {Quote(second)} {Quote(third)}";
        var result = CommandLineFileArguments.Parse(commandLine, _root, skipFirstArgument: true);

        Assert.Equal(new[] { first, second, third }, result.FilePaths);
    }

    [Fact]
    public void Parse_DuplicateFiles_AreOpenedOnce()
    {
        var file = CreateFile("dup.md");

        var result = CommandLineFileArguments.Parse(new[] { file, "dup.md", file }, _root);

        Assert.Single(result.FilePaths);
        Assert.Single(result.RequestedPaths);
    }

    [Fact]
    public void Parse_MixOfExistingAndMissing_SeparatesErrors()
    {
        var existing = CreateFile("exists.md");
        var missing = Path.Combine(_root, "missing.md");

        var result = CommandLineFileArguments.Parse(new[] { existing, missing }, _root);

        Assert.Equal(new[] { existing }, result.FilePaths);
        var error = Assert.Single(result.Errors);
        Assert.Equal(CommandLineFileErrorKind.NotFound, error.Kind);
        Assert.Equal(new[] { existing, missing }, result.RequestedPaths);
    }

    // ---------------------------------------------------------------
    // Missing / unsupported / invalid files
    // ---------------------------------------------------------------

    [Fact]
    public void Parse_MissingFile_ReportsFriendlyNotFoundError()
    {
        var missing = Path.Combine(_root, "does not exist.md");

        var result = CommandLineFileArguments.Parse(new[] { _exePath, missing }, _root, skipFirstArgument: true);

        Assert.Empty(result.FilePaths);
        var error = Assert.Single(result.Errors);
        Assert.Equal(CommandLineFileErrorKind.NotFound, error.Kind);
        Assert.Equal(missing, error.FullPath);
        Assert.Contains("does not exist.md", error.Message);
        Assert.Contains("could not be found", error.Message);
        // Still forwarded so a running instance can report it
        Assert.Equal(new[] { missing }, result.RequestedPaths);
    }

    [Fact]
    public void Parse_Directory_IsReportedAsNotFound()
    {
        var dir = Path.Combine(_root, "folder.md");
        Directory.CreateDirectory(dir);

        var result = CommandLineFileArguments.Parse(new[] { dir }, _root);

        Assert.Empty(result.FilePaths);
        Assert.Equal(CommandLineFileErrorKind.NotFound, Assert.Single(result.Errors).Kind);
    }

    [Fact]
    public void Parse_UnsupportedExtension_ReportsError()
    {
        var file = CreateFile("notes.txt");

        var result = CommandLineFileArguments.Parse(new[] { file }, _root);

        Assert.Empty(result.FilePaths);
        var error = Assert.Single(result.Errors);
        Assert.Equal(CommandLineFileErrorKind.UnsupportedType, error.Kind);
        Assert.Contains("notes.txt", error.Message);
    }

    [Fact]
    public void Parse_PathWithNullCharacter_ReportsInvalidPath()
    {
        var result = CommandLineFileArguments.Parse(new[] { "bad\0name.md" }, _root);

        Assert.Empty(result.FilePaths);
        Assert.Equal(CommandLineFileErrorKind.InvalidPath, Assert.Single(result.Errors).Kind);
    }

    [Fact]
    public void Parse_UsesInjectedFileExistsCheck()
    {
        var path = Path.Combine(_root, "virtual.md");

        var result = CommandLineFileArguments.Parse(new[] { path }, _root, fileExists: _ => true);

        Assert.Equal(new[] { path }, result.FilePaths);
    }

    // ---------------------------------------------------------------
    // Executable path and switches
    // ---------------------------------------------------------------

    [Fact]
    public void Parse_SkipFirstArgument_SkipsExePathEvenWithoutExtension()
    {
        var file = CreateFile("x.md");

        var result = CommandLineFileArguments.Parse(new[] { "MermaidDiagramApp", file }, _root, skipFirstArgument: true);

        Assert.Equal(new[] { file }, result.FilePaths);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("MermaidDiagramApp.exe")]
    [InlineData("MermaidDiagramApp.dll")]
    public void Parse_ExecutableArgument_IsIgnoredWhenNotSkipped(string programName)
    {
        // Launchers sometimes pass the full command line (including the program) as "arguments".
        var file = CreateFile("y.md");
        var program = Path.Combine(_root, "app", programName);

        var result = CommandLineFileArguments.Parse($"{Quote(program)} {Quote(file)}", _root);

        Assert.Equal(new[] { file }, result.FilePaths);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_UnknownSwitches_AreIgnored()
    {
        var file = CreateFile("z.md");

        var result = CommandLineFileArguments.Parse(new[] { _exePath, "-Embedding", "-ServerName:App.AppX.mca", file }, _root, skipFirstArgument: true);

        Assert.Equal(new[] { file }, result.FilePaths);
        Assert.Equal(new[] { "-Embedding", "-ServerName:App.AppX.mca" }, result.IgnoredSwitches);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("--new-window")]
    [InlineData("-n")]
    [InlineData("--NEW-WINDOW")]
    public void Parse_NewWindowSwitch_IsRecognized(string option)
    {
        var file = CreateFile("w.md");

        var result = CommandLineFileArguments.Parse(new[] { option, file }, _root);

        Assert.True(result.NewWindow);
        Assert.Equal(new[] { file }, result.FilePaths);
    }

    [Fact]
    public void Parse_DoubleDash_EndsOptionProcessing()
    {
        var dashFile = CreateFile("-starts-with-dash.md");

        var result = CommandLineFileArguments.Parse(new[] { "--", "-starts-with-dash.md" }, _root);

        Assert.False(result.NewWindow);
        Assert.Equal(new[] { dashFile }, result.FilePaths);
    }

    [Fact]
    public void Parse_FileUri_IsConvertedToLocalPath()
    {
        var file = CreateFile("uri doc.md");
        var uri = new Uri(file).AbsoluteUri;

        var result = CommandLineFileArguments.Parse(new[] { uri }, _root);

        Assert.Equal(new[] { file }, result.FilePaths);
    }

    [Fact]
    public void ParseForwardedPaths_TreatsDashPrefixedEntriesAsFiles()
    {
        var result = CommandLineFileArguments.ParseForwardedPaths(new[] { "-n" }, _root, fileExists: _ => false);

        Assert.False(result.NewWindow);
        Assert.Empty(result.IgnoredSwitches);
        Assert.Single(result.Errors);
    }

    // ---------------------------------------------------------------
    // SplitCommandLine (Windows quoting rules)
    // ---------------------------------------------------------------

    [Theory]
    [InlineData(@"app.exe a.md", new[] { "app.exe", "a.md" })]
    [InlineData("app.exe \"C:\\My Docs\\a b.md\"", new[] { "app.exe", @"C:\My Docs\a b.md" })]
    [InlineData("  \"C:\\Program Files\\App\\app.exe\"\t\"x y.md\"  z.md ", new[] { @"C:\Program Files\App\app.exe", "x y.md", "z.md" })]
    [InlineData("a\\\\\\\"b", new[] { "a\\\"b" })]          // a\\\"b  -> a\"b
    [InlineData("\"a\\\\\" b", new[] { "a\\", "b" })]       // "a\\" b -> a\ , b
    [InlineData("\"say \"\"hi\"\"\"", new[] { "say \"hi\"" })] // "" inside quotes -> literal quote
    [InlineData("\"\"", new[] { "" })]                      // explicit empty argument
    [InlineData(@"C:\dir\file.md", new[] { @"C:\dir\file.md" })] // backslashes not before a quote are literal
    public void SplitCommandLine_FollowsWindowsRules(string commandLine, string[] expected)
    {
        Assert.Equal(expected, CommandLineFileArguments.SplitCommandLine(commandLine));
    }

    [Fact]
    public void SplitCommandLine_Unicode_IsPreserved()
    {
        var tokens = CommandLineFileArguments.SplitCommandLine("app.exe \"C:\\文档\\café 📄.md\"");

        Assert.Equal(new[] { "app.exe", "C:\\文档\\café 📄.md" }, tokens);
    }

    // ---------------------------------------------------------------
    // Error formatting
    // ---------------------------------------------------------------

    [Fact]
    public void FormatErrors_SingleMessage_ReturnsItUnchanged()
    {
        Assert.Equal("one", CommandLineFileArguments.FormatErrors(new[] { "one" }));
    }

    [Fact]
    public void FormatErrors_MultipleMessages_AddsHeaderAndListsAll()
    {
        var text = CommandLineFileArguments.FormatErrors(new[] { "one", "", "two" });

        Assert.StartsWith("The following files could not be opened:", text);
        Assert.Contains("one", text);
        Assert.Contains("two", text);
    }

    [Fact]
    public void FormatErrors_NoMessages_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, CommandLineFileArguments.FormatErrors(Array.Empty<string>()));
    }
}

/// <summary>
/// Tests for the message format used to forward files to an already-running instance.
/// </summary>
public class SingleInstanceProtocolTests
{
    [Fact]
    public void EncodeDecode_RoundTripsUnicodePathsAndSpaces()
    {
        var paths = new[] { @"C:\My Docs\read me.md", @"D:\文档\café 📄.markdown" };

        var decoded = SingleInstanceProtocol.Decode(SingleInstanceProtocol.Encode(paths));

        Assert.Equal(paths, decoded);
    }

    [Fact]
    public void Encode_DropsBlankEntries()
    {
        var decoded = SingleInstanceProtocol.Decode(SingleInstanceProtocol.Encode(new[] { "", "  ", @"C:\a.md" }));

        Assert.Equal(new[] { @"C:\a.md" }, decoded);
    }

    [Fact]
    public void Decode_MalformedPayload_ReturnsEmpty()
    {
        Assert.Empty(SingleInstanceProtocol.Decode(System.Text.Encoding.UTF8.GetBytes("not json")));
        Assert.Empty(SingleInstanceProtocol.Decode(Array.Empty<byte>()));
        Assert.Empty(SingleInstanceProtocol.Decode(null));
    }

    [Fact]
    public void Decode_OversizedPayload_ReturnsEmpty()
    {
        var payload = new byte[SingleInstanceProtocol.MaxPayloadBytes + 1];

        Assert.Empty(SingleInstanceProtocol.Decode(payload));
    }

    [Fact]
    public void Encode_LimitsNumberOfFiles()
    {
        var many = Enumerable.Range(0, SingleInstanceProtocol.MaxFiles + 50).Select(i => $@"C:\f{i}.md");

        var decoded = SingleInstanceProtocol.Decode(SingleInstanceProtocol.Encode(many));

        Assert.Equal(SingleInstanceProtocol.MaxFiles, decoded.Count);
    }
}
