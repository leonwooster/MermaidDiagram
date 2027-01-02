using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>Result of <see cref="PublishTargetValidator.ValidateProfile"/>: the first error, warnings and the normalized profile.</summary>
    public sealed record PublishValidationResult(bool IsValid, string? Error, IReadOnlyList<string> Warnings, PublishTargetProfile? Normalized);

    /// <summary>
    /// Pure validation of publish target profiles (spec §3.4.3): names, https base URLs with SSRF host
    /// rules (loopback, link-local / cloud metadata, unspecified, multicast, IPv4-mapped forms and
    /// non-canonical numeric hosts such as <c>2130706433</c> or <c>0x7f000001</c> are refused; private
    /// LAN hosts are allowed with a warning for Confluence Server/DC and GitHub Enterprise only),
    /// Confluence page ids (also extracted from page URLs), e-mail, <c>owner/repo</c>, PR numbers, image
    /// URL templates, Notion page ids (canonicalized to <c>8-4-4-4-12</c>), marker/profile ids and size
    /// limits. Error texts are user-facing. Never throws.
    /// </summary>
    public static class PublishTargetValidator
    {
        public const int MaxNameLength = 60;
        public const int MaxUrlLength = 2048;
        public const int MaxSourceChars = 190_000;
        public const int MaxGitHubBodyChars = 65_536;
        public const int MaxSvgBytes = 5 * 1024 * 1024;
        public const int MarkerIdLength = 12;

        /// <summary>Default GitHub REST API base.</summary>
        public const string DefaultGitHubApiBase = "https://api.github.com";

        /// <summary>Fixed Notion API base (no override, C27).</summary>
        public const string NotionApiBase = "https://api.notion.com/v1";

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
        private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;

        private static readonly Regex PageIdPattern = new(@"^\d{1,20}$", Options, RegexTimeout);
        private static readonly Regex PageIdInPath = new(@"/pages/(\d{1,20})(?:[/?#]|$)", Options, RegexTimeout);
        private static readonly Regex PageIdInQuery = new(@"[?&]pageId=(\d{1,20})(?:[&#]|$)", Options | RegexOptions.IgnoreCase, RegexTimeout);
        private static readonly Regex EmailPattern = new(@"^[^@\s]{1,64}@[^@\s]{1,255}$", Options, RegexTimeout);
        private static readonly Regex RepositoryPattern = new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$", Options, RegexTimeout);
        private static readonly Regex NotionHex = new(@"^[0-9a-fA-F]{32}$", Options, RegexTimeout);
        private static readonly Regex NotionDashed = new(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", Options, RegexTimeout);
        private static readonly Regex NotionTrailingId = new(@"([0-9a-fA-F]{32}|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})$", Options, RegexTimeout);
        private static readonly Regex IssueKeyPattern = new(@"^[A-Z][A-Z0-9_]{1,9}-\d{1,9}$", Options, RegexTimeout);
        private static readonly Regex MarkerIdPattern = new(@"^[a-z0-9]{12}$", Options, RegexTimeout);
        private static readonly Regex ProfileIdPattern = new(@"^p-[a-z0-9]{6,12}$", Options, RegexTimeout);
        private static readonly Regex NumericLabel = new(@"^(?:0[xX][0-9a-fA-F]*|[0-9]+)$", Options, RegexTimeout);

        private const string Alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

        // Host names that resolve to cloud metadata services.
        private static readonly string[] MetadataHosts = { "metadata.google.internal", "metadata", "instance-data", "metadata.azure.internal" };

        #region Profile

        /// <summary>
        /// Validates every field the provider needs and returns the normalized profile (trimmed names,
        /// trailing <c>/</c> removed, ids extracted from URLs, GitHub base defaulted). Never throws.
        /// </summary>
        public static PublishValidationResult ValidateProfile(PublishTargetProfile? profile, IEnumerable<PublishTargetProfile>? otherProfiles = null)
        {
            var warnings = new List<string>();
            try
            {
                if (profile == null) return Fail("No publish target is selected.", warnings);
                if (!Enum.IsDefined(profile.Provider)) return Fail("Unknown publish provider.", warnings);
                if (!IsValidProfileId(profile.Id)) return Fail("The publish target has an invalid id.", warnings);

                var others = (otherProfiles ?? Enumerable.Empty<PublishTargetProfile>())
                    .Where(p => p != null && !string.Equals(p.Id, profile.Id, StringComparison.Ordinal))
                    .Select(p => p.Name);
                var nameError = ValidateName(profile.Name, others);
                if (nameError != null) return Fail(nameError, warnings);

                var normalized = profile with { Name = profile.Name.Trim() };
                switch (profile.Provider)
                {
                    case PublishProviderKind.ConfluenceCloud:
                    case PublishProviderKind.ConfluenceServer:
                    {
                        var urlError = ValidateBaseUrl(profile.BaseUrl, profile.Provider, warnings, out var baseUrl);
                        if (urlError != null) return Fail(urlError, warnings);
                        if (!TryExtractConfluencePageId(profile.PageId, out var pageId))
                            return Fail("Enter the Confluence page id (digits) or paste the page URL.", warnings);
                        string? email = null;
                        if (profile.Provider == PublishProviderKind.ConfluenceCloud)
                        {
                            var emailError = ValidateEmail(profile.Email);
                            if (emailError != null) return Fail(emailError, warnings);
                            email = profile.Email!.Trim();
                        }
                        if (!Enum.IsDefined(profile.AttachmentFormat)) return Fail("Unknown attachment format.", warnings);
                        normalized = normalized with { BaseUrl = baseUrl, PageId = pageId, Email = email ?? NullIfBlank(profile.Email) };
                        break;
                    }
                    case PublishProviderKind.GitHubPullRequest:
                    {
                        var urlError = ValidateBaseUrl(profile.BaseUrl, profile.Provider, warnings, out var baseUrl);
                        if (urlError != null) return Fail(urlError, warnings);
                        var repoError = ValidateRepository(profile.Repository);
                        if (repoError != null) return Fail(repoError, warnings);
                        var prError = ValidatePullRequestNumber(profile.PullRequestNumber);
                        if (prError != null) return Fail(prError, warnings);
                        string? template = null;
                        if (!string.IsNullOrWhiteSpace(profile.ImageUrlTemplate))
                        {
                            var templateError = ValidateImageUrlTemplate(profile.ImageUrlTemplate, warnings);
                            if (templateError != null) return Fail(templateError, warnings);
                            template = profile.ImageUrlTemplate.Trim();
                        }
                        normalized = normalized with { BaseUrl = baseUrl, Repository = profile.Repository!.Trim(), ImageUrlTemplate = template };
                        break;
                    }
                    case PublishProviderKind.JiraCloud:
                    {
                        var urlError = ValidateBaseUrl(profile.BaseUrl, profile.Provider, warnings, out var baseUrl);
                        if (urlError != null) return Fail(urlError, warnings);
                        if (!TryNormalizeIssueKey(profile.IssueKey, out var issueKey))
                            return Fail("Enter the Jira issue key, for example ARCH-42.", warnings);
                        var emailError = ValidateEmail(profile.Email);
                        if (emailError != null) return Fail(emailError, warnings);
                        if (!Enum.IsDefined(profile.JiraTarget)) return Fail("Unknown Jira target.", warnings);
                        if (!Enum.IsDefined(profile.AttachmentFormat)) return Fail("Unknown attachment format.", warnings);
                        normalized = normalized with { BaseUrl = baseUrl, IssueKey = issueKey, Email = profile.Email!.Trim(), PageId = null };
                        break;
                    }
                    case PublishProviderKind.Notion:
                    {
                        if (!TryNormalizeNotionPageId(profile.PageId, out var notionId))
                            return Fail("Enter the Notion page id (32 hex characters) or paste the page URL.", warnings);
                        normalized = normalized with { PageId = notionId, BaseUrl = null };
                        break;
                    }
                }
                return new PublishValidationResult(true, null, warnings, normalized);
            }
            catch (Exception)
            {
                return Fail("The publish target couldn't be validated.", warnings);
            }
        }

        private static PublishValidationResult Fail(string error, List<string> warnings) => new(false, error, warnings, null);

        private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        /// <summary>v2.1: a Jira issue key such as <c>ARCH-42</c> (trimmed, upper-cased; <c>^[A-Z][A-Z0-9_]{1,9}-\d{1,9}$</c>).</summary>
        public static bool TryNormalizeIssueKey(string? value, out string issueKey)
        {
            issueKey = string.Empty;
            if (string.IsNullOrWhiteSpace(value)) return false;
            var candidate = value.Trim().ToUpperInvariant();
            try
            {
                if (!IssueKeyPattern.IsMatch(candidate)) return false;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
            issueKey = candidate;
            return true;
        }

        /// <summary>1–60 characters, no control characters, unique (case-insensitive) among <paramref name="otherNames"/>.</summary>
        public static string? ValidateName(string? name, IEnumerable<string?>? otherNames = null)
        {
            var trimmed = name?.Trim() ?? string.Empty;
            if (trimmed.Length == 0) return "Enter a name for this target.";
            if (trimmed.Length > MaxNameLength) return $"The name is too long (max {MaxNameLength} characters).";
            if (trimmed.Any(char.IsControl)) return "The name can't contain control characters.";
            if (otherNames != null && otherNames.Any(o => o != null && string.Equals(o.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
                return "Another target already uses this name.";
            return null;
        }

        #endregion

        #region URLs and hosts

        /// <summary>
        /// Validates a provider base URL (Confluence / GitHub; Notion has a fixed base and ignores it).
        /// GitHub defaults to <see cref="DefaultGitHubApiBase"/> when empty. <paramref name="normalized"/>
        /// is the URL without trailing slashes.
        /// </summary>
        public static string? ValidateBaseUrl(string? url, PublishProviderKind kind, List<string> warnings, out string normalized)
        {
            normalized = string.Empty;
            if (kind == PublishProviderKind.Notion)
            {
                normalized = NotionApiBase;
                return null;
            }
            if (kind == PublishProviderKind.GitHubPullRequest && string.IsNullOrWhiteSpace(url)) url = DefaultGitHubApiBase;

            var allowPrivate = kind is PublishProviderKind.ConfluenceServer or PublishProviderKind.GitHubPullRequest;
            var error = ValidateHttpsUrl(url, allowPrivate, warnings, out var uri, out normalized);
            if (error != null) return error;

            var host = uri!.IdnHost.ToLowerInvariant();
            if (kind == PublishProviderKind.JiraCloud)
            {
                // v2.1: Jira Cloud needs a real host name (no IP literals; loopback/private ranges are refused above)
                if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || IPAddress.TryParse(host.Trim('[', ']'), out _))
                    return "Use the Jira site's host name (for example https://example.atlassian.net), not an IP address.";
                if (!host.EndsWith(".atlassian.net", StringComparison.Ordinal))
                    warnings.Add($"Jira Cloud sites usually end with .atlassian.net; your token will be sent to {host}.");
            }
            if (kind == PublishProviderKind.ConfluenceCloud && !host.EndsWith(".atlassian.net", StringComparison.Ordinal))
                warnings.Add($"Confluence Cloud sites usually end with .atlassian.net; your token will be sent to {host}.");
            if (kind == PublishProviderKind.GitHubPullRequest && host != "api.github.com")
                warnings.Add($"Your GitHub token will be sent to {host} (GitHub Enterprise).");
            return null;
        }

        /// <summary>Validates an image URL template: an https URL (same host rules) containing <c>{file}</c>.</summary>
        public static string? ValidateImageUrlTemplate(string? template, List<string> warnings)
        {
            if (string.IsNullOrWhiteSpace(template)) return "Enter the image URL template.";
            var trimmed = template.Trim();
            if (!trimmed.Contains("{file}", StringComparison.Ordinal)) return "The image URL template must contain {file}.";
            // Validate with a placeholder file name so the braces don't upset the URL parser.
            var probe = trimmed.Replace("{file}", "file", StringComparison.Ordinal);
            var error = ValidateHttpsUrl(probe, allowPrivate: true, warnings, out _, out _, allowQuery: true);
            return error == null ? null : "Image URL template: " + error;
        }

        /// <summary>
        /// Shared https URL check: absolute https, no userinfo / query / fragment / whitespace / control
        /// characters, ≤ 2048 characters, and a host that passes <see cref="CheckHost"/>.
        /// </summary>
        public static string? ValidateHttpsUrl(string? url, bool allowPrivate, List<string> warnings, out Uri? uri, out string normalized, bool allowQuery = false)
        {
            uri = null;
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(url)) return "Enter the base URL.";
            var text = url.Trim();
            if (text.Length > MaxUrlLength) return $"The URL is too long (max {MaxUrlLength} characters).";
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch) || char.IsControl(ch)) return "The URL can't contain spaces or control characters.";
            }
            if (!text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    ? "Use https:// (plain http would send your token unencrypted)."
                    : "The URL must be an absolute https:// URL.";

            var authority = RawAuthority(text);
            if (authority.Contains('@', StringComparison.Ordinal)) return "Don't put a user name or password in the URL.";
            if (!allowQuery && text.Contains('?', StringComparison.Ordinal)) return "The URL can't contain a query string.";
            if (text.Contains('#', StringComparison.Ordinal)) return "The URL can't contain a fragment (#).";
            if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps)
                return "The URL must be an absolute https:// URL.";
            if (!string.IsNullOrEmpty(parsed.UserInfo)) return "Don't put a user name or password in the URL.";
            if (string.IsNullOrEmpty(parsed.Host)) return "The URL needs a host name.";

            var rawHost = RawHost(authority);
            var hostError = CheckHost(rawHost, parsed.Host, allowPrivate, warnings);
            if (hostError != null) return hostError;

            uri = parsed;
            normalized = text.TrimEnd('/');
            return null;
        }

        /// <summary>
        /// Host rules (C27): refuses non-canonical numeric hosts, loopback, link-local / metadata,
        /// unspecified (<c>0.0.0.0</c>, <c>::</c>), broadcast, multicast and IPv4-mapped forms of those;
        /// private LAN hosts are an error unless <paramref name="allowPrivate"/> (then a warning).
        /// <paramref name="rawHost"/> is the host exactly as typed; <paramref name="parsedHost"/> is
        /// <see cref="Uri.Host"/>.
        /// </summary>
        public static string? CheckHost(string rawHost, string parsedHost, bool allowPrivate, List<string> warnings)
        {
            if (IsNonCanonicalNumericHost(rawHost)) return "Use a normal host name or dotted IP address (numeric shortcuts aren't allowed).";

            var host = parsedHost.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0) return "The URL needs a host name.";
            if (AiEndpointValidator.IsLoopbackHost(host)) return "Local addresses (localhost, 127.x, ::1) can't be publish targets.";
            if (MetadataHosts.Contains(host, StringComparer.Ordinal)) return "Cloud metadata addresses can't be publish targets.";

            if (IPAddress.TryParse(host, out var ip))
            {
                if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                if (IPAddress.IsLoopback(ip)) return "Local addresses (localhost, 127.x, ::1) can't be publish targets.";
                if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return "0.0.0.0 and :: aren't valid publish targets.";
                if (ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    var b = ip.GetAddressBytes();
                    if (b[0] == 0) return "0.0.0.0 and :: aren't valid publish targets.";
                    if (b[0] == 169 && b[1] == 254) return "Link-local and cloud metadata addresses (169.254.x.x) can't be publish targets.";
                    if (b[0] >= 224) return "Multicast and broadcast addresses can't be publish targets.";
                    if (IsPrivateIPv4(b)) return PrivateHost(host, allowPrivate, warnings);
                }
                else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    if (ip.IsIPv6LinkLocal) return "Link-local addresses (fe80::/10) can't be publish targets.";
                    if (ip.IsIPv6Multicast) return "Multicast addresses can't be publish targets.";
                    var b = ip.GetAddressBytes();
                    if (IsEmbeddedIPv4Compatible(b)) return "IPv4-compatible IPv6 addresses can't be publish targets.";
                    if (ip.IsIPv6SiteLocal || (b[0] & 0xFE) == 0xFC) return PrivateHost(host, allowPrivate, warnings);
                }
                return null;
            }

            if (AiEndpointValidator.IsPrivateLanHost(host) || host.EndsWith(".internal", StringComparison.Ordinal) || host.EndsWith(".lan", StringComparison.Ordinal) || !host.Contains('.'))
                return PrivateHost(host, allowPrivate, warnings);
            return null;
        }

        private static string? PrivateHost(string host, bool allowPrivate, List<string> warnings)
        {
            if (!allowPrivate) return "Private network addresses are only allowed for Confluence Server/Data Center and GitHub Enterprise.";
            warnings.Add($"{host} is an internal server; your token will be sent to it.");
            return null;
        }

        private static bool IsPrivateIPv4(byte[] b) =>
            b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);

        // ::a.b.c.d (deprecated IPv4-compatible form, except :: and ::1 handled earlier).
        private static bool IsEmbeddedIPv4Compatible(byte[] b)
        {
            for (var i = 0; i < 12; i++)
            {
                if (b[i] != 0) return false;
            }
            return true;
        }

        /// <summary>
        /// True for hosts made only of numeric labels that are not a canonical dotted quad: single
        /// integers (<c>2130706433</c>), hex (<c>0x7f000001</c>), octal/leading-zero labels
        /// (<c>0177.0.0.1</c>) and short forms (<c>127.1</c>). Browsers and some HTTP stacks turn these
        /// into IP addresses, so they could hide a blocked host.
        /// </summary>
        public static bool IsNonCanonicalNumericHost(string? rawHost)
        {
            if (string.IsNullOrEmpty(rawHost)) return false;
            var host = rawHost.TrimEnd('.');
            if (host.StartsWith("[", StringComparison.Ordinal)) return false; // IPv6 literal
            var labels = host.Split('.');
            if (labels.Length == 0 || labels.Any(l => l.Length == 0)) return false;
            if (!labels.All(l => NumericLabel.IsMatch(l))) return false;
            if (labels.Length != 4) return true;
            foreach (var label in labels)
            {
                if (label.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return true;
                if (label.Length > 1 && label[0] == '0') return true;
                if (label.Length > 3 || int.Parse(label, CultureInfo.InvariantCulture) > 255) return true;
            }
            return false;
        }

        /// <summary>The authority (<c>user@host:port</c>) exactly as typed.</summary>
        private static string RawAuthority(string url)
        {
            var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
            var rest = schemeEnd >= 0 ? url.Substring(schemeEnd + 3) : url;
            var end = rest.IndexOfAny(new[] { '/', '?', '#', '\\' });
            return end >= 0 ? rest.Substring(0, end) : rest;
        }

        /// <summary>The host of a raw authority without userinfo and port.</summary>
        private static string RawHost(string authority)
        {
            var at = authority.LastIndexOf('@');
            var hostPort = at >= 0 ? authority.Substring(at + 1) : authority;
            if (hostPort.StartsWith("[", StringComparison.Ordinal))
            {
                var close = hostPort.IndexOf(']');
                return close > 0 ? hostPort.Substring(0, close + 1) : hostPort;
            }
            var colon = hostPort.IndexOf(':');
            return colon >= 0 ? hostPort.Substring(0, colon) : hostPort;
        }

        #endregion

        #region Ids and fields

        /// <summary>Accepts digits, or a page URL (<c>…/pages/12345/…</c>, <c>…pageId=12345</c>) and extracts the id.</summary>
        public static bool TryExtractConfluencePageId(string? input, out string pageId)
        {
            pageId = string.Empty;
            if (string.IsNullOrWhiteSpace(input)) return false;
            var text = input.Trim();
            if (text.Length > MaxUrlLength) return false;
            try
            {
                if (PageIdPattern.IsMatch(text))
                {
                    pageId = text;
                    return true;
                }
                var match = PageIdInQuery.Match(text);
                if (!match.Success) match = PageIdInPath.Match(text);
                if (!match.Success) return false;
                pageId = match.Groups[1].Value;
                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        /// <summary>Returns the inline e-mail error, or null.</summary>
        public static string? ValidateEmail(string? email)
        {
            if (string.IsNullOrWhiteSpace(email)) return "Enter the e-mail address of your Atlassian account.";
            return EmailPattern.IsMatch(email.Trim()) ? null : "That doesn't look like an e-mail address.";
        }

        /// <summary>Returns the inline <c>owner/repo</c> error, or null.</summary>
        public static string? ValidateRepository(string? repository)
        {
            if (string.IsNullOrWhiteSpace(repository)) return "Enter the repository as owner/repo.";
            var text = repository.Trim();
            if (!RepositoryPattern.IsMatch(text)) return "Enter the repository as owner/repo (letters, digits, - . _).";
            var name = text.Substring(text.IndexOf('/') + 1);
            if (name == "." || name == "..") return "That isn't a valid repository name.";
            if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) return "Leave out the .git suffix.";
            return null;
        }

        /// <summary>Returns the inline PR-number error (1–2,147,483,647), or null.</summary>
        public static string? ValidatePullRequestNumber(int? number) =>
            number is >= 1 ? null : "Enter the pull request number (1 or higher).";

        /// <summary>Accepts 32 hex characters (with or without dashes) or a notion.so / notion.site URL; returns the canonical 8-4-4-4-12 lower-case id.</summary>
        public static bool TryNormalizeNotionPageId(string? input, out string canonical)
        {
            canonical = string.Empty;
            if (string.IsNullOrWhiteSpace(input)) return false;
            var text = input.Trim();
            if (text.Length > MaxUrlLength) return false;
            try
            {
                string? hex = null;
                if (NotionHex.IsMatch(text) || NotionDashed.IsMatch(text))
                {
                    hex = text.Replace("-", string.Empty, StringComparison.Ordinal);
                }
                else if (Uri.TryCreate(text, UriKind.Absolute, out var uri)
                         && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                         && IsNotionHost(uri.Host))
                {
                    var segment = uri.AbsolutePath.TrimEnd('/');
                    segment = segment.Substring(segment.LastIndexOf('/') + 1);
                    var match = NotionTrailingId.Match(segment);
                    if (match.Success) hex = match.Groups[1].Value.Replace("-", string.Empty, StringComparison.Ordinal);
                }
                if (hex == null || hex.Length != 32) return false;
                hex = hex.ToLowerInvariant();
                canonical = $"{hex.Substring(0, 8)}-{hex.Substring(8, 4)}-{hex.Substring(12, 4)}-{hex.Substring(16, 4)}-{hex.Substring(20, 12)}";
                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        private static bool IsNotionHost(string host)
        {
            var h = host.ToLowerInvariant();
            return h == "notion.so" || h.EndsWith(".notion.so", StringComparison.Ordinal)
                || h == "notion.site" || h.EndsWith(".notion.site", StringComparison.Ordinal);
        }

        /// <summary>True for <c>^[a-z0-9]{12}$</c>.</summary>
        public static bool IsValidMarkerId(string? id) => id != null && MarkerIdPattern.IsMatch(id);

        /// <summary>True for <c>^p-[a-z0-9]{6,12}$</c>.</summary>
        public static bool IsValidProfileId(string? id) => id != null && ProfileIdPattern.IsMatch(id);

        /// <summary>A new random marker id (12 chars of a–z0–9, <see cref="RandomNumberGenerator"/>).</summary>
        public static string NewMarkerId() => RandomId(MarkerIdLength);

        /// <summary>A new random profile id (<c>p-</c> + 8 chars).</summary>
        public static string NewProfileId() => "p-" + RandomId(8);

        private static string RandomId(int length)
        {
            var builder = new StringBuilder(length);
            for (var i = 0; i < length; i++) builder.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
            return builder.ToString();
        }

        /// <summary>Returns the error for an empty or over-long (&gt; 190,000 chars) diagram source, or null.</summary>
        public static string? ValidateSource(string? source)
        {
            if (string.IsNullOrWhiteSpace(source)) return "The diagram is empty.";
            if (source.Length > MaxSourceChars) return $"The diagram source is too long to publish (max 190,000 characters).";
            return null;
        }

        #endregion
    }
}
