using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>Git state of one working-tree file, as shown in the Files sidebar.</summary>
    public enum GitFileStatus
    {
        Unmodified,
        Modified,
        Untracked,
        Staged,
        StagedAndModified,
        Deleted,
        Renamed,
        Conflicted
    }

    /// <summary>
    /// Changed files of the repository containing a workspace folder. <see cref="Files"/> is keyed
    /// by normalized full path (case-insensitive); files not listed are unmodified (or ignored).
    /// </summary>
    public sealed record GitWorkspaceStatus(string? RepositoryRoot, IReadOnlyDictionary<string, GitFileStatus> Files)
    {
        public static GitWorkspaceStatus Empty { get; } =
            new(null, new Dictionary<string, GitFileStatus>(StringComparer.OrdinalIgnoreCase));

        /// <summary>False when the folder isn't in a Git repository (or git is unavailable).</summary>
        public bool IsRepository => RepositoryRoot != null;

        /// <summary>Status of <paramref name="fullPath"/>; <see cref="GitFileStatus.Unmodified"/> when not listed.</summary>
        public GitFileStatus GetStatus(string? fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return GitFileStatus.Unmodified;
            var key = GitWorkspaceStatusService.TryNormalizePath(fullPath);
            return key != null && Files.TryGetValue(key, out var status) ? status : GitFileStatus.Unmodified;
        }
    }

    /// <summary>
    /// Read-only Git integration for the workspace sidebar and the "Diff with HEAD" view.
    /// Parsing <c>git status --porcelain</c> output is pure and unit tested; the async helpers run
    /// <c>git</c> with a timeout and never throw for the expected failures (git not installed,
    /// missing folder, not a repository, file not in HEAD) — they return an empty result / null.
    /// <c>GIT_OPTIONAL_LOCKS=0</c> keeps <c>git status</c> from touching the index.
    /// </summary>
    public sealed class GitWorkspaceStatusService
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

        /// <summary>Extensions the workspace sidebar shows (see <see cref="IsDocumentPath"/>).</summary>
        public static IReadOnlyList<string> DocumentExtensions { get; } = new[] { ".md", ".markdown", ".mmd", ".mermaid", ".mmdx" };

        private readonly string _gitExecutable;
        private readonly TimeSpan _timeout;

        public GitWorkspaceStatusService(string gitExecutable = "git", TimeSpan? timeout = null)
        {
            _gitExecutable = string.IsNullOrWhiteSpace(gitExecutable) ? "git" : gitExecutable;
            _timeout = timeout is { } t && t > TimeSpan.Zero ? t : DefaultTimeout;
        }

        #region Parsing (pure)

        /// <summary>True for Markdown / Mermaid files (by extension).</summary>
        public static bool IsDocumentPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var extension = Path.GetExtension(path);
            return DocumentExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Parses <c>git status --porcelain</c> (v1) output — either the default line format (with
        /// C-quoted paths and <c>old -&gt; new</c> renames) or the <c>-z</c> NUL-separated format.
        /// Paths are relative to <paramref name="repoRoot"/>; keys are normalized full paths.
        /// Ignored entries (<c>!!</c>) are skipped. <paramref name="includePath"/> filters on the
        /// full path (null = all files; pass <see cref="IsDocumentPath"/> for documents only).
        /// </summary>
        public static Dictionary<string, GitFileStatus> ParsePorcelainStatus(
            string? porcelainOutput, string repoRoot, Func<string, bool>? includePath = null)
        {
            var result = new Dictionary<string, GitFileStatus>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(porcelainOutput) || string.IsNullOrWhiteSpace(repoRoot)) return result;

            foreach (var (code, relativePath) in ParseEntries(porcelainOutput))
            {
                var status = MapStatusCode(code);
                if (status == null) continue;

                var fullPath = TryGetFullPath(repoRoot, relativePath);
                if (fullPath == null) continue;
                if (includePath != null && !includePath(fullPath)) continue;

                result[fullPath] = status.Value;
            }

            return result;
        }

        /// <summary>
        /// Maps a two-letter porcelain code (X = index, Y = work tree) to a status; null for
        /// ignored (<c>!!</c>) or unrecognised codes.
        /// </summary>
        public static GitFileStatus? MapStatusCode(string? code)
        {
            if (code == null || code.Length != 2) return null;
            var x = code[0];
            var y = code[1];

            if (code == "??") return GitFileStatus.Untracked;
            if (code == "!!") return null;
            if (x == 'U' || y == 'U' || code == "AA" || code == "DD") return GitFileStatus.Conflicted;
            if (x is 'R' or 'C' || y is 'R' or 'C') return GitFileStatus.Renamed;
            if (x == 'D' || y == 'D') return GitFileStatus.Deleted;

            var staged = x is 'M' or 'A' or 'T';
            var modified = y is 'M' or 'T';
            if (staged && modified) return GitFileStatus.StagedAndModified;
            if (staged) return GitFileStatus.Staged;
            if (modified) return GitFileStatus.Modified;
            // " A": added with --intent-to-add, nothing staged yet
            if (x == ' ' && y == 'A') return GitFileStatus.Untracked;
            if (x == ' ' && y == ' ') return GitFileStatus.Unmodified;
            return null;
        }

        /// <summary>Repository-relative path with forward slashes (as git prints it), or null when outside the repository.</summary>
        public static string? GetRelativePath(string fullPath, string repoRoot)
        {
            var file = TryNormalizePath(fullPath);
            var root = TryNormalizePath(repoRoot);
            if (file == null || root == null) return null;

            var relative = Path.GetRelativePath(root, file);
            if (relative == "." || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || Path.IsPathRooted(relative))
            {
                return null;
            }

            return relative.Replace(Path.DirectorySeparatorChar, '/');
        }

        /// <summary>Full path without a trailing separator, or null for an invalid path.</summary>
        internal static string? TryNormalizePath(string path)
        {
            try
            {
                var full = Path.GetFullPath(path);
                var root = Path.GetPathRoot(full);
                return full.Length > (root?.Length ?? 0) ? Path.TrimEndingDirectorySeparator(full) : full;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        private static string? TryGetFullPath(string repoRoot, string relativePath)
        {
            if (string.IsNullOrEmpty(relativePath)) return null;
            var native = relativePath.Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(native)) return null;
            try
            {
                return TryNormalizePath(Path.Combine(repoRoot, native));
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary>(status code, path) pairs; renames yield the new path.</summary>
        internal static IEnumerable<(string Code, string Path)> ParseEntries(string output)
        {
            return output.IndexOf('\0') >= 0 ? ParseNulSeparated(output) : ParseLines(output);
        }

        private static IEnumerable<(string Code, string Path)> ParseNulSeparated(string output)
        {
            var parts = output.Split('\0');
            for (var i = 0; i < parts.Length; i++)
            {
                var entry = parts[i];
                if (entry.Length < 4 || entry[2] != ' ') continue;

                var code = entry.Substring(0, 2);
                // -z renames/copies: "R  new\0old\0" — skip the original path
                if (code[0] is 'R' or 'C' || code[1] is 'R' or 'C') i++;
                yield return (code, entry.Substring(3));
            }
        }

        private static IEnumerable<(string Code, string Path)> ParseLines(string output)
        {
            foreach (var rawLine in output.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.Length < 4 || line[2] != ' ') continue;

                var code = line.Substring(0, 2);
                var pathText = line.Substring(3);
                var isRename = code[0] is 'R' or 'C' || code[1] is 'R' or 'C';

                string? path;
                if (isRename)
                {
                    path = ParseRenameTarget(pathText);
                }
                else
                {
                    path = pathText.StartsWith('"') && TryReadQuoted(pathText, 0, out var unquoted, out var end) && end == pathText.Length
                        ? unquoted
                        : pathText;
                }

                if (!string.IsNullOrEmpty(path)) yield return (code, path);
            }
        }

        /// <summary>New path of <c>old -&gt; new</c> (either side may be quoted).</summary>
        private static string? ParseRenameTarget(string text)
        {
            const string arrow = " -> ";
            int targetStart;
            if (text.StartsWith('"'))
            {
                if (!TryReadQuoted(text, 0, out _, out var end)) return null;
                if (string.CompareOrdinal(text, end, arrow, 0, arrow.Length) != 0) return null;
                targetStart = end + arrow.Length;
            }
            else
            {
                var index = text.IndexOf(arrow, StringComparison.Ordinal);
                if (index < 0) return text;
                targetStart = index + arrow.Length;
            }

            var target = text.Substring(targetStart);
            if (target.StartsWith('"'))
            {
                return TryReadQuoted(target, 0, out var unquoted, out var end) && end == target.Length ? unquoted : null;
            }
            return target;
        }

        /// <summary>
        /// Reads a C-style quoted git path starting at <paramref name="start"/> (a '"'):
        /// \" \\ \t \n \r \a \b \f \v and \ooo octal bytes (UTF-8 sequences when core.quotePath is on).
        /// <paramref name="end"/> is the index just past the closing quote.
        /// </summary>
        internal static bool TryReadQuoted(string text, int start, out string value, out int end)
        {
            value = string.Empty;
            end = start;
            if (start >= text.Length || text[start] != '"') return false;

            var bytes = new List<byte>();
            var i = start + 1;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == '"')
                {
                    value = Encoding.UTF8.GetString(bytes.ToArray());
                    end = i + 1;
                    return true;
                }

                if (c != '\\')
                {
                    AppendUtf8(bytes, text, ref i);
                    continue;
                }

                if (i + 1 >= text.Length) return false;
                var next = text[i + 1];
                if (next >= '0' && next <= '7')
                {
                    var octal = 0;
                    var digits = 0;
                    var j = i + 1;
                    while (j < text.Length && digits < 3 && text[j] >= '0' && text[j] <= '7')
                    {
                        octal = octal * 8 + (text[j] - '0');
                        digits++;
                        j++;
                    }
                    bytes.Add((byte)(octal & 0xFF));
                    i = j;
                    continue;
                }

                bytes.Add(next switch
                {
                    'a' => (byte)'\a',
                    'b' => (byte)'\b',
                    'f' => (byte)'\f',
                    'n' => (byte)'\n',
                    'r' => (byte)'\r',
                    't' => (byte)'\t',
                    'v' => (byte)'\v',
                    _ => (byte)next
                });
                i += 2;
            }

            return false;
        }

        private static void AppendUtf8(List<byte> bytes, string text, ref int index)
        {
            var length = char.IsHighSurrogate(text[index]) && index + 1 < text.Length ? 2 : 1;
            bytes.AddRange(Encoding.UTF8.GetBytes(text.Substring(index, length)));
            index += length;
        }

        #endregion

        #region Running git (read-only)

        /// <summary>
        /// Status of the repository containing <paramref name="folderPath"/>, limited to files under
        /// that folder. <see cref="GitWorkspaceStatus.Empty"/> when git is unavailable, the folder
        /// doesn't exist or isn't in a repository, or git doesn't answer within the timeout.
        /// </summary>
        public async Task<GitWorkspaceStatus> GetWorkspaceStatusAsync(
            string folderPath, CancellationToken ct = default, Func<string, bool>? includePath = null)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) return GitWorkspaceStatus.Empty;
            var folder = TryNormalizePath(folderPath);
            if (folder == null || !Directory.Exists(folder)) return GitWorkspaceStatus.Empty;

            var topLevel = await RunGitAsync(folder, ct, "rev-parse", "--show-toplevel").ConfigureAwait(false);
            if (topLevel is not { ExitCode: 0 }) return GitWorkspaceStatus.Empty;

            var root = TryNormalizePath(topLevel.Value.Output.Trim());
            if (root == null) return GitWorkspaceStatus.Empty;

            // Porcelain paths are relative to the repository root even when run from a subfolder;
            // the "." pathspec limits the listing to the workspace folder.
            var status = await RunGitAsync(folder, ct,
                "-c", "core.quotePath=false", "status", "--porcelain", "-z", "-uall", "--", ".").ConfigureAwait(false);
            if (status is not { ExitCode: 0 }) return new GitWorkspaceStatus(root, GitWorkspaceStatus.Empty.Files);

            return new GitWorkspaceStatus(root, ParsePorcelainStatus(status.Value.Output, root, includePath));
        }

        /// <summary>
        /// Committed (HEAD) content of <paramref name="filePath"/>, or null when the file isn't in
        /// a repository, isn't in HEAD (untracked / newly added), the repo has no commits, or git
        /// is unavailable.
        /// </summary>
        public async Task<string?> GetHeadFileContentAsync(string filePath, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return null;
            var fullPath = TryNormalizePath(filePath);
            var directory = fullPath == null ? null : Path.GetDirectoryName(fullPath);
            if (fullPath == null || string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return null;

            // "HEAD:./name" resolves relative to the working directory, so no repo-root math is needed
            var result = await RunGitAsync(directory, ct, "show", "HEAD:./" + Path.GetFileName(fullPath)).ConfigureAwait(false);
            return result is { ExitCode: 0 } ? result.Value.Output : null;
        }

        /// <summary>
        /// Runs git and captures UTF-8 stdout. Null when git can't be started, times out, or is
        /// cancelled (the process is killed). Never prompts: terminal and credential prompts are off.
        /// </summary>
        internal async Task<(int ExitCode, string Output)?> RunGitAsync(
            string workingDirectory, CancellationToken ct, params string[] arguments)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_timeout);

            var startInfo = new ProcessStartInfo(_gitExecutable)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
            startInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
            startInfo.Environment["LC_ALL"] = "C";

            Process process;
            try
            {
                var started = Process.Start(startInfo);
                if (started == null) return null;
                process = started;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"git unavailable: {ex.Message}");
                return null;
            }

            using (process)
            {
                try
                {
                    process.StandardInput.Close();
                    var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                    var error = process.StandardError.ReadToEndAsync(timeout.Token);
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    var text = await output.ConfigureAwait(false);
                    await error.ConfigureAwait(false);
                    return (process.ExitCode, text);
                }
                catch (OperationCanceledException)
                {
                    TryKill(process);
                    if (ct.IsCancellationRequested) throw;
                    Debug.WriteLine($"git {string.Join(' ', arguments)} timed out after {_timeout.TotalSeconds:0.#}s");
                    return null;
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException)
                {
                    TryKill(process);
                    Debug.WriteLine($"git failed: {ex.Message}");
                    return null;
                }
            }
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Already gone
            }
        }

        #endregion
    }
}
