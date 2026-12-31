using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services
{
    public enum PortablePackLayout { Folder, Zip }

    public enum PortablePackImageFormat { Png, Svg }

    public sealed record PortablePackOptions
    {
        public PortablePackImageFormat ImageFormat { get; init; } = PortablePackImageFormat.Png;

        /// <summary>Copy relative <c>![](img/x.png)</c> images inside the document folder into the assets folder.</summary>
        public bool CopyLocalImages { get; init; } = true;

        /// <summary>Also write each diagram's source as <c>assets/diagram-01.mmd</c>.</summary>
        public bool IncludeMermaidSource { get; init; }

        public string AssetsFolderName { get; init; } = PortableMarkdownPackService.DefaultAssetsFolderName;
    }

    /// <summary>
    /// A Mermaid fence to replace by an image. <paramref name="Index"/> is 0-based (the key of
    /// rendered assets); <paramref name="OpenLine"/>..<paramref name="EndLine"/> are the 1-based
    /// inclusive lines replaced (the opening fence through the closing fence or, for an unclosed
    /// fence, the last non-blank line). <paramref name="Indent"/> is the fence's indentation.
    /// </summary>
    public sealed record PortablePackDiagram(int Index, int OpenLine, int EndLine, int Indent,
                                             string MermaidCode, string Title, string AssetFileName);

    /// <summary>A local image to copy: the reference as written, the resolved file and its asset name.</summary>
    public sealed record PortablePackLocalImage(string OriginalReference, string SourceFullPath, string AssetFileName);

    /// <summary>What a pack will contain. <see cref="IsMermaidDocument"/> marks a .mmd input (the document is generated).</summary>
    public sealed record PortablePackPlan(string DocumentFileName, IReadOnlyList<PortablePackDiagram> Diagrams,
                                          IReadOnlyList<PortablePackLocalImage> LocalImages)
    {
        public bool IsMermaidDocument { get; init; }

        /// <summary>Sanitized assets folder name used in links and entry names.</summary>
        public string AssetsFolderName { get; init; } = PortableMarkdownPackService.DefaultAssetsFolderName;
    }

    /// <summary>The pack in memory: the rewritten document and its assets keyed by entry name ("assets/diagram-01.png").</summary>
    public sealed record PortablePackContent(string DocumentFileName, string Markdown, IReadOnlyDictionary<string, byte[]> Assets)
    {
        /// <summary>Diagrams replaced by images.</summary>
        public int DiagramCount { get; init; }

        /// <summary>Problems that didn't stop the pack (diagrams kept as source, images not copied).</summary>
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    public sealed record PortablePackWriteResult(bool Success, string OutputPath, int DiagramCount, int AssetCount,
                                                 IReadOnlyList<string> Warnings, string? ErrorMessage);

    /// <summary>
    /// Portable Markdown pack (Confluence / Jira / wiki friendly): the document with each Mermaid
    /// fence replaced by an image link to <c>assets/diagram-NN.png|svg</c>, plus copies of local
    /// images it references, written as a folder or a reproducible .zip. Planning, rewriting and
    /// assembly are pure (local image checks read file metadata only); diagrams are rendered by
    /// the caller. Everything outside replaced fences and rewritten image links is byte-identical.
    /// </summary>
    public static class PortableMarkdownPackService
    {
        public const string DefaultAssetsFolderName = "assets";

        /// <summary>Largest local image copied into a pack.</summary>
        public const long MaxLocalImageBytes = 20L * 1024 * 1024;

        internal static readonly DateTimeOffset EntryTimestamp = PptxDeckBuilderService.EntryTimestamp;

        private static readonly Regex AtxHeading = new(@"^ {0,3}#{1,6}(?:[ \t]+(?<text>.*?))?(?:[ \t]+#+)?[ \t]*$", RegexOptions.Compiled);
        private static readonly Regex UnsafeNameChars = new(@"[^A-Za-z0-9._-]", RegexOptions.Compiled);

        /// <summary>
        /// A Markdown image <c>![alt](target "title")</c> (target optionally in angle brackets).
        /// Group "target" is the reference as written.
        /// </summary>
        private static readonly Regex MarkdownImage = new(
            @"!\[(?:[^\[\]\\]|\\.)*\]\(\s*(?:<(?<target>[^<>\r\n]+)>|(?<target>[^\s()<>]+))(?:\s+(?:""[^""]*""|'[^']*'|\([^()]*\)))?\s*\)",
            RegexOptions.Compiled);

        private static readonly Regex CodeSpan = new(@"(`+)(?:(?!\1).)+?\1", RegexOptions.Compiled);

        #region Plan

        /// <summary>
        /// Finds the Mermaid fences of <paramref name="markdown"/> (top-level only, as the renderer
        /// does) and, with <see cref="PortablePackOptions.CopyLocalImages"/>, the local images to
        /// copy. A .mmd/.mermaid <paramref name="documentFileName"/> makes the whole text one diagram.
        /// </summary>
        public static PortablePackPlan Plan(string? markdown, string documentFileName, string? documentFolder, PortablePackOptions? options = null)
        {
            options ??= new PortablePackOptions();
            var assetsFolder = SanitizeName(options.AssetsFolderName, DefaultAssetsFolderName);
            var stem = SanitizeName(Path.GetFileNameWithoutExtension(documentFileName ?? string.Empty), "document");
            var docName = stem + ".md";
            var text = markdown ?? string.Empty;
            var lines = MarkdownFenceScanner.SplitLines(text);

            if (BatchExportService.IsMermaidPath(documentFileName))
            {
                var diagrams = new List<PortablePackDiagram>();
                var code = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
                if (!string.IsNullOrWhiteSpace(code))
                {
                    var title = FindDiagramTitle(code) ?? Path.GetFileNameWithoutExtension(documentFileName) ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(title)) title = "Diagram 1";
                    diagrams.Add(new PortablePackDiagram(0, 1, lines.Length, 0, code, OneLine(title),
                        GetAssetFileName(1, 1, options.ImageFormat)));
                }
                return new PortablePackPlan(docName, diagrams, Array.Empty<PortablePackLocalImage>())
                {
                    IsMermaidDocument = true,
                    AssetsFolderName = assetsFolder
                };
            }

            var frontMatterEnd = FindFrontMatterEnd(lines);
            var inFence = MarkdownFenceScanner.IsInsideFence(lines);
            var blocks = MarkdownFenceScanner.Scan(lines)
                .Where(b => b.IsMermaid && !string.IsNullOrWhiteSpace(b.Content))
                .ToList();

            var planned = new List<PortablePackDiagram>();
            for (var i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];
                var end = block.EndLine;
                if (!block.IsClosed)
                {
                    // An unclosed fence runs to the end; trailing blank lines stay outside the image line
                    while (end > block.OpenLine && string.IsNullOrWhiteSpace(lines[end - 1])) end--;
                }

                var code = block.Content.Trim('\n');
                var title = FindDiagramTitle(code)
                    ?? FindPrecedingHeading(lines, inFence, block.OpenLine - 1, frontMatterEnd)
                    ?? $"Diagram {i + 1}";
                planned.Add(new PortablePackDiagram(i, block.OpenLine, end, block.Indent, code, OneLine(title),
                    GetAssetFileName(i + 1, blocks.Count, options.ImageFormat)));
            }

            var images = options.CopyLocalImages && !string.IsNullOrWhiteSpace(documentFolder)
                ? FindLocalImages(lines, inFence, documentFolder!, planned.Select(d => d.AssetFileName))
                : Array.Empty<PortablePackLocalImage>();

            return new PortablePackPlan(docName, planned, images) { AssetsFolderName = assetsFolder };
        }

        /// <summary><c>diagram-01.png</c>; three digits when there are more than 99 diagrams.</summary>
        public static string GetAssetFileName(int number, int total, PortablePackImageFormat format)
        {
            var digits = System.Math.Max(2, System.Math.Max(total, number).ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
            var extension = format == PortablePackImageFormat.Svg ? ".svg" : ".png";
            return "diagram-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(digits, '0') + extension;
        }

        private static IReadOnlyList<PortablePackLocalImage> FindLocalImages(string[] lines, bool[] inFence, string documentFolder, IEnumerable<string> reservedNames)
        {
            string root;
            try
            {
                root = Path.GetFullPath(documentFolder);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return Array.Empty<PortablePackLocalImage>();
            }
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

            var result = new List<PortablePackLocalImage>();
            var usedNames = new HashSet<string>(reservedNames, StringComparer.OrdinalIgnoreCase);
            var assetBySource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seenReferences = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 0; i < lines.Length; i++)
            {
                if (inFence[i]) continue;
                foreach (var target in FindImageTargets(lines[i]))
                {
                    if (!seenReferences.Add(target.Value)) continue;
                    var full = ResolveLocalImage(target.Value, root, prefix);
                    if (full == null) continue;

                    if (!assetBySource.TryGetValue(full, out var assetName))
                    {
                        assetName = UniqueName(SanitizeName(Path.GetFileName(full), "image"), usedNames);
                        assetBySource[full] = assetName;
                    }
                    result.Add(new PortablePackLocalImage(target.Value, full, assetName));
                }
            }
            return result;
        }

        /// <summary>Image targets of one line, outside code spans, in order.</summary>
        private static IEnumerable<Group> FindImageTargets(string line)
        {
            if (line.IndexOf("![", StringComparison.Ordinal) < 0) yield break;
            var spans = CodeSpan.Matches(line).Select(m => (m.Index, End: m.Index + m.Length)).ToList();
            foreach (Match match in MarkdownImage.Matches(line))
            {
                if (spans.Any(s => match.Index < s.End && match.Index + match.Length > s.Index)) continue;
                yield return match.Groups["target"];
            }
        }

        /// <summary>
        /// Full path of a relative image reference when it stays inside the document folder, is a
        /// regular file (not a link) and is at most <see cref="MaxLocalImageBytes"/>; else null.
        /// URLs, protocol-relative/rooted/absolute paths and data: URIs are never resolved.
        /// </summary>
        private static string? ResolveLocalImage(string reference, string root, string prefix)
        {
            var target = reference.Trim();
            if (target.Length == 0 || target.StartsWith('#') || target.StartsWith('/') || target.StartsWith('\\')) return null;
            if (Regex.IsMatch(target, @"^[A-Za-z][A-Za-z0-9+.-]*:")) return null; // http:, data:, file:, C:
            var cut = target.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) target = target.Substring(0, cut);

            try
            {
                target = Uri.UnescapeDataString(target);
                if (target.Length == 0 || Path.IsPathRooted(target)) return null;
                var full = Path.GetFullPath(Path.Combine(root, target.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
                if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;

                var info = new FileInfo(full);
                if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
                return info.Length <= MaxLocalImageBytes ? full : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                return null;
            }
        }

        #endregion

        #region Rewrite and assemble

        /// <summary>
        /// The pack document: each diagram in <paramref name="renderedDiagramIndexes"/> becomes one
        /// line <c>{indent}![{alt}](assets/diagram-01.png)</c> (keeping that line's line ending),
        /// other diagrams stay as fences, and local images of the plan point at their asset copies.
        /// Everything else is unchanged. A .mmd plan generates <c># Title</c> + the image.
        /// </summary>
        public static string RewriteMarkdown(string? markdown, PortablePackPlan plan, ISet<int> renderedDiagramIndexes, PortablePackOptions? options = null)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            options ??= new PortablePackOptions();
            var rendered = renderedDiagramIndexes ?? new HashSet<int>();
            var text = markdown ?? string.Empty;
            var assets = plan.AssetsFolderName;

            if (plan.IsMermaidDocument)
            {
                if (plan.Diagrams.Count == 0) return string.Empty;
                var diagram = plan.Diagrams[0];
                var heading = "# " + diagram.Title + "\n\n";
                if (rendered.Contains(diagram.Index))
                {
                    return heading + ImageLine(0, diagram, assets) + "\n";
                }
                var fence = new string('`', System.Math.Max(3, LongestBacktickRun(diagram.MermaidCode) + 1));
                return heading + fence + "mermaid\n" + diagram.MermaidCode + "\n" + fence + "\n";
            }

            var lines = SplitKeepingEndings(text);
            var replacements = plan.Diagrams
                .Where(d => rendered.Contains(d.Index) && d.OpenLine >= 1 && d.EndLine >= d.OpenLine && d.EndLine <= lines.Count)
                .ToDictionary(d => d.OpenLine);
            var references = options.CopyLocalImages
                ? plan.LocalImages
                    .GroupBy(i => i.OriginalReference, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => assets + "/" + g.First().AssetFileName, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            var inFence = references.Count > 0
                ? MarkdownFenceScanner.IsInsideFence(lines.Select(l => l.Content).ToList())
                : Array.Empty<bool>();

            var builder = new StringBuilder(text.Length);
            for (var i = 0; i < lines.Count; i++)
            {
                if (replacements.TryGetValue(i + 1, out var diagram))
                {
                    builder.Append(ImageLine(diagram.Indent, diagram, assets)).Append(lines[diagram.EndLine - 1].Ending);
                    i = diagram.EndLine - 1;
                    continue;
                }

                var (content, ending) = lines[i];
                if (references.Count > 0 && !inFence[i]) content = RewriteImageReferences(content, references);
                builder.Append(content).Append(ending);
            }
            return builder.ToString();
        }

        /// <summary>
        /// The pack in memory. <paramref name="renderedAssets"/> maps diagram indexes to image bytes
        /// (missing / empty = not rendered: the fence is kept, with a warning). Local images are
        /// read with <paramref name="readLocalImage"/> (default: the file, if ≤ 20 MB); unreadable
        /// ones keep their original reference.
        /// </summary>
        public static PortablePackContent Assemble(string? markdown, PortablePackPlan plan, IReadOnlyDictionary<int, byte[]> renderedAssets,
                                                   Func<string, byte[]?>? readLocalImage = null, PortablePackOptions? options = null)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            options ??= new PortablePackOptions();
            readLocalImage ??= ReadLocalImage;
            var assetsFolder = plan.AssetsFolderName;

            var assets = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            var warnings = new List<string>();
            var rendered = new HashSet<int>();

            foreach (var diagram in plan.Diagrams)
            {
                if (renderedAssets != null && renderedAssets.TryGetValue(diagram.Index, out var bytes) && bytes is { Length: > 0 })
                {
                    rendered.Add(diagram.Index);
                    assets[assetsFolder + "/" + diagram.AssetFileName] = bytes;
                }
                else
                {
                    warnings.Add($"Diagram {diagram.Index + 1} could not be rendered and was kept as Mermaid source");
                }

                if (options.IncludeMermaidSource)
                {
                    assets[assetsFolder + "/" + Path.ChangeExtension(diagram.AssetFileName, ".mmd")] = new UTF8Encoding(false).GetBytes(diagram.MermaidCode + "\n");
                }
            }

            var copied = new List<PortablePackLocalImage>();
            if (options.CopyLocalImages)
            {
                var read = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var image in plan.LocalImages)
                {
                    var key = assetsFolder + "/" + image.AssetFileName;
                    if (!read.TryGetValue(image.SourceFullPath, out var ok))
                    {
                        byte[]? bytes = null;
                        try
                        {
                            bytes = readLocalImage(image.SourceFullPath);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                        {
                            bytes = null;
                        }
                        ok = bytes != null && bytes.Length <= MaxLocalImageBytes;
                        read[image.SourceFullPath] = ok;
                        if (ok) assets[key] = bytes!;
                        else warnings.Add($"Image {image.OriginalReference} could not be copied and keeps its original link");
                    }
                    if (ok) copied.Add(image);
                }
            }

            var markdownText = RewriteMarkdown(markdown, plan with { LocalImages = copied }, rendered, options);
            return new PortablePackContent(plan.DocumentFileName, markdownText, assets)
            {
                DiagramCount = rendered.Count,
                Warnings = warnings
            };
        }

        private static string ImageLine(int indent, PortablePackDiagram diagram, string assetsFolder) =>
            new string(' ', indent) + "![" + EscapeAlt(diagram.Title) + "](" + assetsFolder + "/" + diagram.AssetFileName + ")";

        private static string EscapeAlt(string text) =>
            OneLine(text).Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");

        private static string RewriteImageReferences(string line, IReadOnlyDictionary<string, string> references)
        {
            if (line.IndexOf("![", StringComparison.Ordinal) < 0) return line;

            var targets = FindImageTargets(line).Where(t => references.ContainsKey(t.Value)).ToList();
            if (targets.Count == 0) return line;

            var builder = new StringBuilder(line.Length);
            var position = 0;
            foreach (var target in targets)
            {
                builder.Append(line, position, target.Index - position).Append(references[target.Value]);
                position = target.Index + target.Length;
            }
            builder.Append(line, position, line.Length - position);
            return builder.ToString();
        }

        private static byte[]? ReadLocalImage(string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists && info.Length <= MaxLocalImageBytes ? File.ReadAllBytes(path) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                return null;
            }
        }

        #endregion

        #region Write

        /// <summary>
        /// Writes the pack. Folder: <paramref name="outputPath"/> is the pack folder (created if
        /// missing; existing files are overwritten one by one, nothing is deleted). Zip:
        /// <paramref name="outputPath"/> is the .zip, written to a temp file and moved into place,
        /// with the document first, assets in name order and fixed timestamps. Entry names are
        /// sanitized and never leave the pack. Never throws for IO problems (see the result).
        /// </summary>
        public static async Task<PortablePackWriteResult> WriteAsync(PortablePackContent content, string outputPath, PortablePackLayout layout, CancellationToken ct = default)
        {
            if (content == null) throw new ArgumentNullException(nameof(content));
            var warnings = new List<string>(content.Warnings ?? Array.Empty<string>());

            if (string.IsNullOrWhiteSpace(outputPath))
            {
                return new PortablePackWriteResult(false, outputPath ?? string.Empty, content.DiagramCount, 0, warnings, "No output path was given.");
            }

            var entries = BuildEntries(content, warnings);
            string target;
            try
            {
                target = Path.GetFullPath(outputPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return new PortablePackWriteResult(false, outputPath, content.DiagramCount, 0, warnings, $"Invalid output path: {ex.Message}");
            }

            var assetCount = entries.Count - 1;
            string? tempPath = null;
            try
            {
                if (layout == PortablePackLayout.Folder)
                {
                    var prefix = target.EndsWith(Path.DirectorySeparatorChar) ? target : target + Path.DirectorySeparatorChar;
                    Directory.CreateDirectory(target);
                    foreach (var (name, bytes) in entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        var path = Path.GetFullPath(Path.Combine(target, name.Replace('/', Path.DirectorySeparatorChar)));
                        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue; // unreachable for sanitized names
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                        await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    var directory = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    tempPath = target + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                    await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        WriteZip(entries, stream, ct);
                        await stream.FlushAsync(ct).ConfigureAwait(false);
                    }
                    File.Move(tempPath, target, overwrite: true);
                    tempPath = null;
                }

                return new PortablePackWriteResult(true, target, content.DiagramCount, assetCount, warnings, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return new PortablePackWriteResult(false, target, content.DiagramCount, assetCount, warnings, ex.Message);
            }
            finally
            {
                if (tempPath != null)
                {
                    try { File.Delete(tempPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
                }
            }
        }

        /// <summary>The .zip bytes of a pack (same layout and determinism as <see cref="WriteAsync"/>).</summary>
        public static byte[] BuildZip(PortablePackContent content)
        {
            if (content == null) throw new ArgumentNullException(nameof(content));
            using var stream = new MemoryStream();
            WriteZip(BuildEntries(content, new List<string>()), stream, CancellationToken.None);
            return stream.ToArray();
        }

        private static void WriteZip(IReadOnlyList<(string Name, byte[] Bytes)> entries, Stream stream, CancellationToken ct)
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var (name, bytes) in entries)
            {
                ct.ThrowIfCancellationRequested();
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = EntryTimestamp;
                using var entryStream = entry.Open();
                entryStream.Write(bytes, 0, bytes.Length);
            }
        }

        /// <summary>The document first, then the assets in ordinal name order; unsafe or duplicate names are dropped with a warning.</summary>
        private static List<(string Name, byte[] Bytes)> BuildEntries(PortablePackContent content, List<string> warnings)
        {
            var documentName = SanitizeName(Path.GetFileNameWithoutExtension(content.DocumentFileName ?? string.Empty), "document") + ".md";
            var entries = new List<(string Name, byte[] Bytes)> { (documentName, new UTF8Encoding(false).GetBytes(content.Markdown ?? string.Empty)) };
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { documentName };

            foreach (var (key, bytes) in (content.Assets ?? new Dictionary<string, byte[]>()).OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                var name = SanitizeEntryName(key);
                if (name == null || bytes == null || !used.Add(name))
                {
                    warnings.Add($"Skipped asset \"{key}\": invalid or duplicate name");
                    continue;
                }
                entries.Add((name, bytes));
            }
            return entries;
        }

        /// <summary>
        /// A safe relative entry name: segments split on / or \, each sanitized; null when a
        /// segment is empty, "." or "..", or the name is rooted.
        /// </summary>
        internal static string? SanitizeEntryName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            if (name.StartsWith('/') || name.StartsWith('\\') || Path.IsPathRooted(name) || name.Contains(':')) return null;

            var segments = name.Split('/', '\\');
            var clean = new List<string>();
            foreach (var segment in segments)
            {
                if (segment.Length == 0 || segment == "." || segment == "..") return null;
                clean.Add(SanitizeName(segment, "file"));
            }
            return string.Join("/", clean);
        }

        #endregion

        #region Helpers

        /// <summary>
        /// A file or folder name with only <c>A-Z a-z 0-9 . _ -</c> (anything else → '-'), no runs
        /// of dots and no leading or trailing dot or dash, so it can never be <c>..</c>; <paramref name="fallback"/> when empty.
        /// </summary>
        internal static string SanitizeName(string? name, string fallback)
        {
            var clean = UnsafeNameChars.Replace(name ?? string.Empty, "-");
            clean = Regex.Replace(clean, @"\.{2,}", ".").Trim('.', '-', ' ');
            return clean.Length == 0 ? fallback : clean;
        }

        private static string UniqueName(string name, HashSet<string> used)
        {
            if (used.Add(name)) return name;
            var stem = Path.GetFileNameWithoutExtension(name);
            var extension = Path.GetExtension(name);
            for (var n = 2; ; n++)
            {
                var candidate = $"{stem}-{n}{extension}";
                if (used.Add(candidate)) return candidate;
            }
        }

        /// <summary>The diagram's <c>accTitle</c>, else its Mermaid front-matter <c>title</c>, else null.</summary>
        private static string? FindDiagramTitle(string code)
        {
            var title = PptxDeckPlanner.FindAccTitle(code);
            return string.IsNullOrWhiteSpace(title) ? null : title;
        }

        /// <summary>Text of the nearest ATX heading above <paramref name="beforeIndex"/>, outside fences and front matter.</summary>
        private static string? FindPrecedingHeading(string[] lines, bool[] inFence, int beforeIndex, int frontMatterEnd)
        {
            for (var i = beforeIndex - 1; i >= frontMatterEnd; i--)
            {
                if (inFence[i]) continue;
                var match = AtxHeading.Match(lines[i]);
                if (!match.Success) continue;
                var text = match.Groups["text"].Value.Trim();
                if (text.Length > 0) return text;
            }
            return null;
        }

        /// <summary>Index of the first line after YAML front matter (0 when there is none).</summary>
        private static int FindFrontMatterEnd(string[] lines)
        {
            if (lines.Length < 2 || lines[0].TrimEnd() != "---") return 0;
            for (var i = 1; i < lines.Length; i++)
            {
                var trimmed = lines[i].TrimEnd();
                if (trimmed == "---" || trimmed == "...") return i + 1;
            }
            return 0;
        }

        /// <summary>Lines with their original endings (CRLF, LF, CR or none for the last line), matching <see cref="MarkdownFenceScanner.SplitLines"/>.</summary>
        private static List<(string Content, string Ending)> SplitKeepingEndings(string text)
        {
            var result = new List<(string, string)>();
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r')
                {
                    var ending = i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : "\r";
                    result.Add((text.Substring(start, i - start), ending));
                    i += ending.Length - 1;
                    start = i + 1;
                }
                else if (text[i] == '\n')
                {
                    result.Add((text.Substring(start, i - start), "\n"));
                    start = i + 1;
                }
            }
            result.Add((text.Substring(start), string.Empty));
            return result;
        }

        private static int LongestBacktickRun(string code) =>
            code.Split('\n').Select(line => line.TrimStart(' ').TakeWhile(c => c == '`').Count()).DefaultIfEmpty(0).Max();

        private static string OneLine(string text) => Regex.Replace(text.Replace('\r', ' ').Replace('\n', ' '), @"\s{2,}", " ").Trim();

        #endregion
    }
}
