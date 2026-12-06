namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// The node's UTC wall clock, with millisecond precision for expiry (D17). This type is thread-safe.
    /// </summary>
    public sealed class SystemMemoryClock : IMemoryClock
    {
        #region Public-Members

        /// <summary>
        /// The shared instance.
        /// </summary>
        public static SystemMemoryClock Instance
        {
            get
            {
                return _Instance;
            }
        }

        /// <summary>
        /// The current UTC time.
        /// </summary>
        public DateTime UtcNow
        {
            get
            {
                return DateTime.UtcNow;
            }
        }

        /// <summary>
        /// The current UTC time in milliseconds since the Unix epoch.
        /// </summary>
        public long UnixTimeMilliseconds
        {
            get
            {
                return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
        }

        #endregion

        #region Private-Members

        private static readonly SystemMemoryClock _Instance = new SystemMemoryClock();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the system clock. Prefer <see cref="Instance"/>.
        /// </summary>
        public SystemMemoryClock()
        {
        }

        #endregion
    }
}
