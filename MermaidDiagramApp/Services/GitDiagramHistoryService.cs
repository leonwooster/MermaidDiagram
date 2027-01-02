using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>Where a working-tree file sits in its repository.</summary>
    public sealed record GitFileLocation(string RepositoryRoot, string RelativePath /* forward slashes */, bool IsTracked);

    /// <summary>One commit that touched a file; <see cref="PathAtCommit"/> follows renames.</summary>
    public sealed record GitCommitInfo(string Hash, string ShortHash, string Author, DateTimeOffset Date, string Subject, string PathAtCommit);

    /// <summary>
    /// Read-only Git history of one diagram file (Diagram History, Ctrl+Shift+G): the commits that
    /// touched it (following renames) and its content at a commit. Every git call goes through
    /// <see cref="GitWorkspaceStatusService.RunGitAsync"/> (ArgumentList, no shell, no prompts,
    /// timeout). Arguments are validated so a value can never be read as a git option: commit ids
    /// must be hex (or <c>HEAD</c>) and repository paths always follow <c>--</c> or a validated
    /// <c>hash:</c> prefix. Expected failures (no git, not a repository, untracked file, timeout)
    /// return null / an empty list; only cancellation throws.
    /// </summary>
    public sealed class GitDiagramHistoryService
    {
        public const int DefaultMaxCommits = 50;
        public const int MaxCommitsLimit = 500;
        public const int MaxFileBytes = 5 * 1024 * 1024;
        public const int MaxRelativePathLength = 4096;

        /// <summary><c>git log --follow</c> walks the whole history, so it gets more time than <c>git status</c>.</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

        internal const char RecordSeparator = '\u001e';
        internal const char FieldSeparator = '\u001f';
        internal const string LogFormat = "--format=%x1e%H%x1f%h%x1f%an%x1f%aI%x1f%s";

        private static readonly Regex CommitHashPattern = new(@"^[0-9a-f]{7,40}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly Func<string, CancellationToken, string[], Task<(int ExitCode, string Output)?>> _run;

        public GitDiagramHistoryService(string gitExecutable = "git", TimeSpan? timeout = null)
        {
            var git = new GitWorkspaceStatusService(gitExecutable, timeout is { } t && t > TimeSpan.Zero ? t : DefaultTimeout);
            _run = (cwd, ct, args) => git.RunGitAsync(cwd, ct, args);
        }

        /// <summary>
        /// v2.1 (C4): runs git through <paramref name="runner"/> so tests can fake it. Each command gets
        /// <paramref name="timeout"/> (default <see cref="DefaultTimeout"/>); a timed-out command reads as "git failed".
        /// </summary>
        public GitDiagramHistoryService(IGitCommandRunner runner, TimeSpan? timeout = null)
        {
            if (runner == null) throw new ArgumentNullException(nameof(runner));
            var limit = timeout is { } t && t > TimeSpan.Zero ? t : DefaultTimeout;
            _run = async (cwd, ct, args) =>
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(limit);
                try
                {
                    return await runner.RunAsync(cwd, cts.Token, args).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return null;
                }
            };
        }

        #region Validation and parsing (pure)

        /// <summary>A full or abbreviated lowercase hex commit id as git prints it (7–40 chars), or exactly <c>HEAD</c>.</summary>
        public static bool IsValidCommitHash(string? hash) =>
            hash != null && (hash == "HEAD" || CommitHashPattern.IsMatch(hash));

        /// <summary>
        /// A repository-relative path that is safe to hand to git: non-empty, not rooted, no NUL,
        /// no leading <c>-</c> (option) or <c>:</c> (pathspec magic), no <c>..</c> segment, at most
        /// <see cref="MaxRelativePathLength"/> characters.
        /// </summary>
        public static bool IsSafeRelativePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > MaxRelativePathLength) return false;
            if (path.IndexOf('\0') >= 0) return false;
            if (path[0] is '-' or ':' or '/' or '\\') return false;
            if (Path.IsPathRooted(path)) return false;
            // "C:x" (drive-relative) is rooted on Windows only; reject it everywhere
            if (path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0])) return false;

            foreach (var segment in path.Split('/', '\\'))
            {
                if (segment == "..") return false;
            }
            return true;
        }

        /// <summary>
        /// Parses <c>git log --name-only</c> output in <see cref="LogFormat"/>: records start with
        /// \x1e, fields are split on \x1f, and the first non-empty line after the fields is the
        /// path at that commit. A record without a path (a merge) keeps the path of the newer
        /// record, starting from <paramref name="fallbackPath"/>. Records with a bad hash or date
        /// are skipped. Newest first, as git prints them.
        /// </summary>
        public static IReadOnlyList<GitCommitInfo> ParseLogOutput(string? output, string fallbackPath)
        {
            var commits = new List<GitCommitInfo>();
            if (string.IsNullOrEmpty(output)) return commits;

            var currentPath = fallbackPath ?? string.Empty;
            foreach (var record in output.Split(RecordSeparator))
            {
                if (string.IsNullOrWhiteSpace(record)) continue;

                var normalized = record.Replace("\r\n", "\n");
                var newline = normalized.IndexOf('\n');
                var header = newline < 0 ? normalized : normalized.Substring(0, newline);
                var fields = header.Split(FieldSeparator);
                if (fields.Length < 5) continue;

                var hash = fields[0].Trim();
                if (hash.Length != 40 || !IsValidCommitHash(hash)) continue;
                var shortHash = fields[1].Trim();
                if (!IsValidCommitHash(shortHash) || shortHash == "HEAD") shortHash = hash.Substring(0, 7);

                if (!DateTimeOffset.TryParse(fields[3].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;

                // %s is one line; join defensively in case it carried a separator
                var subject = string.Join(" ", fields, 4, fields.Length - 4).Trim();

                if (newline >= 0)
                {
                    foreach (var rawLine in normalized.Substring(newline + 1).Split('\n'))
                    {
                        var line = rawLine.TrimEnd('\r');
                        if (line.Length == 0) continue;
                        currentPath = UnquotePath(line);
                        break;
                    }
                }

                commits.Add(new GitCommitInfo(hash, shortHash, fields[2].Trim(), date, subject, currentPath));
            }
            return commits;
        }

        /// <summary>Clamps a requested history length to 1..<see cref="MaxCommitsLimit"/>.</summary>
        public static int ClampMaxCount(int maxCount) => System.Math.Clamp(maxCount, 1, MaxCommitsLimit);

        /// <summary>core.quotePath=false still C-quotes paths with control characters, quotes or backslashes.</summary>
        private static string UnquotePath(string line)
        {
            if (line.Length >= 2 && line[0] == '"'
                && GitWorkspaceStatusService.TryReadQuoted(line, 0, out var unquoted, out var end) && end == line.Length)
            {
                return unquoted;
            }
            return line;
        }

        #endregion

        #region Running git (read-only)

        /// <summary>
        /// Repository root, repository-relative path and tracked state of <paramref name="filePath"/>;
        /// null when the file's folder doesn't exist, isn't in a repository, or git is unavailable.
        /// </summary>
        public async Task<GitFileLocation?> LocateAsync(string filePath, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return null;
            var fullPath = GitWorkspaceStatusService.TryNormalizePath(filePath);
            var directory = fullPath == null ? null : Path.GetDirectoryName(fullPath);
            if (fullPath == null || string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return null;

            var topLevel = await _run(directory, ct, new[] { "rev-parse", "--show-toplevel" }).ConfigureAwait(false);
            if (topLevel is not { ExitCode: 0 }) return null;

            var root = GitWorkspaceStatusService.TryNormalizePath(topLevel.Value.Output.Trim());
            if (root == null || !Directory.Exists(root)) return null;

            var relativePath = GitWorkspaceStatusService.GetRelativePath(fullPath, root);
            if (relativePath == null) return null;
            if (!IsSafeRelativePath(relativePath)) return new GitFileLocation(root, relativePath, false);

            var tracked = await _run(root, ct, new[] { "ls-files", "--error-unmatch", "--", relativePath }).ConfigureAwait(false);
            return new GitFileLocation(root, relativePath, tracked is { ExitCode: 0 });
        }

        /// <summary>
        /// Commits that touched <paramref name="filePath"/>, newest first, following renames
        /// (<c>--follow</c>). Empty when the file isn't tracked or git is unavailable.
        /// <paramref name="maxCount"/> is clamped to 1..500.
        /// </summary>
        public async Task<IReadOnlyList<GitCommitInfo>> GetFileHistoryAsync(
            string filePath, int maxCount = DefaultMaxCommits, CancellationToken ct = default)
        {
            var location = await LocateAsync(filePath, ct).ConfigureAwait(false);
            if (location is not { IsTracked: true } || !IsSafeRelativePath(location.RelativePath)) return Array.Empty<GitCommitInfo>();

            var count = ClampMaxCount(maxCount).ToString(CultureInfo.InvariantCulture);
            var log = await _run(location.RepositoryRoot, ct, new[]
            {
                "-c", "core.quotePath=false", "log", "--follow", "--max-count=" + count, LogFormat, "--name-only",
                "--", location.RelativePath
            }).ConfigureAwait(false);
            if (log is not { ExitCode: 0 }) return Array.Empty<GitCommitInfo>();

            return ParseLogOutput(log.Value.Output, location.RelativePath);
        }

        /// <summary>
        /// Content of <paramref name="relativePathAtCommit"/> at <paramref name="commitHash"/>, or
        /// null when the hash or path fails validation (git isn't run), the path doesn't exist at
        /// that commit, git fails, or the content exceeds <see cref="MaxFileBytes"/>.
        /// </summary>
        public async Task<string?> GetFileAtCommitAsync(
            string repositoryRoot, string commitHash, string relativePathAtCommit, CancellationToken ct = default)
        {
            if (!IsValidCommitHash(commitHash) || !IsSafeRelativePath(relativePathAtCommit)) return null;
            if (string.IsNullOrWhiteSpace(repositoryRoot)) return null;
            var root = GitWorkspaceStatusService.TryNormalizePath(repositoryRoot);
            if (root == null || !Directory.Exists(root)) return null;

            // The argument starts with a validated hex id (or HEAD), so git can't read it as an option
            var path = relativePathAtCommit.Replace('\\', '/');
            var result = await _run(root, ct, new[] { "show", "--no-textconv", commitHash + ":" + path }).ConfigureAwait(false);
            if (result is not { ExitCode: 0 }) return null;

            var text = result.Value.Output;
            if (text.Length > MaxFileBytes || Encoding.UTF8.GetByteCount(text) > MaxFileBytes) return null;
            return text;
        }

        #endregion
    }
}
