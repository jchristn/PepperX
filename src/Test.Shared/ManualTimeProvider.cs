namespace Test.Shared
{
    using System;
    using System.Threading;

    /// <summary>
    /// A <see cref="TimeProvider"/> whose time only moves when a test moves it. Thread-safe. Timers are not supported: code
    /// under test that needs a timer is driven by calling it directly.
    /// </summary>
    public sealed class ManualTimeProvider : TimeProvider
    {
        #region Private-Members

        private long _UtcTicks;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate at a start time.
        /// </summary>
        /// <param name="startUtc">Start time.</param>
        public ManualTimeProvider(DateTimeOffset startUtc)
        {
            _UtcTicks = startUtc.UtcTicks;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow()
        {
            return new DateTimeOffset(Interlocked.Read(ref _UtcTicks), TimeSpan.Zero);
        }

        /// <summary>
        /// Move time forward.
        /// </summary>
        /// <param name="by">How far. Not negative.</param>
        /// <exception cref="ArgumentOutOfRangeException">by is negative.</exception>
        public void Advance(TimeSpan by)
        {
            if (by < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(by));
            Interlocked.Add(ref _UtcTicks, by.Ticks);
        }

        #endregion
    }
}
