using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Diagram Inspector source edits: label renames for every declaration form, quoting rules,
/// click link insert / replace / remove, the URL allow-list, and the expected-lines check.
/// </summary>
public class MermaidSourceEditServiceTests
{
    private static string Rename(string text, string id, string? kind, string label, bool isMarkdown = false)
    {
        var location = MermaidElementLocator.Locate(text, isMarkdown, 0, id, kind);
        Assert.NotNull(location);
        Assert.True(MermaidSourceEditService.TryRenameLabel(text, location!, label, out var edit, out var error), error);
        Assert.Null(error);
        return MermaidSourceEditService.Apply(text, edit!);
    }

    private static DiagramBlock Block(string text, bool isMarkdown = false, int index = 0) =>
        MermaidElementLocator.EnumerateBlocks(text, isMarkdown)[index];

    #region Rename: flowchart

    [Theory]
    [InlineData("A[Old]", "A[New]")]
    [InlineData("A(Old)", "A(New)")]
    [InlineData("A{Old}", "A{New}")]
    [InlineData("A((Old))", "A((New))")]
    [InlineData("A([Old])", "A([New])")]
    [InlineData("A[[Old]]", "A[[New]]")]
    [InlineData("A[(Old)]", "A[(New)]")]
    [InlineData("A>Old]", "A>New]")]
    [InlineData("A{{Old}}", "A{{New}}")]
    [InlineData("A[/Old/]", "A[/New/]")]
    [InlineData("A[\\Old\\]", "A[\\New\\]")]
    [InlineData("A[\"Old\"]", "A[\"New\"]")]
    [InlineData("A[ Old ]", "A[New]")]
    public void RenameNode_EveryShape_ReplacesOnlyTheLabel(string before, string after)
    {
        var result = Rename("graph TD\n    " + before + " --> B[Keep]", "A", "node", "New");
        Assert.Equal("graph TD\n    " + after + " --> B[Keep]", result);
    }

    [Theory]
    [InlineData("a (b)", "A[\"a (b)\"]")]
    [InlineData("say \"hi\"", "A[\"say #quot;hi#quot;\"]")]
    [InlineData("x|y", "A[\"x|y\"]")]
    [InlineData("50% #1", "A[\"50% #1\"]")]
    [InlineData("a;b", "A[\"a;b\"]")]
    [InlineData("<b>", "A[\"<b>\"]")]
    [InlineData(" padded", "A[\" padded\"]")]
    public void RenameNode_SpecialCharacters_AreQuoted(string label, string expected)
    {
        Assert.Equal("graph TD\n" + expected, Rename("graph TD\nA[Old]", "A", "node", label));
    }

    [Fact]
    public void RenameNode_QuotedRoundShape_KeepsShapeAndQuotes()
    {
        Assert.Equal("graph TD\nA((\"New\"))", Rename("graph TD\nA((\"Old\"))", "A", "node", "New"));
    }

    [Fact]
    public void RenameNode_SecondNodeOnLine_LeavesOthersUntouched()
    {
        Assert.Equal("graph TD\nA[One] --> B(Renamed) & C{Three}", Rename("graph TD\nA[One] --> B(Two) & C{Three}", "B", "node", "Renamed"));
    }

    [Fact]
    public void RenameNode_UsesFirstDefiningShape()
    {
        Assert.Equal("graph TD\nA --> B\nB[New]\nB[Other]", Rename("graph TD\nA --> B\nB[Old]\nB[Other]", "B", "node", "New"));
    }

    [Fact]
    public void RenameBareNode_InsertsQuotedDeclarationAfterHeader()
    {
        Assert.Equal("graph TD\n    A[\"Start here\"]\n    A --> B", Rename("graph TD\n    A --> B", "A", "node", "Start here"));
        Assert.Equal("graph TD\n    A[\"a #quot;b#quot;\"]\n    A --> B", Rename("graph TD\n    A --> B", "A", "node", "a \"b\""));
    }

