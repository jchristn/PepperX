namespace PepperX.Core.FileState
{
    using System;

    /// <summary>
    /// An instance lease held in process memory by the Memory-mode state stores.
    /// </summary>
    internal sealed class FileStateInstanceLease
    {
        /// <summary>
        /// Lease duration, renewed from the time of each renewal.
        /// </summary>
        public TimeSpan Duration { get; }

        /// <summary>
        /// When the lease lapses without renewal.
        /// </summary>
        public DateTimeOffset ExpiresUtc { get; set; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="duration">Lease duration.</param>
        /// <param name="expiresUtc">Expiry.</param>
        public FileStateInstanceLease(TimeSpan duration, DateTimeOffset expiresUtc)
        {
            Duration = duration;
            ExpiresUtc = expiresUtc;
        }
    }
}
