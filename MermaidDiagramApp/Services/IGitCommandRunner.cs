using System;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Runs one git command and captures its stdout. Implementations must never use a shell:
    /// each element of <paramref name="arguments"/> is passed as a separate process argument.
    /// Null means git could not be started, timed out or failed to answer. Cancellation of
    /// <paramref name="ct"/> throws <see cref="OperationCanceledException"/>.
    /// </summary>
    public interface IGitCommandRunner
    {
        Task<(int ExitCode, string Output)?> RunAsync(string workingDirectory, CancellationToken ct, params string[] arguments);
    }

    /// <summary>
    /// The real runner: wraps <see cref="GitWorkspaceStatusService.RunGitAsync"/> (ArgumentList only,
    /// no shell, no window, terminal prompts off, <c>LC_ALL=C</c>, optional locks off) with a
    /// 30-second timeout per command.
    /// </summary>
    public sealed class ProcessGitCommandRunner : IGitCommandRunner
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        private readonly GitWorkspaceStatusService _git;

        public ProcessGitCommandRunner(string gitExecutable = "git", TimeSpan? timeout = null)
        {
            _git = new GitWorkspaceStatusService(
                string.IsNullOrWhiteSpace(gitExecutable) ? "git" : gitExecutable,
                timeout is { } t && t > TimeSpan.Zero ? t : DefaultTimeout);
        }

        public Task<(int ExitCode, string Output)?> RunAsync(string workingDirectory, CancellationToken ct, params string[] arguments)
        {
            if (string.IsNullOrWhiteSpace(workingDirectory) || arguments == null || arguments.Length == 0)
            {
                return Task.FromResult<(int ExitCode, string Output)?>(null);
            }
            return _git.RunGitAsync(workingDirectory, ct, arguments);
        }
    }
}
