using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// One <c>[[target#anchor|label]]</c> wiki link. <see cref="Column"/> is the 1-based column of the
    /// opening <c>[[</c>; <see cref="Length"/> covers through the closing <c>]]</c>.
    /// <see cref="Target"/> is empty for a same-file link such as <c>[[#checkout-flow]]</c>.
    /// </summary>
    public sealed record WikiLink(int Line, int Column, int Length, string Target, string? Anchor, string? Label)
    {
        /// <summary>The link as written between the brackets, without the label: <c>target#anchor</c>.</summary>
        public string RawTarget => Anchor == null ? Target : Target + "#" + Anchor;
    }

    /// <summary>
    /// v2.1 wiki links in Markdown prose (§3.1). Fenced blocks (any language), inline code spans and
    /// escaped <c>\[[</c> are ignored, exactly like <see cref="WorkspaceExplorerService.ExtractLinks"/>.
    /// At most <see cref="MaxLinksPerFile"/> links per document. Pure.
    /// </summary>
    public static class WikiLinkParser
    {
        public const int MaxLinksPerFile = 5_000;
        public const int MaxTargetLength = 512;

        private static readonly Regex WikiPattern = new(
            @"\[\[(?<inner>[^\[\]\r\n]{1," + (MaxTargetLength + 256) + @"})\]\]",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        /// <summary>Every wiki link of a Markdown document (line order).</summary>
        public static IReadOnlyList<WikiLink> Parse(string? text, int maxLinks = MaxLinksPerFile)
        {
            var result = new List<WikiLink>();
            if (string.IsNullOrEmpty(text) || maxLinks <= 0 || text.IndexOf("[[", StringComparison.Ordinal) < 0) return result;

            var lines = MarkdownFenceScanner.SplitLines(text);
            var insideFence = MarkdownFenceScanner.IsInsideFence(lines);
            for (var i = 0; i < lines.Length && result.Count < maxLinks; i++)
            {
                var line = lines[i];
                if (insideFence[i] || line.IndexOf("[[", StringComparison.Ordinal) < 0) continue;
                var masked = WorkspaceExplorerService.MaskInlineCode(line);
                try
                {
                    foreach (Match match in WikiPattern.Matches(masked))
                    {
                        if (result.Count >= maxLinks) break;
                        if (IsEscaped(masked, match.Index)) continue;
                        if (!TrySplit(match.Groups["inner"].Value, out var target, out var anchor, out var label)) continue;
                        result.Add(new WikiLink(i + 1, match.Index + 1, match.Length, target, anchor, label));
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    // Pathological line: skip it
                }
            }

            return result;
        }

        /// <summary>The wiki links of a document as <see cref="CrossFileLink"/>s (Syntax WikiLink, RawTarget <c>target#anchor</c>).</summary>
        public static IReadOnlyList<CrossFileLink> ToCrossFileLinks(string relativePath, IReadOnlyList<WikiLink> links)
        {
            var source = (relativePath ?? string.Empty).Replace('\\', '/');
            var result = new List<CrossFileLink>(links.Count);
            foreach (var link in links)
            {
                result.Add(new CrossFileLink(source, link.Line, link.Column + 2, link.RawTarget, CrossFileLinkSyntax.WikiLink)
                {
                    IsWikiLink = true,
                    Label = link.Label
                });
            }

            return result;
        }

        /// <summary>
        /// Splits <c>target#anchor|label</c>. False for blank targets without an anchor, overlong
        /// targets, or control characters.
        /// </summary>
        public static bool TrySplit(string? inner, out string target, out string? anchor, out string? label)
        {
            target = string.Empty;
            anchor = null;
            label = null;
            if (string.IsNullOrWhiteSpace(inner)) return false;

            var value = inner;
            var pipe = value.IndexOf('|');
            if (pipe >= 0)
            {
                var l = value.Substring(pipe + 1).Trim();
                label = l.Length == 0 ? null : l;
                value = value.Substring(0, pipe);
            }

            var hash = value.IndexOf('#');
            if (hash >= 0)
            {
                var a = value.Substring(hash + 1).Trim();
                anchor = a.Length == 0 ? null : a;
                value = value.Substring(0, hash);
            }

            target = value.Trim().Replace('\\', '/');
            if (target.Length == 0 && anchor == null) return false;
            if (target.Length > MaxTargetLength) return false;
            foreach (var c in target)
            {
                if (char.IsControl(c)) return false;
            }

            return true;
        }

        private static bool IsEscaped(string line, int index)
        {
            var backslashes = 0;
            for (var k = index - 1; k >= 0 && line[k] == '\\'; k--) backslashes++;
            return backslashes % 2 == 1;
        }
    }
}
