namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// An expiration argument as the client gave it (<c>EX</c>, <c>PX</c>, <c>EXAT</c>, <c>PXAT</c>,
    /// <c>KEEPTTL</c>, <c>PERSIST</c>, or none). Relative forms stay relative until the engine applies its own
    /// clock (<see cref="TryGetUnixMs"/>), so Durable mode can use PostgreSQL's. The parsers have already
    /// applied each command's range checks (for example <c>SET ... EX 0</c> is refused). Immutable.
    /// </summary>
    public sealed class ExpirationSpec
    {
        #region Public-Members

        /// <summary>
        /// No expiration argument.
        /// </summary>
        public static readonly ExpirationSpec None = new ExpirationSpec(ExpirationKindEnum.None, 0);

        /// <summary>
        /// <c>KEEPTTL</c>.
        /// </summary>
        public static readonly ExpirationSpec KeepTtl = new ExpirationSpec(ExpirationKindEnum.KeepTtl, 0);

        /// <summary>
        /// <c>PERSIST</c>.
        /// </summary>
        public static readonly ExpirationSpec Persist = new ExpirationSpec(ExpirationKindEnum.Persist, 0);

        /// <summary>
        /// How the expiration was given.
        /// </summary>
        public ExpirationKindEnum Kind { get; }

        /// <summary>
        /// The number given (seconds, milliseconds, or a Unix time per <see cref="Kind"/>); 0 for the other kinds.
        /// </summary>
        public long Value { get; }

        /// <summary>
        /// Whether this sets a time (relative or absolute).
        /// </summary>
        public bool HasTime
        {
            get
            {
                return Kind == ExpirationKindEnum.Seconds || Kind == ExpirationKindEnum.Milliseconds
                    || Kind == ExpirationKindEnum.UnixSeconds || Kind == ExpirationKindEnum.UnixMilliseconds;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="value">Value for the time kinds.</param>
        public ExpirationSpec(ExpirationKindEnum kind, long value)
        {
            Kind = kind;
            Value = value;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The absolute expiry in Unix milliseconds, as Redis computes it: seconds are multiplied by 1,000 and
        /// relative times are added to now, refusing overflow (Redis then replies <c>ERR invalid expire time in
        /// '&lt;command&gt;' command</c>). The result may be at or before now, which deletes the key or field.
        /// </summary>
        /// <param name="nowUnixMs">The engine's now in Unix milliseconds.</param>
        /// <param name="unixMs">Absolute expiry.</param>
        /// <returns>False on overflow, or when the kind sets no time.</returns>
        public bool TryGetUnixMs(long nowUnixMs, out long unixMs)
        {
            unixMs = 0;
            long ms = Value;
            switch (Kind)
            {
                case ExpirationKindEnum.Seconds:
                case ExpirationKindEnum.UnixSeconds:
                    if (ms > Int64.MaxValue / 1000 || ms < Int64.MinValue / 1000) return false;
                    ms *= 1000;
                    break;
                case ExpirationKindEnum.Milliseconds:
                case ExpirationKindEnum.UnixMilliseconds:
                    break;
                default:
                    return false;
            }

            if (Kind == ExpirationKindEnum.Seconds || Kind == ExpirationKindEnum.Milliseconds)
            {
                if (ms > 0 && ms > Int64.MaxValue - nowUnixMs) return false;
                if (ms < 0 && ms < Int64.MinValue + nowUnixMs) return false;
                ms += nowUnixMs;
            }

            unixMs = ms;
            return true;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Kind + (HasTime ? " " + Value : "");
        }

        #endregion
    }
}
