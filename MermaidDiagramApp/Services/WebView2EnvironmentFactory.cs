using System;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The single place that creates a <see cref="CoreWebView2Environment"/> (spec §6.1.3, C4).
    /// Every WebView2 in the app (preview, Theme Studio / secondary renderers, Zoom panel, offscreen export)
    /// shares one environment per process, created with <see cref="IAppStoragePaths.WebView2UserDataFolder"/>:
    /// null keeps WebView2's default folder (v1.8 behaviour: <c>&lt;exe&gt;.WebView2</c> unpackaged,
    /// <c>LocalState\EBWebView</c> packaged); the read-only-install fallback uses <c>&lt;DataRoot&gt;\WebView2</c>.
    /// Sharing one environment also satisfies WebView2's "same user data folder ⇒ same options" rule.
    /// One of the three WinRT/WebView2 seam files allowed under Services (G10).
    /// </summary>
    public static class WebView2EnvironmentFactory
    {
        private static readonly object Gate = new();
        private static Task<CoreWebView2Environment>? _cached;

        /// <summary>
        /// Returns the process-wide environment. A failed creation is not cached, so a later call
        /// (e.g. after the user installs the WebView2 runtime) can retry.
        /// </summary>
        public static Task<CoreWebView2Environment> CreateAsync()
        {
            lock (Gate)
            {
                if (_cached is { IsFaulted: false, IsCanceled: false })
                    return _cached;

                _cached = CreateCoreAsync();
                return _cached;
            }
        }

        /// <summary>The user data folder passed to WebView2 (null = WebView2 default). Logged once at startup.</summary>
        public static string? UserDataFolder => AppStoragePaths.Current.WebView2UserDataFolder;

        private static async Task<CoreWebView2Environment> CreateCoreAsync()
        {
            var userDataFolder = UserDataFolder;
            if (!string.IsNullOrEmpty(userDataFolder))
                AppStoragePaths.Current.EnsureFolder(userDataFolder);

            // (browserExecutableFolder, userDataFolder, options): null/empty = WebView2 defaults, as v1.8's CreateAsync().
            return await CoreWebView2Environment.CreateWithOptionsAsync(string.Empty, userDataFolder ?? string.Empty, null);
        }
    }
}
