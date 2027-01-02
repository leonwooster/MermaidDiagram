using System;
using System.Collections.Generic;
using System.IO;

namespace MermaidDiagramApp.Services
{
    /// <summary>Operating system family, used by <see cref="HeadlessBrowserLocator"/>.</summary>
    public enum CliPlatform { Windows, Linux, MacOS }

    /// <summary>
    /// Everything mermaid-diagram-cli touches outside pure code. <see cref="CreateDefault"/> wires the
    /// real machine; tests build one with an <see cref="InMemoryCliFileSystem"/>, a fake git runner and a
    /// fake process runner.
    /// </summary>
    public sealed class CliEnvironment
    {
        public ICliFileSystem FileSystem { get; init; } = PhysicalCliFileSystem.Instance;

        /// <summary>Full path of the working directory; relative arguments resolve against it.</summary>
        public string CurrentDirectory { get; init; } = Directory.GetCurrentDirectory();

        /// <summary>Folder holding <c>assets/mermaid.min.js</c> and <c>assets/mermaid-version.txt</c>.</summary>
        public string BaseDirectory { get; init; } = AppContext.BaseDirectory;

        public Func<string, string?> GetEnvironmentVariable { get; init; } = Environment.GetEnvironmentVariable;

        /// <summary>Null when git is not available at all.</summary>
        public IGitCommandRunner? GitRunner { get; init; }

        public IProcessRunner ProcessRunner { get; init; } = new SystemProcessRunner();

        public TimeProvider Clock { get; init; } = TimeProvider.System;

        public CliPlatform Platform { get; init; } = CurrentPlatform();

        public bool StdoutIsTerminal { get; init; }
        public bool StderrIsTerminal { get; init; }

        /// <summary>Folder for browser profiles and render pages (the OS temp folder by default).</summary>
        public string TempDirectory { get; init; } = DefaultTempDirectory();

        /// <summary>
        /// The CLI's only temp-folder source. The CLI never runs inside the app and can't link
        /// AppStoragePaths (C1), so this is the one allowlisted Path.GetTempPath( call outside it.
        /// </summary>
        public static string DefaultTempDirectory() => Path.GetTempPath();

        /// <summary>Resolves a user argument against <see cref="CurrentDirectory"/>.</summary>
        public string ResolvePath(string path) => Path.GetFullPath(Path.Combine(CurrentDirectory, path));

        public static CliEnvironment CreateDefault(string baseDirectory) => new()
        {
            BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory,
            CurrentDirectory = Directory.GetCurrentDirectory(),
            GitRunner = new ProcessGitCommandRunner(),
            StdoutIsTerminal = !Console.IsOutputRedirected,
            StderrIsTerminal = !Console.IsErrorRedirected
        };

        public static CliPlatform CurrentPlatform() =>
            OperatingSystem.IsWindows() ? CliPlatform.Windows : OperatingSystem.IsMacOS() ? CliPlatform.MacOS : CliPlatform.Linux;
    }
}