    [Fact]
    public void RenameBareNode_InMarkdown_InsertsAfterHeaderInsideTheFence()
    {
        var text = "# T\n\n```mermaid\nflowchart LR\n  X --> Y\n```\n";
        Assert.Equal("# T\n\n```mermaid\nflowchart LR\n  Y[\"Why\"]\n  X --> Y\n```\n", Rename(text, "Y", "node", "Why", isMarkdown: true));
    }

    [Fact]
    public void RenameSubgraph_BracketAndPlainTitle()
    {
        Assert.Equal("graph TD\nsubgraph one [New Title]\nA\nend", Rename("graph TD\nsubgraph one [Old]\nA\nend", "one", "subgraph", "New Title"));
        Assert.Equal("graph TD\nsubgraph one [\"a (b)\"]\nend", Rename("graph TD\nsubgraph one [Old]\nend", "one", "subgraph", "a (b)"));
        Assert.Equal("graph TD\n  subgraph Fresh name\n  end", Rename("graph TD\n  subgraph Old title\n  end", "Old title", "subgraph", "Fresh name"));
        Assert.Equal("graph TD\nsubgraph \"x [y]\"\nend", Rename("graph TD\nsubgraph Old\nend", "Old", "subgraph", "x [y]"));
    }

    #endregion

    #region Rename: sequence, state, class, ER

    [Fact]
    public void RenameParticipant_AllForms()
    {
        Assert.Equal("sequenceDiagram\nparticipant A as Alicia\nA->>B: hi",
            Rename("sequenceDiagram\nparticipant A as Alice\nA->>B: hi", "A", "participant", "Alicia"));
        Assert.Equal("sequenceDiagram\nactor A as Alice\nA->>B: hi",
            Rename("sequenceDiagram\nactor A\nA->>B: hi", "A", "actor", "Alice"));
        Assert.Equal("sequenceDiagram\n    participant B as Bob\n    A->>B: hi",
            Rename("sequenceDiagram\n    A->>B: hi", "B", "participant", "Bob"));
    }

    [Fact]
    public void RenameState_AllForms()
    {
        Assert.Equal("stateDiagram-v2\nstate \"Fresh\" as S\nS --> T",
            Rename("stateDiagram-v2\nstate \"Old\" as S\nS --> T", "S", "state", "Fresh"));
        Assert.Equal("stateDiagram-v2\nS --> T\nS : Fresh",
            Rename("stateDiagram-v2\nS --> T\nS : Old", "S", "state", "Fresh"));
        Assert.Equal("stateDiagram-v2\n    T : Target\n    S --> T",
            Rename("stateDiagram-v2\n    S --> T", "T", "state", "Target"));
        Assert.Equal("stateDiagram-v2\nstate \"say #quot;x#quot;\" as S",
            Rename("stateDiagram-v2\nstate \"Old\" as S", "S", "state", "say \"x\""));
    }

    [Fact]
    public void RenameClass_LabelledAndUnlabelled()
    {
        Assert.Equal("classDiagram\nclass Duck[\"Toy Duck\"]\nAnimal <|-- Duck",
            Rename("classDiagram\nclass Duck[\"Rubber Duck\"]\nAnimal <|-- Duck", "Duck", "class", "Toy Duck"));
        Assert.Equal("classDiagram\n  class Animal[\"Beast\"]\n  Animal <|-- Duck",
            Rename("classDiagram\n  Animal <|-- Duck", "Animal", "class", "Beast"));
    }

    [Fact]
    public void RenameEntity_AliasOnly()
    {
        Assert.Equal("erDiagram\np[Human] ||--o{ ORDER : places", Rename("erDiagram\np[Person] ||--o{ ORDER : places", "p", "entity", "Human"));

        var text = "erDiagram\nCUSTOMER ||--o{ ORDER : places";
        var location = MermaidElementLocator.Locate(text, false, 0, "CUSTOMER", "entity")!;
        Assert.False(MermaidSourceEditService.TryRenameLabel(text, location, "Client", out var edit, out var error));
        Assert.Null(edit);
        Assert.NotNull(error);
    }

    #endregion

    #region Validation

