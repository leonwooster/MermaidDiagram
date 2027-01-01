using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Pure validation of an <see cref="AiProviderConfig"/> (spec §3.1.3). Keyed providers need https
    /// (http only to loopback); Ollama and LM Studio may use http to loopback or a private LAN host (with a
    /// warning); a public LM Studio host needs https and gets a warning; Offline must be exactly
    /// <c>builtin://offline</c>.
    /// Numbers are clamped on use, so they are never errors.
    /// </summary>
    public static class AiEndpointValidator
    {
        public const int MaxEndpointLength = 2048;
        public const int MaxModelLength = 128;

        /// <summary>Error for an Offline config whose endpoint isn't exactly <c>builtin://offline</c>.</summary>
        public const string OfflineEndpointMessage = "The Offline provider's endpoint must be builtin://offline";

        private static readonly Regex ModelPattern = new(@"^[A-Za-z0-9._:/@-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static AiConfigValidation Validate(AiProviderConfig? config)
        {
            var warnings = new List<string>();
            if (config == null) return Fail("No AI provider is configured.", warnings);

            var endpointError = ValidateEndpoint(config.Kind, config.Endpoint, warnings);
            if (endpointError != null) return Fail(endpointError, warnings);

            var modelError = ValidateModel(config.Model);
            if (modelError != null) return Fail(modelError, warnings);

            return new AiConfigValidation(true, null, warnings);
        }

        /// <summary>Returns the inline error for <paramref name="model"/>, or null when it is valid.</summary>
        public static string? ValidateModel(string? model)
        {
            if (string.IsNullOrWhiteSpace(model)) return "Enter a model name.";
            if (model.Length > MaxModelLength) return $"The model name is too long (max {MaxModelLength} characters).";
            if (!ModelPattern.IsMatch(model)) return "The model name can only contain letters, digits and . _ : / @ -";
            return null;
        }

        /// <summary>Returns the inline error for the endpoint (null when valid) and adds warnings.</summary>
        public static string? ValidateEndpoint(AiProviderKind kind, string? endpoint, List<string> warnings)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return "Enter the endpoint URL.";
            if (kind == AiProviderKind.Offline)
            {
                // The built-in rules never touch the network; only the exact marker endpoint is valid.
                return string.Equals(endpoint, AiProviderDefaults.OfflineEndpoint, StringComparison.Ordinal)
                    ? null
                    : OfflineEndpointMessage;
            }
            if (endpoint.Length > MaxEndpointLength) return $"The endpoint is too long (max {MaxEndpointLength} characters).";
            foreach (var ch in endpoint)
            {
                if (char.IsWhiteSpace(ch) || char.IsControl(ch)) return "The endpoint can't contain spaces or control characters.";
            }

            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) return "The endpoint must be an absolute URL, e.g. https://api.example.com";
            var scheme = uri.Scheme.ToLowerInvariant();
            if (scheme != Uri.UriSchemeHttp && scheme != Uri.UriSchemeHttps) return "The endpoint must start with https:// or http://";
            if (!string.IsNullOrEmpty(uri.UserInfo) || endpoint.Contains('@', StringComparison.Ordinal) && HasUserInfo(endpoint))
                return "Don't put a user name or password in the endpoint URL.";
            if (!string.IsNullOrEmpty(uri.Query) || endpoint.Contains('?', StringComparison.Ordinal)) return "The endpoint can't contain a query string.";
            if (!string.IsNullOrEmpty(uri.Fragment) || endpoint.Contains('#', StringComparison.Ordinal)) return "The endpoint can't contain a fragment (#).";
            if (string.IsNullOrEmpty(uri.Host)) return "The endpoint needs a host name.";

            var host = uri.Host.ToLowerInvariant();
            var loopback = IsLoopbackHost(host);

            if (AiProviderDefaults.RequiresApiKey(kind))
            {
                if (scheme == Uri.UriSchemeHttp && !loopback)
                    return "Use https for this provider (http is allowed only for localhost proxies).";
                var defaultHost = AiProviderDefaults.GetDefaultHost(kind);
                if (!string.Equals(host, defaultHost, StringComparison.OrdinalIgnoreCase))
                    warnings.Add($"Your API key will be sent to {host}");
                return null;
            }

            // Ollama and LM Studio (keyless local servers)
            if (scheme == Uri.UriSchemeHttp && !loopback)
            {
                if (IsPrivateLanHost(host))
                {
                    warnings.Add($"Diagram text is sent unencrypted to {host}");
                    return null;
                }
                return kind == AiProviderKind.LmStudio
                    ? "Use https for non-local LM Studio servers."
                    : "Use https for non-local Ollama servers.";
            }
            if (kind == AiProviderKind.LmStudio && !loopback && !IsPrivateLanHost(host))
            {
                warnings.Add($"Diagram text is sent to {host}, which isn't on this PC or your local network");
            }
            return null;
        }

        /// <summary>True for <c>localhost</c>, <c>127.0.0.0/8</c> and <c>::1</c>.</summary>
        public static bool IsLoopbackHost(string? host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            var h = host.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
            if (h == "localhost" || h.EndsWith(".localhost", StringComparison.Ordinal)) return true;
            if (IPAddress.TryParse(h, out var ip))
            {
                if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                return IPAddress.IsLoopback(ip);
            }
            return false;
        }

        /// <summary>True for <c>10/8</c>, <c>172.16/12</c>, <c>192.168/16</c> and <c>*.local</c> hosts.</summary>
        public static bool IsPrivateLanHost(string? host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            var h = host.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
            if (h.EndsWith(".local", StringComparison.Ordinal) && h.Length > ".local".Length) return true;
            if (!IPAddress.TryParse(h, out var ip)) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168);
        }

        private static bool HasUserInfo(string endpoint)
        {
            var schemeEnd = endpoint.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd < 0) return false;
            var rest = endpoint.Substring(schemeEnd + 3);
            var slash = rest.IndexOf('/');
            var authority = slash >= 0 ? rest.Substring(0, slash) : rest;
            return authority.Contains('@', StringComparison.Ordinal);
        }

        private static AiConfigValidation Fail(string error, List<string> warnings) => new(false, error, warnings);
    }
}
