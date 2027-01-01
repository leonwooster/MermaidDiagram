using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Why a file named on the command line could not be accepted.
    /// </summary>
    public enum CommandLineFileErrorKind
    {
        NotFound,
        InvalidPath,
        UnsupportedType
    }

    /// <summary>
    /// A file argument that was rejected while parsing the command line.
    /// </summary>
    public sealed record CommandLineFileError(string Argument, string? FullPath, CommandLineFileErrorKind Kind)
    {
        /// <summary>
        /// User-facing description of the problem.
        /// </summary>
        public string Message => Kind switch
        {
            CommandLineFileErrorKind.NotFound =>
                $"'{DisplayName}' could not be found.\n{FullPath ?? Argument}",
            CommandLineFileErrorKind.UnsupportedType =>
                $"'{DisplayName}' is not a supported file type ({string.Join(", ", CommandLineFileArguments.AllSupportedSuffixes)}).",
            _ =>
                $"'{Argument}' is not a valid file path."
        };

        private string DisplayName
        {
            get
            {
                try
                {
                    var name = Path.GetFileName(FullPath ?? Argument);
                    return string.IsNullOrEmpty(name) ? Argument : name;
                }
                catch (ArgumentException)
                {
                    return Argument;
                }
            }
        }
    }

    /// <summary>
    /// Result of parsing startup / forwarded command-line arguments.
    /// </summary>
    public sealed class CommandLineParseResult
    {
        internal CommandLineParseResult(
            IReadOnlyList<string> filePaths,
            IReadOnlyList<CommandLineFileError> errors,
            IReadOnlyList<string> requestedPaths,
            IReadOnlyList<string> ignoredSwitches,
            bool newWindow)
        {
            FilePaths = filePaths;
            Errors = errors;
            RequestedPaths = requestedPaths;
            IgnoredSwitches = ignoredSwitches;
            NewWindow = newWindow;
        }

        public static CommandLineParseResult Empty { get; } = new(
            Array.Empty<string>(), Array.Empty<CommandLineFileError>(),
            Array.Empty<string>(), Array.Empty<string>(), false);

        /// <summary>
        /// Absolute, de-duplicated paths of existing, supported files, in argument order.
        /// </summary>
        public IReadOnlyList<string> FilePaths { get; }

        /// <summary>
        /// File arguments that were rejected (missing, invalid or unsupported).
        /// </summary>
        public IReadOnlyList<CommandLineFileError> Errors { get; }

        /// <summary>
        /// Every file the user asked for (resolved to an absolute path where possible), including
        /// rejected ones. This is what gets forwarded to an already-running instance so it can
        /// open the files and report problems itself.
        /// </summary>
        public IReadOnlyList<string> RequestedPaths { get; }

        /// <summary>
        /// Switches that were recognised as options but are not used by the app (e.g. -Embedding).
        /// </summary>
        public IReadOnlyList<string> IgnoredSwitches { get; }

        /// <summary>
        /// True when --new-window / -n was passed: do not forward to a running instance.
        /// </summary>
        public bool NewWindow { get; }

        public bool HasFileRequests => RequestedPaths.Count > 0;
    }

    /// <summary>
    /// Pure (no WinUI dependency) parsing of the file arguments passed to MermaidDiagramApp.exe,
    /// e.g. by Windows Explorer when a .md file is double-clicked: <c>MermaidDiagramApp.exe "C:\docs\a b.md"</c>.
    /// </summary>
    public static class CommandLineFileArguments
    {
        /// <summary>
        /// File extensions the app can open (v1.9 adds <c>.mermaid</c> and <c>.drawio</c>, C16).
        /// </summary>
        public static IReadOnlyList<string> SupportedExtensions { get; } = new[] { ".md", ".markdown", ".mmd", ".mmdx", ".mermaid", ".drawio" };

        /// <summary>
        /// Multi-part suffixes accepted by full-name match (they can't be Windows file-type associations:
        /// <c>.svg</c>/<c>.xml</c> alone are never claimed).
        /// </summary>
        public static IReadOnlyList<string> SupportedCompoundExtensions { get; } = new[] { ".drawio.svg", ".drawio.xml" };

        /// <summary>
        /// Files that are imported from draw.io into a new untitled tab instead of being opened (C16).
        /// </summary>
        public static IReadOnlyList<string> DrawioSuffixes { get; } = new[] { ".drawio", ".drawio.svg", ".drawio.xml" };

        /// <summary>
        /// Every accepted extension/suffix, for messages and pickers.
        /// </summary>
        public static IReadOnlyList<string> AllSupportedSuffixes { get; } = SupportedExtensions.Concat(SupportedCompoundExtensions).ToArray();

        /// <summary>
        /// True when <paramref name="path"/> has a supported extension or compound suffix (case-insensitive).
        /// </summary>
        public static bool IsSupportedFile(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            var name = FileNameOf(path);
            if (name.Length == 0)
            {
                return false;
            }

            if (SupportedCompoundExtensions.Any(s => HasSuffix(name, s)))
            {
                return true;
            }

            var dot = name.LastIndexOf('.');
            return dot >= 0 && SupportedExtensions.Contains(name.Substring(dot), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True for <c>.drawio</c>, <c>.drawio.svg</c> and <c>.drawio.xml</c> files (case-insensitive),
        /// which are imported rather than opened.
        /// </summary>
        public static bool IsDrawioFile(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            var name = FileNameOf(path);
            return DrawioSuffixes.Any(s => HasSuffix(name, s));
        }

        // Accepts both separator styles on every platform.
        private static string FileNameOf(string path)
        {
            var trimmed = path.Trim();
            var cut = trimmed.LastIndexOfAny(new[] { '/', '\\' });
            return cut >= 0 ? trimmed.Substring(cut + 1) : trimmed;
        }

        // The suffix must be preceded by a non-empty base name ("x.drawio.svg", not ".drawio.svg").
        private static bool HasSuffix(string name, string suffix) =>
            name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

        private static readonly string[] NewWindowSwitches = { "--new-window", "-n" };
        private static readonly string[] ExecutableExtensions = { ".exe", ".dll" };

        /// <summary>
        /// Parses an argument vector.
        /// </summary>
        /// <param name="args">Arguments, e.g. from <see cref="Environment.GetCommandLineArgs"/>.</param>
        /// <param name="currentDirectory">Directory used to resolve relative paths (normally <see cref="Environment.CurrentDirectory"/>).</param>
        /// <param name="skipFirstArgument">True when <paramref name="args"/>[0] is the program path (as with GetCommandLineArgs).</param>
        /// <param name="fileExists">Existence check; defaults to <see cref="File.Exists(string)"/>.</param>
        public static CommandLineParseResult Parse(
            IReadOnlyList<string>? args,
            string currentDirectory,
            bool skipFirstArgument = false,
            Func<string, bool>? fileExists = null)
        {
            if (args == null || args.Count == 0)
            {
                return CommandLineParseResult.Empty;
            }

            fileExists ??= File.Exists;

            var filePaths = new List<string>();
            var errors = new List<CommandLineFileError>();
            var requested = new List<string>();
            var ignoredSwitches = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var newWindow = false;
            var endOfOptions = false;

            for (int i = skipFirstArgument ? 1 : 0; i < args.Count; i++)
            {
                var arg = Unquote(args[i]);
                if (arg.Length == 0)
                {
                    continue;
                }

                if (!endOfOptions)
                {
                    if (arg == "--")
                    {
                        endOfOptions = true;
                        continue;
                    }

                    if (NewWindowSwitches.Contains(arg, StringComparer.OrdinalIgnoreCase))
                    {
                        newWindow = true;
                        continue;
                    }

                    // Options start with '-' (e.g. "-Embedding", "-ServerName:..." from COM/MSIX activation).
                    // A file whose name starts with '-' can still be opened after "--" or as ".\-name.md".
                    if (arg[0] == '-')
                    {
                        ignoredSwitches.Add(arg);
                        continue;
                    }
                }

                var path = FileUriToPath(arg);

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(Path.IsPathFullyQualified(path)
                        ? path
                        : Path.Combine(currentDirectory, path));
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    if (seen.Add(arg))
                    {
                        errors.Add(new CommandLineFileError(arg, null, CommandLineFileErrorKind.InvalidPath));
                        requested.Add(arg);
                    }
                    continue;
                }

                var extension = Path.GetExtension(fullPath);

                // The program itself (e.g. when a launcher passes the full command line) is never a document.
                if (ExecutableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!seen.Add(fullPath))
                {
                    continue;
                }

                requested.Add(fullPath);

                if (!IsSupportedFile(fullPath))
                {
                    errors.Add(new CommandLineFileError(arg, fullPath, CommandLineFileErrorKind.UnsupportedType));
                }
                else if (!fileExists(fullPath))
                {
                    errors.Add(new CommandLineFileError(arg, fullPath, CommandLineFileErrorKind.NotFound));
                }
                else
                {
                    filePaths.Add(fullPath);
                }
            }

            return new CommandLineParseResult(filePaths, errors, requested, ignoredSwitches, newWindow);
        }

        /// <summary>
        /// Parses a raw Windows command-line string (e.g. <c>LaunchActivatedEventArgs.Arguments</c>).
        /// </summary>
        public static CommandLineParseResult Parse(
            string? commandLine,
            string currentDirectory,
            bool skipFirstArgument = false,
            Func<string, bool>? fileExists = null)
        {
            return Parse(SplitCommandLine(commandLine), currentDirectory, skipFirstArgument, fileExists);
        }

        /// <summary>
        /// Parses paths forwarded from another instance. They are already absolute, so everything
        /// is treated as a file (no switch processing).
        /// </summary>
        public static CommandLineParseResult ParseForwardedPaths(IEnumerable<string> paths, string currentDirectory, Func<string, bool>? fileExists = null)
        {
            var args = new List<string> { "--" };
            args.AddRange(paths);
            return Parse(args, currentDirectory, skipFirstArgument: false, fileExists);
        }

        /// <summary>
        /// Splits a command line using the Windows (CommandLineToArgvW / MSVC) quoting rules:
        /// whitespace separates arguments, double quotes group, <c>""</c> inside quotes is a literal quote,
        /// and backslashes are literal unless they precede a double quote.
        /// </summary>
        public static IReadOnlyList<string> SplitCommandLine(string? commandLine)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(commandLine))
            {
                return result;
            }

            var current = new StringBuilder();
            var inQuotes = false;
            var hasToken = false;
            var i = 0;

            while (i < commandLine.Length)
            {
                var c = commandLine[i];

                if (c == '\\')
                {
                    int slashes = 0;
                    while (i < commandLine.Length && commandLine[i] == '\\')
                    {
                        slashes++;
                        i++;
                    }

                    if (i < commandLine.Length && commandLine[i] == '"')
                    {
                        // 2n backslashes + quote -> n backslashes, quote toggles;
                        // 2n+1 backslashes + quote -> n backslashes + literal quote.
                        current.Append('\\', slashes / 2);
                        if (slashes % 2 == 1)
                        {
                            current.Append('"');
                            i++;
                        }
                    }
                    else
                    {
                        current.Append('\\', slashes);
                    }
                    hasToken = true;
                    continue;
                }

                if (c == '"')
                {
                    if (inQuotes && i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                    {
                        current.Append('"');
                        i += 2;
                        continue;
                    }

                    inQuotes = !inQuotes;
                    hasToken = true;
                    i++;
                    continue;
                }

                if (!inQuotes && (c == ' ' || c == '\t' || c == '\r' || c == '\n'))
                {
                    if (hasToken)
                    {
                        result.Add(current.ToString());
                        current.Clear();
                        hasToken = false;
                    }
                    i++;
                    continue;
                }

                current.Append(c);
                hasToken = true;
                i++;
            }

            if (hasToken)
            {
                result.Add(current.ToString());
            }

            return result;
        }

        /// <summary>
        /// Builds a single user-facing message describing all rejected files.
        /// </summary>
        public static string FormatErrors(IEnumerable<string> messages)
        {
            var list = messages.Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
            if (list.Count == 0)
            {
                return string.Empty;
            }

            return list.Count == 1
                ? list[0]
                : "The following files could not be opened:\n\n" + string.Join("\n\n", list);
        }

        private static string Unquote(string? arg)
        {
            var value = (arg ?? string.Empty).Trim();
            // Some launchers pass the quotes through literally (e.g. "\"C:\a b.md\"").
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1].Trim();
            }
            return value;
        }

        private static string FileUriToPath(string arg)
        {
            if (arg.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(arg, UriKind.Absolute, out var uri)
                && uri.IsFile)
            {
                return uri.LocalPath;
            }
            return arg;
        }
    }
}
