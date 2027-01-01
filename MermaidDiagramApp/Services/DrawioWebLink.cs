using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// "Open in draw.io (web)" links (spec §5.2, T20): <c>https://app.diagrams.net/#R&lt;compressed XML&gt;</c>, the
    /// compressed-URL form (raw deflate + base64, as draw.io's <c>Graph.compress</c>) in the fragment, so the diagram
    /// never reaches a server. Payloads over 32 KB return null (the caller copies the XML to the clipboard and opens
    /// <see cref="BaseUri"/>). <see cref="IsAllowed"/> is the only gate for launching web URIs from the draw.io flows.
    /// </summary>
    internal static class DrawioWebLink
    {
        public const string Host = "app.diagrams.net";

        /// <summary>Largest compressed payload (characters of the base64 text) put in a link.</summary>
        public const int MaxPayloadChars = 32 * 1024;

        public const string ClipboardMessage = "Diagram copied. In draw.io choose Extras ▸ Edit Diagram and paste.";

        public static readonly Uri BaseUri = new("https://app.diagrams.net/");

        /// <summary>"Get draw.io" page (allowed by <see cref="IsAllowedInfoLink"/> only).</summary>
        public static readonly Uri DownloadPageUri = new("https://www.drawio.com/");

        /// <summary>The <c>#R</c> link for <paramref name="xml"/>, or null when empty or the compressed payload exceeds <see cref="MaxPayloadChars"/>.</summary>
        public static Uri? Build(string? xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return null;
            string compressed;
            try
            {
                compressed = DrawioCompression.Compress(xml);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return null;
            }
            if (compressed.Length == 0 || compressed.Length > MaxPayloadChars) return null;
            return new Uri(BaseUri.AbsoluteUri + "#R" + Uri.EscapeDataString(compressed));
        }

        /// <summary>The compressed payload of a link built by <see cref="Build"/> (null for other URIs).</summary>
        public static string? PayloadOf(Uri? uri)
        {
            if (!IsAllowed(uri)) return null;
            var fragment = uri!.Fragment;
            return fragment.StartsWith("#R", StringComparison.Ordinal) ? Uri.UnescapeDataString(fragment.Substring(2)) : null;
        }

        /// <summary>True only for absolute <c>https://app.diagrams.net</c> URIs (default port, no user info).</summary>
        public static bool IsAllowed(Uri? uri) => IsHttpsHost(uri, Host);

        /// <summary>True only for <c>https://www.drawio.com</c> (the "Get draw.io" button).</summary>
        public static bool IsAllowedInfoLink(Uri? uri) => IsHttpsHost(uri, "www.drawio.com");

        private static bool IsHttpsHost(Uri? uri, string host) =>
            uri != null && uri.IsAbsoluteUri
            && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.IdnHost, host, StringComparison.OrdinalIgnoreCase)
            && uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.UserInfo);
    }
}
