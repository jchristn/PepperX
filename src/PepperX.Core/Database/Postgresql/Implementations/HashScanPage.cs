namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Envelopes;

    /// <summary>
    /// One page of a hash field scan (<see cref="PostgresqlHashMethods.ScanAsync"/>).
    /// </summary>
    public sealed class HashScanPage
    {
        #region Public-Members

        /// <summary>
        /// Live entries of the page, by scan hash then field.
        /// </summary>
        public List<HashFieldEntry> Entries { get; } = new List<HashFieldEntry>();

        /// <summary>
        /// The scan hash the next page starts at, or 0 when the scan is complete.
        /// </summary>
        public long NextHash { get; set; }

        #endregion
    }
}
