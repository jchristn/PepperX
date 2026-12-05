namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// The expiry a write should give the object it creates. Immutable once constructed; safe to share
    /// across threads.
    /// </summary>
    public sealed class ObjectExpiry
    {
        #region Public-Members

        /// <summary>
        /// Expiry mode.
        /// </summary>
        public ExpiryModeEnum Mode { get; }

        /// <summary>
        /// Absolute UTC expiry. Set only when <see cref="Mode"/> is <see cref="ExpiryModeEnum.At"/>; null
        /// otherwise.
        /// </summary>
        public DateTime? ExpiresUtc { get; }

        /// <summary>
        /// Apply the container default time-to-live, if any. This is what a write gets when it does not
        /// specify an expiry.
        /// </summary>
        public static ObjectExpiry Default { get; } = new ObjectExpiry(ExpiryModeEnum.Default, null);

        /// <summary>
        /// The object never expires, regardless of the container default.
        /// </summary>
        public static ObjectExpiry Never { get; } = new ObjectExpiry(ExpiryModeEnum.None, null);

        /// <summary>
        /// Keep the expiry of the object being replaced (Redis <c>KEEPTTL</c>).
        /// </summary>
        public static ObjectExpiry Keep { get; } = new ObjectExpiry(ExpiryModeEnum.Keep, null);

        #endregion

        #region Constructors-and-Factories

        private ObjectExpiry(ExpiryModeEnum mode, DateTime? expiresUtc)
        {
            Mode = mode;
            ExpiresUtc = expiresUtc;
        }

        /// <summary>
        /// An expiry at an absolute UTC timestamp. A timestamp with unspecified kind is treated as UTC; a
        /// local timestamp is converted.
        /// </summary>
        /// <param name="expiresUtc">Expiry timestamp.</param>
        /// <returns>The expiry.</returns>
        public static ObjectExpiry At(DateTime expiresUtc)
        {
            return new ObjectExpiry(ExpiryModeEnum.At, ToUtc(expiresUtc));
        }

        /// <summary>
        /// An expiry a number of seconds from now (node clock).
        /// </summary>
        /// <param name="seconds">Time-to-live in seconds. Must be greater than zero.</param>
        /// <returns>The expiry.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="seconds"/> is zero or negative, or too large.</exception>
        public static ObjectExpiry FromTtlSeconds(long seconds)
        {
            if (seconds <= 0) throw new ArgumentOutOfRangeException(nameof(seconds), "Time-to-live must be greater than zero seconds.");
            return At(AddSeconds(DateTime.UtcNow, seconds));
        }

        /// <summary>
        /// Build an expiry from the optional fields carried by a write request. An explicit
        /// <paramref name="noExpiry"/> wins; otherwise an absolute timestamp wins over a time-to-live; with
        /// none set the container default applies.
        /// </summary>
        /// <param name="ttlSeconds">Time-to-live in seconds, or null.</param>
        /// <param name="expiresUtc">Absolute UTC expiry, or null.</param>
        /// <param name="noExpiry">When true, the object never expires.</param>
        /// <returns>The expiry.</returns>
        /// <exception cref="ArgumentException">More than one of the fields is set, or a value is out of range.</exception>
        public static ObjectExpiry FromRequest(long? ttlSeconds, DateTime? expiresUtc, bool noExpiry)
        {
            int set = (ttlSeconds.HasValue ? 1 : 0) + (expiresUtc.HasValue ? 1 : 0) + (noExpiry ? 1 : 0);
            if (set > 1) throw new ArgumentException("Specify at most one of TtlSeconds, ExpiresUtc, and NoExpiry.");
            if (noExpiry) return Never;
            if (expiresUtc.HasValue) return At(expiresUtc.Value);
            if (ttlSeconds.HasValue)
            {
                if (ttlSeconds.Value <= 0) throw new ArgumentException("TtlSeconds must be greater than zero.");
                return FromTtlSeconds(ttlSeconds.Value);
            }
            return Default;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Normalize a timestamp to UTC. Unspecified kind is treated as UTC.
        /// </summary>
        /// <param name="value">Timestamp.</param>
        /// <returns>The UTC timestamp.</returns>
        public static DateTime ToUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc) return value;
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        /// <summary>
        /// Add seconds to a timestamp, clamping at <see cref="DateTime.MaxValue"/> rather than overflowing.
        /// </summary>
        /// <param name="start">Start timestamp.</param>
        /// <param name="seconds">Seconds to add; may be negative.</param>
        /// <returns>The resulting UTC timestamp.</returns>
        public static DateTime AddSeconds(DateTime start, long seconds)
        {
            return AddMilliseconds(start, seconds > Int64.MaxValue / 1000 ? Int64.MaxValue : (seconds < Int64.MinValue / 1000 ? Int64.MinValue : seconds * 1000));
        }

        /// <summary>
        /// Add milliseconds to a timestamp, clamping at <see cref="DateTime.MinValue"/> and
        /// <see cref="DateTime.MaxValue"/> rather than overflowing.
        /// </summary>
        /// <param name="start">Start timestamp.</param>
        /// <param name="milliseconds">Milliseconds to add; may be negative.</param>
        /// <returns>The resulting UTC timestamp.</returns>
        public static DateTime AddMilliseconds(DateTime start, long milliseconds)
        {
            DateTime utc = ToUtc(start);
            double maxForward = (DateTime.MaxValue - utc).TotalMilliseconds;
            double maxBackward = (utc - DateTime.MinValue).TotalMilliseconds;
            if (milliseconds >= maxForward) return DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
            if (-(double)milliseconds >= maxBackward) return DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);
            return utc.AddTicks(milliseconds * TimeSpan.TicksPerMillisecond);
        }

        #endregion
    }
}
