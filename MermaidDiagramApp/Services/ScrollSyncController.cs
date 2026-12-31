using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>Which pane drove a synchronized scroll.</summary>
    public enum ScrollSyncSource
    {
        None,
        Editor,
        Preview
    }

    /// <summary>
    /// Decides whether a scroll in one pane may be mirrored to the other. Scrolling the preview
    /// from the editor makes the preview report a scroll back (and vice versa); without
    /// suppression the two panes would keep nudging each other. After a pane drives a sync, the
    /// opposite pane's scroll events are ignored for <see cref="Cooldown"/>. The clock is
    /// injectable so the timing is deterministic in tests.
    /// </summary>
    public sealed class ScrollSyncController
    {
        /// <summary>Long enough to swallow the echo of a programmatic scroll, short enough to feel instant.</summary>
        public static readonly TimeSpan DefaultCooldown = TimeSpan.FromMilliseconds(150);

        private readonly Func<DateTimeOffset> _clock;
        private DateTimeOffset _lastSyncAt = DateTimeOffset.MinValue;

        public ScrollSyncController(bool isEnabled = true, TimeSpan? cooldown = null, Func<DateTimeOffset>? clock = null)
        {
            var window = cooldown ?? DefaultCooldown;
            if (window < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(cooldown));

            IsEnabled = isEnabled;
            Cooldown = window;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>Synchronized scrolling on/off (View &gt; Sync Scroll).</summary>
        public bool IsEnabled { get; private set; }

        public TimeSpan Cooldown { get; }

        /// <summary>The pane that drove the most recent sync, or None.</summary>
        public ScrollSyncSource LastSource { get; private set; } = ScrollSyncSource.None;

        /// <summary>
        /// True when <paramref name="source"/> may drive a sync now; the caller then scrolls the
        /// other pane. False when disabled, for <see cref="ScrollSyncSource.None"/>, or while the
        /// opposite pane's sync is still within the cooldown (the event is that sync's echo).
        /// </summary>
        public bool TryBeginSync(ScrollSyncSource source)
        {
            if (!IsEnabled || source == ScrollSyncSource.None) return false;

            var now = _clock();
            if (LastSource != ScrollSyncSource.None
                && LastSource != source
                && now - _lastSyncAt < Cooldown)
            {
                return false;
            }

            LastSource = source;
            _lastSyncAt = now;
            return true;
        }

        /// <summary>True while scroll events from <paramref name="source"/> are being ignored.</summary>
        public bool IsSuppressed(ScrollSyncSource source)
        {
            if (!IsEnabled || source == ScrollSyncSource.None) return true;
            return LastSource != ScrollSyncSource.None
                && LastSource != source
                && _clock() - _lastSyncAt < Cooldown;
        }

        /// <summary>Turns syncing on/off. Either way any pending suppression is cleared.</summary>
        public void SetEnabled(bool enabled)
        {
            IsEnabled = enabled;
            Reset();
        }

        /// <summary>Forgets the last sync (e.g. after switching tabs).</summary>
        public void Reset()
        {
            LastSource = ScrollSyncSource.None;
            _lastSyncAt = DateTimeOffset.MinValue;
        }
    }
}
