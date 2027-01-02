using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MermaidDiagramApp.Services
{
    /// <summary>Which browser family <c>--renderer</c> asks for.</summary>
    public enum CliRendererKind { Auto, Chrome, Edge, None }

    /// <summary>
    /// Finds a local Chrome/Chromium/Edge for headless rendering (spec §6.2). Order: <c>--browser</c>,
    /// env <c>MERMAID_CLI_BROWSER</c>, then well-known per-OS locations / PATH names. Never downloads anything.
    /// </summary>
    public static class HeadlessBrowserLocator
    {
        public const string BrowserEnvironmentVariable = "MERMAID_CLI_BROWSER";

        public static bool TryParseRenderer(string? value, out CliRendererKind kind)
        {
            switch ((value ?? "auto").Trim().ToLowerInvariant())
            {
                case "auto": kind = CliRendererKind.Auto; return true;
                case "chrome": case "chromium": kind = CliRendererKind.Chrome; return true;
                case "edge": kind = CliRendererKind.Edge; return true;
                case "none": kind = CliRendererKind.None; return true;
                default: kind = CliRendererKind.Auto; return false;
            }
        }

        /// <summary>Candidate paths in search order (absolute paths or bare PATH names resolved by <paramref name="fileExists"/> via PATH).</summary>
        public static IReadOnlyList<string> Candidates(CliPlatform platform, CliRendererKind kind, Func<string, string?> env)
        {
            var chrome = new List<string>();
            var edge = new List<string>();
            switch (platform)
            {
                case CliPlatform.Windows:
                    foreach (var root in new[] { env("ProgramFiles"), env("ProgramFiles(x86)"), env("LOCALAPPDATA") }.Where(r => !string.IsNullOrWhiteSpace(r)))
                    {
                        chrome.Add(Path.Combine(root!, "Google", "Chrome", "Application", "chrome.exe"));
                        edge.Add(Path.Combine(root!, "Microsoft", "Edge", "Application", "msedge.exe"));
                    }
                    break;
                case CliPlatform.MacOS:
                    chrome.Add("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome");
                    chrome.Add("/Applications/Chromium.app/Contents/MacOS/Chromium");
                    edge.Add("/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge");
                    break;
                default:
                    chrome.AddRange(new[] { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser" });
                    edge.Add("microsoft-edge");
                    break;
            }

            return kind switch
            {
                CliRendererKind.Chrome => chrome,
                CliRendererKind.Edge => edge,
                CliRendererKind.None => Array.Empty<string>(),
                _ => chrome.Concat(edge).ToList()
            };
        }

        /// <summary>
        /// The browser to use, or null. <paramref name="explicitPath"/> (<c>--browser</c>) wins and must exist;
        /// then <see cref="BrowserEnvironmentVariable"/>; then <see cref="Candidates"/> (bare names looked up on PATH).
        /// </summary>
        public static string? Locate(string? explicitPath, CliRendererKind kind, CliPlatform platform, Func<string, string?> env, Func<string, bool> fileExists)
        {
            if (kind == CliRendererKind.None) return null;
            if (!string.IsNullOrWhiteSpace(explicitPath)) return fileExists(explicitPath) ? explicitPath : null;
            var fromEnv = env(BrowserEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(fromEnv) && fileExists(fromEnv)) return fromEnv;

            foreach (var candidate in Candidates(platform, kind, env))
            {
                if (Path.IsPathRooted(candidate))
                {
                    if (fileExists(candidate)) return candidate;
                    continue;
                }

                var found = FindOnPath(candidate, platform, env, fileExists);
                if (found != null) return found;
            }

            return null;
        }

        public static string? FindOnPath(string name, CliPlatform platform, Func<string, string?> env, Func<string, bool> fileExists)
        {
            var path = env("PATH");
            if (string.IsNullOrWhiteSpace(path)) return null;
            var separator = platform == CliPlatform.Windows ? ';' : ':';
            foreach (var folder in path.Split(separator, StringSplitOptions.RemoveEmptyEntries))
            {
                string full;
                try
                {
                    full = Path.Combine(folder.Trim(), name);
                }
                catch (ArgumentException)
                {
                    continue;
                }

                if (fileExists(full)) return full;
                if (platform == CliPlatform.Windows && fileExists(full + ".exe")) return full + ".exe";
            }

            return null;
        }
    }
}
