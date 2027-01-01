using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Remembers LAN co-edit and commentable-snapshot choices in the key/value settings store (§3.5.7):
    /// <c>CoEdit.DisplayName</c> (≤ 40), <c>CoEdit.Port</c> (47810; 0 or 1024–65535), <c>CoEdit.Bind</c>
    /// (<c>loopback</c> | <c>all</c> | an IPv4 literal; unknown → <c>loopback</c>), <c>CoEdit.DefaultRole</c>
    /// (<c>Editor</c> | <c>ReadOnlyViewer</c>), <c>CoEdit.LastJoinAddress</c> (≤ 200),
    /// <c>Snapshot.DefaultTheme</c> (<c>system</c> | <c>light</c> | <c>dark</c>), <c>Snapshot.IncludeSource</c>
    /// (true) and <c>Snapshot.LastAuthor</c> (≤ 80). Lenient reads (numbers come back as double),
    /// never throws, and never stores a secret of any kind.
    /// </summary>
    public sealed class CoEditSettingsService
    {
        public const string DisplayNameKey = "CoEdit.DisplayName";
        public const string PortKey = "CoEdit.Port";
        public const string BindKey = "CoEdit.Bind";
        public const string DefaultRoleKey = "CoEdit.DefaultRole";
        public const string LastJoinAddressKey = "CoEdit.LastJoinAddress";
        public const string SnapshotDefaultThemeKey = "Snapshot.DefaultTheme";
        public const string SnapshotIncludeSourceKey = "Snapshot.IncludeSource";
        public const string SnapshotLastAuthorKey = "Snapshot.LastAuthor";

        public const int DefaultPort = CoEditLimits.DefaultPort;
        public const string BindLoopback = "loopback";
        public const string BindAll = "all";
        public const string DefaultSnapshotTheme = "system";
        public const int MaxDisplayNameLength = CoEditLimits.MaxNameLength;
        public const int MaxJoinAddressLength = 200;
        public const int MaxAuthorLength = 80;

        private static readonly string[] SnapshotThemes = { "system", "light", "dark" };

        private readonly IKeyValueStore? _store;

        /// <summary>Uses the shared settings file in the local data folder.</summary>
        public CoEditSettingsService()
            : this(TryGetDefaultStore())
        {
        }

        /// <summary>Uses an explicit store (tests pass an in-memory one); null keeps nothing between launches.</summary>
        internal CoEditSettingsService(IKeyValueStore? store)
        {
            _store = store;
        }

        /// <summary>The saved display name, or empty (the UI then uses the Windows user's first name).</summary>
        public string LoadDisplayName() => CleanText(Read(DisplayNameKey) as string, MaxDisplayNameLength) ?? string.Empty;

        /// <summary>Saves the display name (control characters stripped, trimmed, ≤ 40 characters); blank clears it.</summary>
        public void SaveDisplayName(string? name) => Write(DisplayNameKey, CleanText(name, MaxDisplayNameLength, truncate: true) ?? string.Empty);

        /// <summary>The host port: 0 (any free port) or 1024–65535; anything else → 47810.</summary>
        public int LoadPort()
        {
            var value = Read(PortKey);
            double number;
            switch (value)
            {
                case double d: number = d; break;
                case int i: number = i; break;
                case long l: number = l; break;
                case string s when double.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed): number = parsed; break;
                default: return DefaultPort;
            }
            if (double.IsNaN(number) || number != System.Math.Floor(number)) return DefaultPort;
            return IsValidPort(number) ? (int)number : DefaultPort;
        }

        /// <summary>Saves the port when valid (0 or 1024–65535); others are ignored.</summary>
        public void SavePort(int port)
        {
            if (IsValidPort(port)) Write(PortKey, (double)port);
        }

        /// <summary>True for 0 or 1024–65535.</summary>
        public static bool IsValidPort(double port) => port == 0 || (port >= 1024 && port <= 65535);

        /// <summary>The bind choice: <c>loopback</c>, <c>all</c> or a dotted IPv4 literal; unknown → <c>loopback</c>.</summary>
        public string LoadBind()
        {
            var text = (Read(BindKey) as string)?.Trim();
            return NormalizeBind(text) ?? BindLoopback;
        }

        /// <summary>Saves the bind choice when valid.</summary>
        public void SaveBind(string? bind)
        {
            var normalized = NormalizeBind(bind?.Trim());
            if (normalized != null) Write(BindKey, normalized);
        }

        /// <summary>Maps a bind choice to an address: <c>all</c> → <see cref="IPAddress.Any"/>, an IPv4 literal → itself, otherwise loopback.</summary>
        public static IPAddress ResolveBindAddress(string? bind)
        {
            var normalized = NormalizeBind(bind?.Trim());
            if (normalized == BindAll) return IPAddress.Any;
            if (normalized != null && normalized != BindLoopback && IPAddress.TryParse(normalized, out var address)) return address;
            return IPAddress.Loopback;
        }

        /// <summary>Role for guests asking to edit: <see cref="CoEditRole.Editor"/> (default) or <see cref="CoEditRole.ReadOnlyViewer"/>.</summary>
        public CoEditRole LoadDefaultRole()
        {
            var text = (Read(DefaultRoleKey) as string)?.Trim();
            return string.Equals(text, nameof(CoEditRole.ReadOnlyViewer), StringComparison.OrdinalIgnoreCase)
                ? CoEditRole.ReadOnlyViewer
                : CoEditRole.Editor;
        }

        /// <summary>Saves the default guest role (<see cref="CoEditRole.Host"/> is ignored).</summary>
        public void SaveDefaultRole(CoEditRole role)
        {
            if (role is CoEditRole.Editor or CoEditRole.ReadOnlyViewer) Write(DefaultRoleKey, role.ToString());
        }

        /// <summary>The last address typed in Join (≤ 200 characters), or empty.</summary>
        public string LoadLastJoinAddress() => CleanText(Read(LastJoinAddressKey) as string, MaxJoinAddressLength) ?? string.Empty;

        /// <summary>Saves the last join address (trimmed; over 200 characters is ignored).</summary>
        public void SaveLastJoinAddress(string? address)
        {
            var cleaned = CleanText(address, MaxJoinAddressLength);
            if (cleaned != null || string.IsNullOrWhiteSpace(address)) Write(LastJoinAddressKey, cleaned ?? string.Empty);
        }

        /// <summary>Snapshot theme: <c>system</c> (default), <c>light</c> or <c>dark</c>.</summary>
        public string LoadSnapshotDefaultTheme()
        {
            var text = (Read(SnapshotDefaultThemeKey) as string)?.Trim();
            foreach (var theme in SnapshotThemes)
            {
                if (string.Equals(theme, text, StringComparison.OrdinalIgnoreCase)) return theme;
            }
            return DefaultSnapshotTheme;
        }

        /// <summary>Saves the snapshot theme when known.</summary>
        public void SaveSnapshotDefaultTheme(string? theme)
        {
            foreach (var known in SnapshotThemes)
            {
                if (string.Equals(known, theme?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    Write(SnapshotDefaultThemeKey, known);
                    return;
                }
            }
        }

        /// <summary>Whether snapshots include the diagram source (default true).</summary>
        public bool LoadSnapshotIncludeSource() => Read(SnapshotIncludeSourceKey) is bool b ? b : true;

        public void SaveSnapshotIncludeSource(bool include) => Write(SnapshotIncludeSourceKey, include);

        /// <summary>The last comment author name (≤ 80), or empty.</summary>
        public string LoadSnapshotLastAuthor() => CleanText(Read(SnapshotLastAuthorKey) as string, MaxAuthorLength) ?? string.Empty;

        /// <summary>Saves the comment author name (trimmed, truncated to 80).</summary>
        public void SaveSnapshotLastAuthor(string? author) => Write(SnapshotLastAuthorKey, CleanText(author, MaxAuthorLength, truncate: true) ?? string.Empty);

        private static string? NormalizeBind(string? bind)
        {
            if (string.IsNullOrEmpty(bind)) return null;
            if (bind.Equals(BindLoopback, StringComparison.OrdinalIgnoreCase)) return BindLoopback;
            if (bind.Equals(BindAll, StringComparison.OrdinalIgnoreCase)) return BindAll;
            var parts = bind.Split('.');
            if (parts.Length != 4) return null;
            foreach (var part in parts)
            {
                if (part.Length is < 1 or > 3) return null;
                foreach (var c in part)
                {
                    if (!char.IsAsciiDigit(c)) return null;
                }
            }
            return IPAddress.TryParse(bind, out var address) && address.AddressFamily == AddressFamily.InterNetwork
                ? address.ToString()
                : null;
        }

        private static string? CleanText(string? value, int maxLength, bool truncate = false)
        {
            if (value == null) return null;
            var builder = new System.Text.StringBuilder(value.Length);
            foreach (var c in value)
            {
                if (!char.IsControl(c)) builder.Append(c);
            }
            var cleaned = builder.ToString().Trim();
            if (cleaned.Length == 0) return null;
            if (cleaned.Length > maxLength)
            {
                if (!truncate) return null;
                cleaned = cleaned.Substring(0, maxLength).TrimEnd();
            }
            return cleaned;
        }

        private object? Read(string key)
        {
            if (_store == null) return null;
            try
            {
                return _store.TryGetValue(key, out var value) ? value : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to read {key}: {ex.Message}");
                return null;
            }
        }

        private void Write(string key, object value)
        {
            if (_store == null) return;
            try
            {
                _store.Set(key, value);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save {key}: {ex.Message}");
            }
        }

        private static IKeyValueStore? TryGetDefaultStore()
        {
            try
            {
                return PortableKeyValueStore.Instance;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Settings store unavailable: {ex.Message}");
                return null;
            }
        }
    }
}
