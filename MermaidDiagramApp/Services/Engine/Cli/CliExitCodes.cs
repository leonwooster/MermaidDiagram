namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// mermaid-diagram-cli exit codes (spec §6.1, C23; test-pinned). Distinct from the GUI exe's
    /// <c>--export</c> (0 ok / 1 failures / 2 usage) and <c>--diff-pr</c> (0 clean / 1 error / 2 drift).
    /// </summary>
    public static class CliExitCodes
    {
        /// <summary>No findings at or above <c>--fail-on</c>; diff without <c>--fail-on-change</c>.</summary>
        public const int Ok = 0;

        /// <summary>Lint/validation/link findings, health below <c>--min-score</c>, changes with <c>--fail-on-change</c>, failed export items.</summary>
        public const int Findings = 1;

        /// <summary>Usage error, unreadable input, invalid config, missing renderer, I/O failure, cancellation, unexpected exception.</summary>
        public const int UsageOrIo = 2;
    }
}
