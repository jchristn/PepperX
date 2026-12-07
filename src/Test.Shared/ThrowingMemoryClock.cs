namespace Test.Shared
{
    using System;
    using System.Threading;
    using PepperX.Core.Memory;

    /// <summary>
    /// A system clock that throws while <see cref="Failing"/> is set, so a test can make a background pass fail.
    /// </summary>
    public sealed class ThrowingMemoryClock : IMemoryClock
    {
        #region Public-Members

        /// <summary>
        /// While true, every read throws <see cref="InvalidOperationException"/>.
        /// </summary>
        public bool Failing
        {
            get
            {
                return Volatile.Read(ref _Failing) != 0;
            }
            set
            {
                Volatile.Write(ref _Failing, value ? 1 : 0);
            }
        }

        /// <summary>
        /// Reads that threw.
        /// </summary>
        public long Failures
        {
            get
            {
                return Interlocked.Read(ref _Failures);
            }
        }

        /// <summary>
        /// Current UTC time.
        /// </summary>
        public DateTime UtcNow
        {
            get
            {
                ThrowIfFailing();
                return DateTime.UtcNow;
            }
        }

        /// <summary>
        /// Current Unix time in milliseconds.
        /// </summary>
        public long UnixTimeMilliseconds
        {
            get
            {
                ThrowIfFailing();
                return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
        }

        #endregion

        #region Private-Members

        private int _Failing = 0;
        private long _Failures = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a clock that does not fail.
        /// </summary>
        public ThrowingMemoryClock()
        {
        }

        #endregion

        #region Private-Methods

        private void ThrowIfFailing()
        {
            if (Volatile.Read(ref _Failing) == 0) return;
            Interlocked.Increment(ref _Failures);
            throw new InvalidOperationException("Clock failure injected by the test.");
        }

        #endregion
    }
}
