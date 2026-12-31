using System;
using System.Security.Cryptography;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>What to do with an open tab after its file changed on disk.</summary>
    public enum ReloadAction
    {
        /// <summary>Nothing new (our own save, a touch without content change, an already-dismissed change).</summary>
        Ignore,

        /// <summary>The disk now holds exactly the unsaved edits: clear the dirty flag, keep the editor.</summary>
        MarkClean,

        /// <summary>No unsaved edits: replace the tab content with the disk version.</summary>
        AutoReload,

        /// <summary>Unsaved edits and different disk content: never overwrite, ask the user (InfoBar).</summary>
        Conflict
    }

    /// <summary>
    /// Pure policy for external file changes, decided on content hashes (see <see cref="ContentHasher"/>)
    /// so it doesn't depend on timing windows or file timestamps.
    /// </summary>
    public static class ReloadDecision
    {
        /// <param name="isDirty">The tab has unsaved edits.</param>
        /// <param name="diskHash">Hash of the file content just read from disk.</param>
        /// <param name="lastKnownDiskHash">Hash of what was last read from / written to disk (or
        /// acknowledged with "Keep my changes"); null if unknown.</param>
        /// <param name="editorHash">Hash of the tab's current text.</param>
        public static ReloadAction Decide(bool isDirty, string diskHash, string? lastKnownDiskHash, string editorHash)
        {
            if (diskHash == null) throw new ArgumentNullException(nameof(diskHash));
            if (editorHash == null) throw new ArgumentNullException(nameof(editorHash));

            if (string.Equals(diskHash, editorHash, StringComparison.Ordinal))
            {
                // Same text on both sides: e.g. our own save, or the user undid their edits
                return isDirty ? ReloadAction.MarkClean : ReloadAction.Ignore;
            }

            if (lastKnownDiskHash != null && string.Equals(diskHash, lastKnownDiskHash, StringComparison.Ordinal))
            {
                // Disk unchanged since we last looked (duplicate event, or "Keep my changes" acknowledged it)
                return ReloadAction.Ignore;
            }

            return isDirty ? ReloadAction.Conflict : ReloadAction.AutoReload;
        }
    }

    /// <summary>SHA-256 (hex) of document text, used to recognize our own saves and repeated events.</summary>
    public static class ContentHasher
    {
        public static string Hash(string? text)
        {
            var bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
            return Convert.ToHexString(SHA256.HashData(bytes));
        }
    }

    /// <summary>
    /// Keeps the editor view stable across an automatic reload: the caret line and scroll offset
    /// are clamped to the new document length.
    /// </summary>
    public static class ReloadViewState
    {
        public static int ClampLine(int line, int lineCount)
        {
            if (lineCount <= 0) return 0;
            return System.Math.Clamp(line, 0, lineCount - 1);
        }

        /// <summary>Number of lines as the editor counts them ("\r\n", "\n" and "\r" all break lines).</summary>
        public static int CountLines(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 1;
            var count = 1;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\r')
                {
                    count++;
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                }
                else if (c == '\n')
                {
                    count++;
                }
            }
            return count;
        }
    }
}
