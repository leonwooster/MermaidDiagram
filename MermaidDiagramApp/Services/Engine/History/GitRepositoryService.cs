using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 read-only git access for Diagram History and the CLI (C4). Every command goes through
    /// <see cref="IGitCommandRunner"/> (ArgumentList, no shell). Refs are validated with
    /// <see cref="GitRefValidator"/> and paths with <see cref="GitDiagramHistoryService.IsSafeRelativePath"/>
    /// before git runs; paths always follow <c>--</c> with <c>--literal-pathspecs</c>. Only
    /// <c>rev-parse</c>, <c>symbolic-ref</c>, <c>for-each-ref</c>, <c>log</c>, <c>show</c> and <c>merge-base</c>
    /// are used, so git never touches the network. A timed-out or failed command reads as null / empty.
    /// </summary>
    public sealed class GitRepositoryService
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
        public const int MaxRefs = 500;
        public const int MaxCommitsLimit = GitDiagramHistoryService.MaxCommitsLimit;
        public const int MaxFileBytes = GitDiagramHistoryService.MaxFileBytes;

        /// <summary><c>%x1e%H%x1f%h%x1f%an%x1f%aI%x1f%s%x1f%P</c>: the v1.6 log format plus parents.</summary>
        internal const string LogFormat = "--format=%x1e%H%x1f%h%x1f%an%x1f%aI%x1f%s%x1f%P";
        internal const string RefFormat = "--format=%(refname)%1f%(objectname)%1f%(HEAD)";

        private const char RecordSeparator = '\u001e';
        private const char FieldSeparator = '\u001f';

        private readonly IGitCommandRunner _runner;
        private readonly TimeSpan _timeout;

        public GitRepositoryService(IGitCommandRunner runner, TimeSpan? timeout = null)
        {
            _runner = runner ?? throw new ArgumentNullException(nameof(runner));
            _timeout = timeout is { } t && t > TimeSpan.Zero ? t : DefaultTimeout;
        }

        #region Commands

        /// <summary>The repository root (<c>rev-parse --show-toplevel</c>) for a folder or file; null outside a repository or without git.</summary>
        public async Task<string?> GetRepositoryRootAsync(string folderOrFile, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(folderOrFile)) return null;
            var full = GitWorkspaceStatusService.TryNormalizePath(folderOrFile);
            if (full == null) return null;
            var folder = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;

            var result = await RunAsync(folder, ct, "rev-parse", "--show-toplevel").ConfigureAwait(false);
            if (result is not { ExitCode: 0 } ok) return null;
            var line = FirstLine(ok.Output);
            return line.Length == 0 ? null : GitWorkspaceStatusService.TryNormalizePath(line);
        }

        /// <summary>HEAD: the current branch (Kind Branch) or "HEAD" when detached; null for an empty repository or without git.</summary>
        public async Task<GitRefInfo?> GetHeadAsync(string root, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            var hash = await RunAsync(root, ct, "rev-parse", "--verify", "--quiet", "HEAD").ConfigureAwait(false);
            if (hash is not { ExitCode: 0 } h) return null;
            var id = FirstLine(h.Output);
            if (!GitRefValidator.IsResolvedHash(id)) return null;

            var branch = await RunAsync(root, ct, "symbolic-ref", "-q", "--short", "HEAD").ConfigureAwait(false);
            var name = branch is { ExitCode: 0 } b ? FirstLine(b.Output) : string.Empty;
            if (name.Length == 0 || !GitRefValidator.IsSafeRefName(name)) name = "HEAD";
            return new GitRefInfo(name, GitRefKind.Branch, id, true);
        }

        /// <summary>Branches, remote branches and tags (<c>for-each-ref</c>), at most <paramref name="max"/> (≤ <see cref="MaxRefs"/>).</summary>
        public async Task<IReadOnlyList<GitRefInfo>> ListRefsAsync(string root, int max, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(root)) return Array.Empty<GitRefInfo>();
            var count = System.Math.Clamp(max, 1, MaxRefs);
            var result = await RunAsync(root, ct, "for-each-ref", RefFormat, "--count=" + count.ToString(CultureInfo.InvariantCulture),
                "refs/heads", "refs/remotes", "refs/tags").ConfigureAwait(false);
            if (result is not { ExitCode: 0 } ok) return Array.Empty<GitRefInfo>();
            return ParseRefs(ok.Output).Take(count).ToList();
        }

        /// <summary>
        /// A page of history, newest first. With a path: <c>--follow</c> (when <see cref="GitLogQuery.Follow"/>) and
        /// <see cref="GitCommitSummary.PathAtCommit"/> filled. Empty for invalid refs/paths (git isn't run) or failures.
        /// </summary>
        public async Task<IReadOnlyList<GitCommitSummary>> GetLogAsync(string root, GitLogQuery q, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(root) || q == null) return Array.Empty<GitCommitSummary>();
            var args = BuildLogArguments(q);
            if (args == null) return Array.Empty<GitCommitSummary>();
            var result = await RunAsync(root, ct, args).ConfigureAwait(false);
            if (result is not { ExitCode: 0 } ok) return Array.Empty<GitCommitSummary>();
            return ParseLog(ok.Output, NormalizeRelative(q.RelativePath));
        }

        /// <summary>The exact <c>git log</c> argument list for a query; null when the ref or path fails validation.</summary>
        public static string[]? BuildLogArguments(GitLogQuery q)
        {
            if (q == null) return null;
            if (q.Ref != null && !IsSafeRevision(q.Ref)) return null;
            var path = NormalizeRelative(q.RelativePath);
            if (path != null && !GitDiagramHistoryService.IsSafeRelativePath(path)) return null;

            var args = new List<string> { "--literal-pathspecs", "-c", "core.quotePath=false", "log" };
            if (path != null && q.Follow) args.Add("--follow");
            args.Add("--max-count=" + System.Math.Clamp(q.MaxCount, 1, MaxCommitsLimit).ToString(CultureInfo.InvariantCulture));
            if (q.Skip > 0) args.Add("--skip=" + q.Skip.ToString(CultureInfo.InvariantCulture));
            args.Add(LogFormat);
            if (path != null) args.Add("--name-only");
            if (q.Ref != null) args.Add(q.Ref);
            args.Add("--");
            if (path != null) args.Add(path);
            return args.ToArray();
        }

        /// <summary>
        /// <c>show --no-textconv &lt;ref&gt;:&lt;path&gt;</c>; null when validation fails (git isn't run), the path
        /// doesn't exist at that ref, git fails, or the content exceeds <see cref="MaxFileBytes"/>.
        /// </summary>
        public async Task<string?> GetFileAtRefAsync(string root, string refOrHash, string relativePath, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(root) || !IsSafeRevision(refOrHash)) return null;
            var path = NormalizeRelative(relativePath);
            if (path == null || !GitDiagramHistoryService.IsSafeRelativePath(path)) return null;

            // The object spec starts with a validated ref (never '-'), so git can't read it as an option
            var result = await RunAsync(root, ct, "show", "--no-textconv", refOrHash + ":" + path).ConfigureAwait(false);
            if (result is not { ExitCode: 0 } ok) return null;
            var text = ok.Output;
            if (text.Length > MaxFileBytes || Encoding.UTF8.GetByteCount(text) > MaxFileBytes) return null;
            return text;
        }

        /// <summary><c>merge-base a b</c>; null when either ref is invalid or there is no common ancestor.</summary>
        public async Task<string?> GetMergeBaseAsync(string root, string a, string b, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(root) || !IsSafeRevision(a) || !IsSafeRevision(b)) return null;
            var result = await RunAsync(root, ct, "merge-base", a, b).ConfigureAwait(false);
            if (result is not { ExitCode: 0 } ok) return null;
            var hash = FirstLine(ok.Output);
            return GitRefValidator.IsResolvedHash(hash) ? hash : null;
        }

        private async Task<(int ExitCode, string Output)?> RunAsync(string cwd, CancellationToken ct, params string[] args)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_timeout);
            try
            {
                return await _runner.RunAsync(cwd, cts.Token, args).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null; // timeout
            }
        }

        #endregion

        #region Pure helpers

        /// <summary>A ref name (<see cref="GitRefValidator.IsSafeRefName"/>), a full hash or an abbreviated lowercase hash.</summary>
        public static bool IsSafeRevision(string? value) =>
            !string.IsNullOrEmpty(value) && value[0] != '-'
            && (GitRefValidator.IsSafeRefName(value) || GitRefValidator.IsResolvedHash(value) || GitDiagramHistoryService.IsValidCommitHash(value));

        private static string? NormalizeRelative(string? path) =>
            string.IsNullOrWhiteSpace(path) ? null : path.Replace('\\', '/');

        private static string FirstLine(string? output)
        {
            if (string.IsNullOrEmpty(output)) return string.Empty;
            var text = output.Replace("\r\n", "\n");
            var newline = text.IndexOf('\n');
            return (newline < 0 ? text : text.Substring(0, newline)).Trim();
        }

        /// <summary>
        /// Parses <c>git log</c> output in <see cref="LogFormat"/> (optionally with <c>--name-only</c>). Records with a bad hash or
        /// date are skipped. With <paramref name="fallbackPath"/> the first name line is the path at that commit (a
        /// record without one keeps the newer record's path); without it <see cref="GitCommitSummary.PathAtCommit"/> is null.
        /// </summary>
        public static IReadOnlyList<GitCommitSummary> ParseLog(string output, string? fallbackPath)
        {
            var commits = new List<GitCommitSummary>();
            if (string.IsNullOrEmpty(output)) return commits;

            var currentPath = fallbackPath;
            foreach (var record in output.Split(RecordSeparator))
            {
                if (string.IsNullOrWhiteSpace(record)) continue;
                var normalized = record.Replace("\r\n", "\n");
                var newline = normalized.IndexOf('\n');
                var header = newline < 0 ? normalized : normalized.Substring(0, newline);
                var fields = header.Split(FieldSeparator);
                if (fields.Length < 6) continue;

                var hash = fields[0].Trim();
                if (!GitRefValidator.IsResolvedHash(hash)) continue;
                var shortHash = fields[1].Trim();
                if (!GitDiagramHistoryService.IsValidCommitHash(shortHash) || shortHash == "HEAD") shortHash = hash.Substring(0, 7);
                if (!DateTimeOffset.TryParse(fields[3].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;

                // %s is one line; %P is last. Join the middle defensively in case the subject carried a separator.
                var subject = string.Join(" ", fields, 4, fields.Length - 5).Trim();
                var parents = fields[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(GitRefValidator.IsResolvedHash).ToList();

                if (fallbackPath != null && newline >= 0)
                {
                    foreach (var rawLine in normalized.Substring(newline + 1).Split('\n'))
                    {
                        var line = rawLine.TrimEnd('\r');
                        if (line.Length == 0) continue;
                        currentPath = UnquotePath(line);
                        break;
                    }
                }

                commits.Add(new GitCommitSummary(hash, shortHash, fields[2].Trim(), date, subject, parents,
                    fallbackPath == null ? null : currentPath));
            }

            return commits;
        }

        /// <summary>
        /// Parses <c>for-each-ref</c> output in <see cref="RefFormat"/> (<c>refname \x1f objectname \x1f HEAD-marker</c>).
        /// Unsafe names and non-hash object ids are skipped; duplicates keep the first line.
        /// </summary>
        public static IReadOnlyList<GitRefInfo> ParseRefs(string output)
        {
            var refs = new List<GitRefInfo>();
            if (string.IsNullOrEmpty(output)) return refs;
            var seen = new HashSet<(string, GitRefKind)>();
            foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
            {
                if (raw.Length == 0) continue;
                var fields = raw.Split(FieldSeparator);
                if (fields.Length < 2) continue;
                var full = fields[0].Trim();
                var hash = fields[1].Trim();
                var isHead = fields.Length > 2 && fields[2].Trim() == "*";

                GitRefKind kind;
                string name;
                if (full.StartsWith("refs/heads/", StringComparison.Ordinal)) { kind = GitRefKind.Branch; name = full.Substring(11); }
                else if (full.StartsWith("refs/remotes/", StringComparison.Ordinal)) { kind = GitRefKind.RemoteBranch; name = full.Substring(13); }
                else if (full.StartsWith("refs/tags/", StringComparison.Ordinal)) { kind = GitRefKind.Tag; name = full.Substring(10); }
                else continue;

                if (!GitRefValidator.IsSafeRefName(name) || !GitRefValidator.IsResolvedHash(hash)) continue;
                if (!seen.Add((name, kind))) continue;
                refs.Add(new GitRefInfo(name, kind, hash, isHead));
            }

            return refs;
        }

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
    }
}
