using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// A small token bucket (System.Threading.RateLimiting is a NuGet package on .NET 8): refills at
    /// <c>ratePerSecond</c> up to <c>capacity</c>, starts full. The clock is injectable for tests.
    /// Not thread-safe (one bucket per connection, used by its receive loop).
    /// </summary>
    internal sealed class TokenBucket
    {
        private readonly double _ratePerSecond;
        private readonly double _capacity;
        private readonly Func<DateTimeOffset> _clock;
        private double _tokens;
        private DateTimeOffset _last;

        public TokenBucket(double ratePerSecond, double capacity, Func<DateTimeOffset>? clock = null)
        {
            if (!(ratePerSecond > 0) || double.IsInfinity(ratePerSecond)) throw new ArgumentOutOfRangeException(nameof(ratePerSecond));
            if (!(capacity >= 1) || double.IsInfinity(capacity)) throw new ArgumentOutOfRangeException(nameof(capacity));
            _ratePerSecond = ratePerSecond;
            _capacity = capacity;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _tokens = capacity;
            _last = _clock();
        }

        /// <summary>Tokens currently available (after refill).</summary>
        public double Available
        {
            get
            {
                Refill();
                return _tokens;
            }
        }

        /// <summary>Takes <paramref name="cost"/> tokens if available; otherwise takes nothing and returns false.</summary>
        public bool TryTake(double cost = 1)
        {
            if (!(cost >= 0)) return false;
            Refill();
            if (_tokens + 1e-9 < cost) return false;
            _tokens = System.Math.Max(0, _tokens - cost);
            return true;
        }

        private void Refill()
        {
            var now = _clock();
            var elapsed = (now - _last).TotalSeconds;
            _last = now;
            // A clock that goes backwards never mints tokens
            if (elapsed <= 0) return;
            _tokens = System.Math.Min(_capacity, _tokens + elapsed * _ratePerSecond);
        }
    }
}
