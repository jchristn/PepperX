namespace PepperX.Warden.Core.Models
{
    using System;

    /// <summary>
    /// A named lease (W14.3): which replica runs a singleton job, until when.
    /// </summary>
    public class Lease
    {
        /// <summary>
        /// Lease name, such as <c>prune</c>.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Holder: the replica's ID.
        /// </summary>
        public string Holder { get; set; } = String.Empty;

        /// <summary>
        /// Expiry (UTC). After it, another replica may take the lease.
        /// </summary>
        public DateTime ExpiresUtc { get; set; }

        /// <summary>
        /// When the row was first written (UTC). Renewals by the same holder keep it.
        /// </summary>
        public DateTime CreatedUtc { get; set; }

        /// <summary>
        /// When the row was last taken or renewed (UTC).
        /// </summary>
        public DateTime LastUpdateUtc { get; set; }
    }
}
