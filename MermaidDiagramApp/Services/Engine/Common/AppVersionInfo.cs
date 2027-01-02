using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// v2.1 E2 edge cut: the running assembly's version without linking <c>AppUpdateService</c>
    /// (which pulls the key/value store and storage paths into the CLI closure).
    /// In the app this reads the app assembly; in the CLI it reads <c>mermaid-diagram-cli</c>.
    /// </summary>
    public static class AppVersionInfo
    {
        /// <summary>Used when the assembly carries the SDK default 1.0.0.0 (keep in sync with the app version).</summary>
        public const string FallbackVersion = "2.1.0";

        public static string GetInstalledVersion()
        {
            try
            {
                var version = typeof(AppVersionInfo).Assembly.GetName().Version;
                // 1.0.0.0 is the SDK default for a project without a <Version>: treat it as unknown
                if (version != null && (version.Major > 1 || version.Minor > 0 || version.Build > 0))
                {
                    return $"{version.Major}.{version.Minor}.{System.Math.Max(0, version.Build)}";
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Could not read the app version: {ex.Message}");
            }

            return FallbackVersion;
        }
    }
}
