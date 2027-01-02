using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

public class LintHealthScorerTests
{
    private static int _n;

    private static LintIssue Issue(LintCategory cat, LintSeverity sev, string rule = "ARCH002") =>
        new(rule, "x", cat, sev, "m", "a.md", 1, 1, 1, Array.Empty<LintElementRef>(), Array.Empty<string>(), "fp" + Interlocked.Increment(ref _n));

    [Fact]
    public void NoIssues_IsA100()
    {
        var h = LintHealthScorer.Score(Array.Empty<LintIssue>(), LintEffectiveConfig.Default, 0);
        Assert.Equal(100, h.Score);
        Assert.Equal('A', h.Grade);
        Assert.Equal(new[] { 40, 30, 30 }, h.Categories.Select(c => c.Weight));
        Assert.Equal(new[] { 40, 30, 30 }, h.Categories.Select(c => c.Score));
    }

    [Fact]
    public void PerIssuePoints_Error10_Warn4_Info1()
    {
        var issues = new[] { Issue(LintCategory.Structure, LintSeverity.Error), Issue(LintCategory.Complexity, LintSeverity.Warn), Issue(LintCategory.Readability, LintSeverity.Info) };
        var h = LintHealthScorer.Score(issues, LintEffectiveConfig.Default, 5);
        Assert.Equal(85, h.Score);
        Assert.Equal(30, h.Categories[0].Score);
        Assert.Equal(26, h.Categories[1].Score);
        Assert.Equal(29, h.Categories[2].Score);
    }

    [Fact]
    public void CategoryDeduction_IsCappedAtItsWeight()
    {
        var issues = Enumerable.Range(0, 10).Select(_ => Issue(LintCategory.Complexity, LintSeverity.Error)).ToList();
        var h = LintHealthScorer.Score(issues, LintEffectiveConfig.Default, 5);
        Assert.Equal(70, h.Score);
        Assert.Equal(30, h.Categories[1].Deduction);
        Assert.Equal(0, h.Categories[1].Score);
    }

    [Fact]
    public void InfoIssues_DeductAtMostFivePerCategory()
    {
        var issues = Enumerable.Range(0, 40).Select(_ => Issue(LintCategory.Readability, LintSeverity.Info)).ToList();
        Assert.Equal(95, LintHealthScorer.Score(issues, LintEffectiveConfig.Default, 5).Score);
    }

    [Fact]
    public void OffAndLint000_NeverDeduct()
    {
        var issues = new[] { Issue(LintCategory.Structure, LintSeverity.Off), Issue(LintCategory.Readability, LintSeverity.Info, "LINT000") };
        Assert.Equal(100, LintHealthScorer.Score(issues, LintEffectiveConfig.Default, 1).Score);
    }

    [Theory]
    [InlineData(2, 1.0)]
    [InlineData(6, 2.0)]
    [InlineData(10, 3.0)]
    [InlineData(50, 3.0)]
    [InlineData(1, 1.0)]
    public void CycleFactor(int members, double expected) => Assert.Equal(expected, LintHealthScorer.CycleFactor(members));

    [Fact]
    public void CycleIssues_DeductMoreForBiggerCycles()
    {
        var issue = Issue(LintCategory.Structure, LintSeverity.Warn, "ARCH001");
        var small = LintHealthScorer.Score(new[] { issue }, LintEffectiveConfig.Default, 3, new Dictionary<string, int> { [issue.Fingerprint] = 2 });
        var big = LintHealthScorer.Score(new[] { issue }, LintEffectiveConfig.Default, 3, new Dictionary<string, int> { [issue.Fingerprint] = 6 });
        Assert.Equal(96, small.Score);
        Assert.Equal(92, big.Score);
    }

    [Theory]
    [InlineData(100, 'A')]
    [InlineData(90, 'A')]
    [InlineData(89, 'B')]
    [InlineData(80, 'B')]
    [InlineData(79, 'C')]
    [InlineData(70, 'C')]
    [InlineData(69, 'D')]
    [InlineData(60, 'D')]
    [InlineData(59, 'F')]
    [InlineData(0, 'F')]
    public void GradeBoundaries(int score, char grade) => Assert.Equal(grade, LintHealthScorer.Grade(score));

    [Fact]
    public void Rounding_IsAwayFromZero_89Point5Becomes90()
    {
        // warn cycle of 3 (4 × 1.25 = 5) + warn (4) + info cycle of 4 (1 × 1.5) = 10.5 → 89.5 → 90
        var cycle = Issue(LintCategory.Structure, LintSeverity.Warn, "ARCH001");
        var infoCycle = Issue(LintCategory.Complexity, LintSeverity.Info, "ARCH001");
        var h = LintHealthScorer.Score(new[] { cycle, Issue(LintCategory.Structure, LintSeverity.Warn), infoCycle }, LintEffectiveConfig.Default, 4,
            new Dictionary<string, int> { [cycle.Fingerprint] = 3, [infoCycle.Fingerprint] = 4 });
        Assert.Equal(90, h.Score);
        Assert.Equal('A', h.Grade);

        // 11.5 → 88.5 → 89
        var h2 = LintHealthScorer.Score(new[] { Issue(LintCategory.Structure, LintSeverity.Error), infoCycle }, LintEffectiveConfig.Default, 4,
            new Dictionary<string, int> { [infoCycle.Fingerprint] = 4 });
        Assert.Equal(89, h2.Score);
        Assert.Equal('B', h2.Grade);
    }

    [Fact]
    public void Weights_AreNormalizedToOneHundred()
    {
        var cfg = LintEffectiveConfig.Default with { WeightStructure = 1, WeightComplexity = 1, WeightReadability = 2 };
        var h = LintHealthScorer.Score(Array.Empty<LintIssue>(), cfg, 0);
        Assert.Equal(new[] { 25, 25, 50 }, h.Categories.Select(c => c.Weight));
    }

    [Fact]
    public void Combine_IsNodeWeighted_AndEmptyDiagramsWeighOne()
    {
        var a = new LintHealth(100, 'A', LintHealthScorer.Score(Array.Empty<LintIssue>(), LintEffectiveConfig.Default, 0).Categories, 10);
        var b = new LintHealth(40, 'F', a.Categories, 2);
        var combined = LintHealthScorer.Combine(new[] { (a, 9), (b, 0) })!;
        Assert.Equal(94, combined.Score); // (100·9 + 40·1) / 10
        Assert.Null(LintHealthScorer.Combine(Array.Empty<(LintHealth, int)>()));
        Assert.Equal(70, LintHealthScorer.WorkspaceScore(new LintHealth?[] { a, b, null }));
    }
}
