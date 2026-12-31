using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Flags risky constructs in AI-proposed Mermaid code (spec §3.1.7): click callbacks, unsafe link
    /// targets, script-like text, renderer configuration overrides and very large diagrams. Warnings
    /// never block Apply. Pure; never throws.
    /// </summary>
    public static class AiOutputSafetyScanner
    {
        public const int MaxLines = 2000;
        public const int MaxNodes = 500;

        public const string VeryLargeWarning = "Very large diagram";

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
        private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

        /// <summary><c>click id call fn()</c>, or <c>click id fn</c> (a bare function name).</summary>
        private static readonly Regex ClickCallback = new(@"^\s*click\s+\S+\s+(?:call\b|(?!href\b)[A-Za-z_$][\w$.]*\s*(?:$|""|\())", Options, RegexTimeout);

        private static readonly Regex ClickTarget = new(@"^\s*click\s+\S+\s+(?:href\s+)?(?:""(?<url>[^""]*)""|(?<=href\s+)(?<url>[^\s""]+))", Options, RegexTimeout);
        private static readonly Regex HrefAttribute = new(@"\bhref\s*=\s*(?:""(?<url>[^""]*)""|'(?<url>[^']*)'|(?<url>[^\s>""']+))", Options, RegexTimeout);
        private static readonly Regex ScriptText = new(@"<\s*script|javascript\s*:|vbscript\s*:|\bon(?:error|load)\s*=", Options, RegexTimeout);
        private static readonly Regex RiskyConfigKey = new(@"\b(?:securityLevel|secure|dompurifyConfig|htmlLabels|themeCSS)\b|\bfontFamily\b.*\burl\s*\(", Options, RegexTimeout);
        private static readonly Regex InitStart = new(@"%%\s*\{\s*(?:init|initialize)\b", Options, RegexTimeout);
        private static readonly Regex NodeToken = new(@"(?:^\s*|(?:-->|---|==>|-\.->|-\.-|--[ox]|<-->|~~~|--\|[^|]*\|>?|==|->>|-->>|-x|--x|->)\s*(?:\|[^|]*\|\s*)?)(?<id>[A-Za-z_][\w]*)", RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

        private static readonly HashSet<string> NotNodes = new(StringComparer.OrdinalIgnoreCase)
        {
            "graph", "flowchart", "subgraph", "end", "classDef", "class", "style", "linkStyle", "click", "direction",
            "participant", "actor", "note", "loop", "alt", "else", "opt", "par", "and", "rect", "autonumber",
        };

        /// <summary>The warnings for <paramref name="code"/> (empty when it looks safe).</summary>
        public static IReadOnlyList<string> Scan(string? code)
        {
            var warnings = new List<string>();
            if (string.IsNullOrEmpty(code)) return warnings;

            var lines = code.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            try
            {
                ScanLines(lines, warnings);
                ScanConfiguration(lines, warnings);
                if (lines.Length > MaxLines || CountNodes(lines) > MaxNodes) warnings.Add(VeryLargeWarning);
            }
            catch (RegexMatchTimeoutException)
            {
                warnings.Add("The diagram couldn't be fully checked; review it carefully");
            }
            return warnings.Distinct().ToList();
        }

        private static void ScanLines(string[] lines, List<string> warnings)
        {
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var number = (i + 1).ToString(CultureInfo.InvariantCulture);

                if (ClickCallback.IsMatch(line))
                {
                    warnings.Add($"Runs a JavaScript callback when clicked (line {number})");
                }

                var targets = new List<string>();
                var click = ClickTarget.Match(line);
                if (click.Success) targets.Add(click.Groups["url"].Value);
                foreach (Match href in HrefAttribute.Matches(line)) targets.Add(href.Groups["url"].Value);
                if (targets.Any(t => !MermaidSourceEditService.IsAllowedLinkTarget(t)))
                {
                    warnings.Add($"Unsafe link target (line {number})");
                }

                if (ScriptText.IsMatch(line))
                {
                    warnings.Add($"Contains script-like text (line {number})");
                }
            }
        }

        /// <summary><c>%%{init}%%</c> directives (possibly multi-line) and front matter <c>config:</c> blocks that touch security or styling hooks.</summary>
        private static void ScanConfiguration(string[] lines, List<string> warnings)
        {
            for (var i = 0; i < lines.Length; i++)
            {
                if (!InitStart.IsMatch(lines[i])) continue;
                var end = i;
                while (end < lines.Length - 1 && !lines[end].Contains("}%%", StringComparison.Ordinal)) end++;
                for (var k = i; k <= end; k++)
                {
                    if (RiskyConfigKey.IsMatch(lines[k]))
                    {
                        warnings.Add($"Changes renderer configuration (line {(k + 1).ToString(CultureInfo.InvariantCulture)})");
                        break;
                    }
                }
                i = end;
            }

            var first = Array.FindIndex(lines, l => l.Trim().Length > 0);
            if (first < 0 || lines[first].Trim() != "---") return;
            var close = first + 1;
            while (close < lines.Length && lines[close].Trim() != "---") close++;
            var hasConfig = false;
            for (var k = first + 1; k < close && k < lines.Length; k++)
            {
                if (lines[k].TrimStart().StartsWith("config:", StringComparison.OrdinalIgnoreCase)) hasConfig = true;
                if (hasConfig && RiskyConfigKey.IsMatch(lines[k]))
                {
                    warnings.Add($"Changes renderer configuration (line {(k + 1).ToString(CultureInfo.InvariantCulture)})");
                    break;
                }
            }
        }

        /// <summary>Approximate distinct node ids: statement starts and arrow targets.</summary>
        private static int CountNodes(string[] lines)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                foreach (Match match in NodeToken.Matches(line))
                {
                    var id = match.Groups["id"].Value;
                    if (!NotNodes.Contains(id)) ids.Add(id);
                }
                if (ids.Count > MaxNodes) break;
            }
            return ids.Count;
        }
    }
}