    [Theory]
    [InlineData("", "Enter a label")]
    [InlineData("   ", "Enter a label")]
    [InlineData(null, "Enter a label")]
    [InlineData("a\nb", "Use <br/> for line breaks")]
    [InlineData("a\r\nb", "Use <br/> for line breaks")]
    public void TryRenameLabel_RejectsInvalidLabels(string? label, string expectedError)
    {
        var text = "graph TD\nA[Old]";
        var location = MermaidElementLocator.Locate(text, false, 0, "A", "node")!;
        Assert.False(MermaidSourceEditService.TryRenameLabel(text, location, label, out var edit, out var error));
        Assert.Null(edit);
        Assert.Equal(expectedError, error);
    }

    [Fact]
    public void TryRenameLabel_CapsLength()
    {
        var text = "graph TD\nA[Old]";
        var location = MermaidElementLocator.Locate(text, false, 0, "A", "node")!;
        Assert.True(MermaidSourceEditService.TryRenameLabel(text, location, new string('x', 500), out _, out _));
        Assert.False(MermaidSourceEditService.TryRenameLabel(text, location, new string('x', 501), out _, out var error));
        Assert.Contains("500", error);
    }

    [Fact]
    public void TryRenameLabel_StaleLocation_IsRefused()
    {
        var location = MermaidElementLocator.Locate("graph TD\nA[Old]", false, 0, "A", "node")!;
        Assert.False(MermaidSourceEditService.TryRenameLabel("graph TD", location, "New", out _, out var error));
        Assert.Equal("The source changed. Click the element again.", error);
    }

    [Fact]
    public void EscapeLabel_PlainQuotedAndDefaultCloser()
    {
        Assert.Equal("[Plain]", MermaidSourceEditService.EscapeLabel("Plain", "[", "]"));
        Assert.Equal("((\"a(b)\"))", MermaidSourceEditService.EscapeLabel("a(b)", "(("));
        Assert.Equal("[/\"x #quot;y#quot;\"/]", MermaidSourceEditService.EscapeLabel("x \"y\"", "[/"));
        Assert.Equal("[\"Plain\"]", MermaidSourceEditService.EscapeLabel("Plain", "[", "]", forceQuotes: true));
        Assert.True(MermaidSourceEditService.NeedsQuoting("trailing "));
        Assert.False(MermaidSourceEditService.NeedsQuoting("Plain words, fine"));
    }

    #endregion

    #region Links

    [Fact]
    public void SetLink_InsertsBeforeClosingFence_WithIndentation()
    {
        var text = "# T\n```mermaid\ngraph TD\n    A[Go] --> B\n```\nafter";
        Assert.True(MermaidSourceEditService.TrySetClickLink(text, Block(text, true), "A", "https://example.com", "Open it", out var edit, out var error), error);
        Assert.Equal("# T\n```mermaid\ngraph TD\n    A[Go] --> B\n    click A href \"https://example.com\" \"Open it\"\n```\nafter",
            MermaidSourceEditService.Apply(text, edit!));
    }

    [Fact]
    public void SetLink_MermaidFile_AppendsAfterLastDiagramLine()
    {
        var text = "graph TD\n  A --> B\n\n";
        Assert.True(MermaidSourceEditService.TrySetClickLink(text, Block(text), "B", "docs/page.md", null, out var edit, out _));
        Assert.Equal("graph TD\n  A --> B\n  click B href \"docs/page.md\"\n\n", MermaidSourceEditService.Apply(text, edit!));
    }

    [Fact]
    public void SetLink_ReplacesExistingClickLineInSameBlockOnly()
    {
        var text = "```mermaid\ngraph TD\nA --> B\n  click A href \"old\"\n```\n```mermaid\ngraph TD\nA --> C\nclick A href \"other\"\n```";
        Assert.True(MermaidSourceEditService.TrySetClickLink(text, Block(text, true), "A", "mailto:me@example.com", "Mail", out var edit, out _));
        var result = MermaidSourceEditService.Apply(text, edit!);
        Assert.Contains("  click A href \"mailto:me@example.com\" \"Mail\"", result);
        Assert.Contains("click A href \"other\"", result);
        Assert.DoesNotContain("\"old\"", result);
    }

