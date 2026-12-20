namespace PepperX.Core.Storage
{
    using System;

    /// <summary>
    /// Capacity of a storage volume as reported by a driver.
    /// </summary>
    public class StorageCapacity
    {
        #region Public-Members

        /// <summary>
        /// Total capacity in bytes. Zero when the driver cannot report it.
        /// </summary>
        public long TotalBytes
        {
            get
            {
                return _TotalBytes;
            }
        }

        /// <summary>
        /// Free capacity in bytes. Zero when the driver cannot report it.
        /// </summary>
        public long FreeBytes
        {
            get
            {
                return _FreeBytes;
            }
        }

        /// <summary>
        /// Bytes that the volumes have, before copies or parity are paid for.
        /// </summary>
        public long RawTotalBytes { get; set; } = 0;

        /// <summary>
        /// Bytes that are free on the volumes, before copies or parity are paid for.
        /// </summary>
        public long RawFreeBytes { get; set; } = 0;

        #endregion

        #region Private-Members

        private readonly long _TotalBytes;
        private readonly long _FreeBytes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a capacity report.
        /// </summary>
        /// <param name="totalBytes">Total capacity in bytes; zero or greater.</param>
        /// <param name="freeBytes">Free capacity in bytes; zero or greater.</param>
        /// <exception cref="ArgumentOutOfRangeException">A value is negative.</exception>
        public StorageCapacity(long totalBytes, long freeBytes)
        {
            if (totalBytes < 0) throw new ArgumentOutOfRangeException(nameof(totalBytes));
            if (freeBytes < 0) throw new ArgumentOutOfRangeException(nameof(freeBytes));
            _TotalBytes = totalBytes;
            _FreeBytes = freeBytes;
            RawTotalBytes = totalBytes;
            RawFreeBytes = freeBytes;
        }

        #endregion
    }
}
