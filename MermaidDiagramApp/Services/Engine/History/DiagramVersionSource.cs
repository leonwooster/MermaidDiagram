using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 uniform version model for the History pickers and the CLI <c>diff</c> specs.
    /// Specs: <c>git:&lt;ref&gt;:&lt;path&gt;</c>, <c>git:&lt;ref&gt;</c> (path = the compared file), <c>local:&lt;id&gt;</c>,
    /// the v1.6 combo tags <c>working</c> / <c>disk</c> / <c>&lt;hash&gt;</c>, <c>ref:&lt;name&gt;</c>, or a plain file path
    /// (Windows drive paths like <c>C:\docs\a.md</c> included).
    /// </summary>
    public static class DiagramVersionSource
    {
        public const string GitPrefix = "git:";
        public const string LocalPrefix = "local:";
        public const string RefPrefix = "ref:";
        public const string WorkingTag = "working";
        public const string DiskTag = "disk";
        public const int MaxFileBytes = 5 * 1024 * 1024;

        public static bool TryParseSpec(string spec, out DiagramVersionRef? r, out string? error)
        {
            r = null;
            error = null;
            if (string.IsNullOrWhiteSpace(spec))
            {
                error = "empty version spec";
                return false;
            }

            var s = spec.Trim();
            if (s.StartsWith(GitPrefix, StringComparison.Ordinal))
            {
                var rest = s.Substring(GitPrefix.Length);
                var colon = rest.IndexOf(':');
                var refName = colon < 0 ? rest : rest.Substring(0, colon);
                var path = colon < 0 ? null : rest.Substring(colon + 1).Replace('\\', '/');
                if (!GitRepositoryService.IsSafeRevision(refName))
                {
                    error = "invalid git ref";
                    return false;
                }

                if (path != null && (path.Length == 0 || !GitDiagramHistoryService.IsSafeRelativePath(path)))
                {
                    error = "invalid repository path";
                    return false;
                }

                var kind = GitRefValidator.IsResolvedHash(refName) ? DiagramVersionKind.GitCommit : DiagramVersionKind.GitRef;
                r = new DiagramVersionRef(kind, refName, path == null ? refName : refName + ":" + path) { RelativePath = path };
                return true;
            }

            if (s.StartsWith(LocalPrefix, StringComparison.Ordinal))
            {
                var id = s.Substring(LocalPrefix.Length);
                if (!LocalVersionStore.IsValidId(id))
                {
                    error = "invalid local version id";
                    return false;
                }

                r = new DiagramVersionRef(DiagramVersionKind.LocalVersion, id, "Local version " + id);
                return true;
            }

            if (s.StartsWith(RefPrefix, StringComparison.Ordinal))
            {
                var name = s.Substring(RefPrefix.Length);
                if (!GitRepositoryService.IsSafeRevision(name))
                {
                    error = "invalid git ref";
                    return false;
                }

                r = new DiagramVersionRef(DiagramVersionKind.GitRef, name, name);
                return true;
            }

            if (s == WorkingTag)
            {
                r = new DiagramVersionRef(DiagramVersionKind.WorkingCopy, null, "Working copy");
                return true;
            }

            if (s == DiskTag)
            {
                r = new DiagramVersionRef(DiagramVersionKind.Disk, null, "Saved on disk");
                return true;
            }

            if (GitRefValidator.IsResolvedHash(s))
            {
                r = new DiagramVersionRef(DiagramVersionKind.GitCommit, s, s.Substring(0, 7));
                return true;
            }

            if (s.IndexOf('\0') >= 0)
            {
                error = "invalid path";
                return false;
            }

            r = new DiagramVersionRef(DiagramVersionKind.Disk, s, Path.GetFileName(s.TrimEnd('/', '\\')) is { Length: > 0 } name2 ? name2 : s);
            return true;
        }

        /// <summary>
        /// The text of <paramref name="r"/> for the file <paramref name="fullPath"/>: editor text (working copy, falling back to
        /// disk), the file on disk (or the explicit path in <see cref="DiagramVersionRef.Value"/>), the file at a git ref
        /// (needs <paramref name="git"/>), or a local version (needs <paramref name="store"/>). Null when unavailable.
        /// </summary>
        public static async Task<string?> ResolveAsync(DiagramVersionRef r, string fullPath, string? editorText, GitRepositoryService? git,
                                                      LocalVersionStore? store, CancellationToken ct)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            ct.ThrowIfCancellationRequested();
            switch (r.Kind)
            {
                case DiagramVersionKind.WorkingCopy:
                    return editorText ?? ReadFile(fullPath);
                case DiagramVersionKind.Disk:
                    return ReadFile(string.IsNullOrEmpty(r.Value) ? fullPath : r.Value);
                case DiagramVersionKind.LocalVersion:
                    return store == null || string.IsNullOrEmpty(r.Value) || string.IsNullOrEmpty(fullPath) ? null : store.Read(fullPath, r.Value);
                case DiagramVersionKind.GitCommit:
                case DiagramVersionKind.GitRef:
                {
                    if (git == null || string.IsNullOrEmpty(r.Value) || string.IsNullOrEmpty(fullPath)) return null;
                    var root = await git.GetRepositoryRootAsync(fullPath, ct).ConfigureAwait(false);
                    if (root == null) return null;
                    var relative = r.RelativePath ?? GitWorkspaceStatusService.GetRelativePath(fullPath, root);
                    if (relative == null) return null;
                    return await git.GetFileAtRefAsync(root, r.Value, relative, ct).ConfigureAwait(false);
                }
                default:
                    return null;
            }
        }

        private static string? ReadFile(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > MaxFileBytes) return null;
                return File.ReadAllText(info.FullName, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }
    }
}