    [Fact]
    public void SetLink_EscapesQuotesInUrlAndTooltip()
    {
        var text = "graph TD\nA";
        Assert.True(MermaidSourceEditService.TrySetClickLink(text, Block(text), "A", "page.md?q=\"x\"", "say \"hi\"", out var edit, out _));
        Assert.Equal("graph TD\nA\nclick A href \"page.md?q=%22x%22\" \"say #quot;hi#quot;\"", MermaidSourceEditService.Apply(text, edit!));
    }

    [Fact]
    public void SetLink_ClassDiagramSupported_OthersRejected()
    {
        var classText = "classDiagram\nclass Duck";
        Assert.True(MermaidSourceEditService.TrySetClickLink(classText, Block(classText), "Duck", "https://d.example", null, out _, out _));

        var sequence = "sequenceDiagram\nA->>B: hi";
        Assert.False(MermaidSourceEditService.TrySetClickLink(sequence, Block(sequence), "A", "https://x", null, out var edit, out var error));
        Assert.Null(edit);
        Assert.Equal("Links are supported on flowchart and class diagram nodes", error);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JavaScript:alert(1)")]
    [InlineData(" java\tscript:alert(1)")]
    [InlineData("data:text/html,<b>")]
    [InlineData("vbscript:msgbox")]
    [InlineData("file:///C:/secret.txt")]
    public void SetLink_DangerousSchemes_AreRejected(string url)
    {
        var text = "graph TD\nA";
        Assert.False(MermaidSourceEditService.TrySetClickLink(text, Block(text), "A", url, null, out var edit, out var error));
        Assert.Null(edit);
        Assert.NotNull(error);
    }

    [Fact]
    public void SetLink_TooltipWithNewline_IsRejected()
    {
        var text = "graph TD\nA";
        Assert.False(MermaidSourceEditService.TrySetClickLink(text, Block(text), "A", "https://x", "a\nb", out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void SetLink_EmptyUrl_RemovesLink()
    {
        var text = "graph TD\nA\nclick A href \"x\"";
        Assert.True(MermaidSourceEditService.TrySetClickLink(text, Block(text), "A", "  ", null, out var edit, out _));
        Assert.Equal("graph TD\nA", MermaidSourceEditService.Apply(text, edit!));
    }

    [Fact]
    public void RemoveLink_DeletesEveryClickLineForTheIdInTheBlock()
    {
        var text = "graph TD\nA --> B\nclick A href \"x\"\nclick B href \"y\"\nclick A callback\nB --> C";
        Assert.True(MermaidSourceEditService.TryRemoveClickLink(text, Block(text), "A", out var edit, out _));
        Assert.Equal("graph TD\nA --> B\nclick B href \"y\"\nB --> C", MermaidSourceEditService.Apply(text, edit!));
        Assert.Equal(3, edit!.StartLine);
        Assert.Equal(3, edit.RemoveLineCount);
    }

    [Fact]
    public void RemoveLink_DoesNotMatchIdPrefix_AndReportsMissingLink()
    {
        var text = "graph TD\nAB\nclick AB href \"x\"";
        Assert.False(MermaidSourceEditService.TryRemoveClickLink(text, Block(text), "A", out var edit, out var error));
        Assert.Null(edit);
        Assert.Equal("There is no link to remove", error);
    }

    [Theory]
    [InlineData("https://example.com/a?b=c#d", true)]
    [InlineData("http://example.com", true)]
    [InlineData("HTTPS://EXAMPLE.COM", true)]
    [InlineData("mailto:someone@example.com", true)]
    [InlineData("docs/page.md", true)]
    [InlineData("../other.md#section", true)]
    [InlineData("page.html?time=10:30", true)]
    [InlineData("#anchor", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("  JAVASCRIPT:alert(1)", false)]
    [InlineData("java\nscript:alert(1)", false)]
    [InlineData("java\u0000script:alert(1)", false)]
    [InlineData("javascript&colon;alert(1)", false)]
    [InlineData("&#106;avascript:alert(1)", false)]
    [InlineData("data:image/png;base64,AAAA", false)]
    [InlineData("vbscript:x", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("ftp://example.com", false)]
    [InlineData("C:/Windows/notepad.exe", false)]
    [InlineData("//evil.example.com/x", false)]
    [InlineData("\\\\server\\share", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsAllowedLinkTarget_AllowList(string? url, bool expected)
    {
        Assert.Equal(expected, MermaidSourceEditService.IsAllowedLinkTarget(url));
    }

    #endregion

    #region Applying

    [Fact]
    public void Apply_ExpectedLinesMismatch_IsRefused()
    {
        var text = "graph TD\nA[Old]";
        var location = MermaidElementLocator.Locate(text, false, 0, "A", "node")!;
        Assert.True(MermaidSourceEditService.TryRenameLabel(text, location, "New", out var edit, out _));

        var typedMeanwhile = "graph TD\nA[Old typed]";
        Assert.False(MermaidSourceEditService.MatchesExpected(typedMeanwhile, edit!));
        Assert.False(MermaidSourceEditService.TryApply(typedMeanwhile, edit!, out var unchanged));
        Assert.Equal(typedMeanwhile, unchanged);
        Assert.Throws<InvalidOperationException>(() => MermaidSourceEditService.Apply(typedMeanwhile, edit!));
        Assert.False(MermaidSourceEditService.TryApply("graph TD", edit!, out _)); // lines gone
        Assert.True(MermaidSourceEditService.MatchesExpected(text, edit!));
    }

    [Fact]
    public void Apply_PreservesCrLf()
    {
        var text = "graph TD\r\nA[Old]\r\n";
        var location = MermaidElementLocator.Locate(text, false, 0, "A", "node")!;
        Assert.True(MermaidSourceEditService.TryRenameLabel(text, location, "New", out var edit, out _));
        Assert.Equal("graph TD\r\nA[New]\r\n", MermaidSourceEditService.Apply(text, edit!));
    }

    [Fact]
    public void GetReplacement_MatchesApplyForReplaceInsertAndRemove()
    {
        var cases = new List<(string Text, SourceEdit Edit)>();

        var renameText = "graph TD\nA[Old] --> B";
        Assert.True(MermaidSourceEditService.TryRenameLabel(renameText, MermaidElementLocator.Locate(renameText, false, 0, "A", "node")!, "New", out var rename, out _));
        cases.Add((renameText, rename!));

        var insertText = "graph TD\n  A --> B";
        Assert.True(MermaidSourceEditService.TryRenameLabel(insertText, MermaidElementLocator.Locate(insertText, false, 0, "B", "node")!, "Bee", out var insert, out _));
        cases.Add((insertText, insert!));

        var removeText = "graph TD\nA\nclick A href \"x\"\nB";
        Assert.True(MermaidSourceEditService.TryRemoveClickLink(removeText, Block(removeText), "A", out var remove, out _));
        cases.Add((removeText, remove!));

        var removeLastText = "graph TD\nA\nclick A href \"x\"";
        Assert.True(MermaidSourceEditService.TryRemoveClickLink(removeLastText, Block(removeLastText), "A", out var removeLast, out _));
        cases.Add((removeLastText, removeLast!));

        foreach (var (text, edit) in cases)
        {
            var (start, length, replacement) = edit.GetReplacement(text.Split('\n'));
            var viaSelection = text.Substring(0, start) + replacement + text.Substring(start + length);
            Assert.Equal(MermaidSourceEditService.Apply(text, edit), viaSelection);
        }
    }

    [Fact]
    public void Edits_AlwaysReplaceAtLeastOneLine()
    {
        var text = "```mermaid\ngraph TD\nA --> B\n```";
        Assert.True(MermaidSourceEditService.TrySetClickLink(text, Block(text, true), "A", "https://x", null, out var link, out _));
        Assert.True(link!.RemoveLineCount >= 1);
        Assert.Equal(link.RemoveLineCount, link.ExpectedOldLines.Count);
        Assert.Equal(new[] { "```" }, link.ExpectedOldLines);
    }

    #endregion
}
