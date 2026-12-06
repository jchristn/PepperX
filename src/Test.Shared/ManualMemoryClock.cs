namespace Test.Shared
{
    using System;
    using System.Threading;
    using PepperX.Core.Memory;

    /// <summary>
    /// A Memory-mode clock that only moves when a test moves it. Thread-safe.
    /// </summary>
    public sealed class ManualMemoryClock : IMemoryClock
    {
        #region Public-Members

        /// <summary>
        /// The current UTC time.
        /// </summary>
        public DateTime UtcNow
        {
            get
            {
                return new DateTime(Interlocked.Read(ref _Ticks), DateTimeKind.Utc);
            }
        }

        /// <summary>
        /// The current UTC time in milliseconds since the Unix epoch.
        /// </summary>
        public long UnixTimeMilliseconds
        {
            get
            {
                return new DateTimeOffset(UtcNow).ToUnixTimeMilliseconds();
            }
        }

        #endregion

        #region Private-Members

        private long _Ticks;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a clock at a starting time (default: now).
        /// </summary>
        /// <param name="startUtc">Starting UTC time, or null for now.</param>
        public ManualMemoryClock(DateTime? startUtc = null)
        {
            _Ticks = (startUtc ?? DateTime.UtcNow).Ticks;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Move the clock forward (or back, with a negative span).
        /// </summary>
        /// <param name="span">Amount.</param>
        public void Advance(TimeSpan span)
        {
            Interlocked.Add(ref _Ticks, span.Ticks);
        }

        /// <summary>
        /// Set the clock.
        /// </summary>
        /// <param name="utc">New UTC time.</param>
        public void Set(DateTime utc)
        {
            Interlocked.Exchange(ref _Ticks, utc.Ticks);
        }

        #endregion
    }
}
