using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class AiOutputSafetyScannerTests
{
    [Fact]
    public void SafeDiagram_HasNoWarnings()
    {
        Assert.Empty(AiOutputSafetyScanner.Scan("graph TD\n  A[Start] --> B{Ok?}\n  B -->|yes| C\n  click C href \"https://example.com\" \"Docs\""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Empty_HasNoWarnings(string? code)
    {
        Assert.Empty(AiOutputSafetyScanner.Scan(code));
    }

    [Theory]
    [InlineData("  click A call doSomething()")]
    [InlineData("click A callback \"tooltip\"")]
    [InlineData("click nodeId myFunction")]
    [InlineData("CLICK A CALL alert(1)")]
    public void ClickCallbacks_AreFlagged_WithLine(string clickLine)
    {
        var warnings = AiOutputSafetyScanner.Scan("graph TD\n  A-->B\n" + clickLine);
        Assert.Contains("Runs a JavaScript callback when clicked (line 3)", warnings);
    }

    [Theory]
    [InlineData("click A href \"javascript:alert(1)\"")]
    [InlineData("click A \"data:text/html,<b>x</b>\"")]
    [InlineData("click A href \"vbscript:msgbox\"")]
    public void UnsafeClickTargets_AreFlagged(string clickLine)
    {
        Assert.Contains("Unsafe link target (line 2)", AiOutputSafetyScanner.Scan("graph TD\n" + clickLine));
    }

    [Theory]
    [InlineData("click A href \"https://example.com\"")]
    [InlineData("click A \"mailto:a@b.c\"")]
    [InlineData("click A href \"docs/readme.md\"")]
    public void SafeClickTargets_AreNotFlagged(string clickLine)
    {
        Assert.Empty(AiOutputSafetyScanner.Scan("graph TD\n" + clickLine));
    }

    [Fact]
    public void HrefAttributeInLabel_IsChecked()
    {
        Assert.Contains("Unsafe link target (line 2)", AiOutputSafetyScanner.Scan("graph TD\n  A[\"<a href='javascript:x()'>go</a>\"]"));
    }

    [Theory]
    [InlineData("A[\"<script>alert(1)</script>\"]")]
    [InlineData("A[\"javascript:void(0)\"]")]
    [InlineData("A[\"<img src=x onerror=alert(1)>\"]")]
    [InlineData("A[\"<body onload = run()>\"]")]
    [InlineData("A[\"< SCRIPT src=x>\"]")]
    public void ScriptLikeText_IsFlagged(string line)
    {
        Assert.Contains("Contains script-like text (line 2)", AiOutputSafetyScanner.Scan("graph TD\n" + line));
    }

    [Theory]
    [InlineData("%%{init: {'securityLevel': 'loose'}}%%")]
    [InlineData("%%{init: {\"flowchart\": {\"htmlLabels\": true}}}%%")]
    [InlineData("%%{ init: { 'themeCSS': '.node { fill: red }' } }%%")]
    [InlineData("%%{initialize: {'secure': []}}%%")]
    [InlineData("%%{init: {'dompurifyConfig': {}}}%%")]
    [InlineData("%%{init: {'fontFamily': 'x; background:url(http://evil)'}}%%")]
    public void InitOverrides_AreFlagged(string directive)
    {
        Assert.Contains("Changes renderer configuration (line 1)", AiOutputSafetyScanner.Scan(directive + "\ngraph TD\nA"));
    }

    [Fact]
    public void HarmlessInit_IsNotFlagged()
    {
        Assert.Empty(AiOutputSafetyScanner.Scan("%%{init: {'theme': 'dark', 'fontFamily': 'Segoe UI'}}%%\ngraph TD\nA"));
    }

    [Fact]
    public void MultiLineInit_ReportsKeyLine()
    {
        Assert.Contains("Changes renderer configuration (line 3)", AiOutputSafetyScanner.Scan("%%{init: {\n  'theme': 'dark',\n  'securityLevel': 'loose'\n}}%%\ngraph TD\nA"));
    }

    [Fact]
    public void FrontMatterConfig_IsFlagged()
    {
        var code = "---\ntitle: X\nconfig:\n  securityLevel: loose\n---\nflowchart TD\nA";
        Assert.Contains("Changes renderer configuration (line 4)", AiOutputSafetyScanner.Scan(code));
    }

    [Fact]
    public void FrontMatterWithoutConfig_IsNotFlagged()
    {
        Assert.Empty(AiOutputSafetyScanner.Scan("---\ntitle: secure systems\n---\nflowchart TD\nA"));
    }

    [Fact]
    public void ManyLines_IsVeryLarge()
    {
        var code = "graph TD\n" + string.Join("\n", Enumerable.Repeat("  %% filler", 2001));
        Assert.Contains("Very large diagram", AiOutputSafetyScanner.Scan(code));
    }

    [Fact]
    public void ManyNodes_IsVeryLarge()
    {
        var code = "graph TD\n" + string.Join("\n", Enumerable.Range(0, 600).Select(i => $"  n{i} --> n{i + 1}"));
        Assert.Contains("Very large diagram", AiOutputSafetyScanner.Scan(code));
    }

    [Fact]
    public void ModerateDiagram_IsNotVeryLarge()
    {
        var code = "graph TD\n" + string.Join("\n", Enumerable.Range(0, 200).Select(i => $"  n{i} --> n{i + 1}"));
        Assert.DoesNotContain("Very large diagram", AiOutputSafetyScanner.Scan(code));
    }

    [Fact]
    public void MultipleFindings_AreAllListed_AndDeduplicated()
    {
        var warnings = AiOutputSafetyScanner.Scan("graph TD\nA[\"<script>\"]\nclick A call f()\nclick B href \"javascript:x\"");
        Assert.Contains("Contains script-like text (line 2)", warnings);
        Assert.Contains("Runs a JavaScript callback when clicked (line 3)", warnings);
        Assert.Contains("Unsafe link target (line 4)", warnings);
        Assert.Contains("Contains script-like text (line 4)", warnings);
        Assert.Equal(warnings.Count, warnings.Distinct().Count());
    }

    [Fact]
    public void CrLf_LineNumbersStillCorrect()
    {
        Assert.Contains("Runs a JavaScript callback when clicked (line 3)", AiOutputSafetyScanner.Scan("graph TD\r\nA\r\nclick A call x()"));
    }
}
