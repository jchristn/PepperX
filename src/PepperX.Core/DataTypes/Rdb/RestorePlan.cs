namespace PepperX.Core.DataTypes.Rdb
{
    /// <summary>
    /// What a validated <c>RESTORE</c> does (<see cref="RestoreRequest.Prepare"/>): the value to store, its absolute
    /// expiry, whether it expired already (then the key is only deleted, under <c>REPLACE</c>, and the reply is still
    /// <c>+OK</c>), and the access-time hints.
    /// </summary>
    public sealed class RestorePlan
    {
        #region Public-Members

        /// <summary>
        /// The decoded value.
        /// </summary>
        public RdbValue Value { get; set; } = new RdbValue();

        /// <summary>
        /// Absolute expiry, Unix milliseconds, or null for none.
        /// </summary>
        public long? ExpiresUnixMs { get; set; } = null;

        /// <summary>
        /// Whether the expiry is already past: the value is not stored, an existing key is deleted only under
        /// <c>REPLACE</c> (reported as <c>del</c>), and <c>expired_keys</c> is counted, as Redis does.
        /// </summary>
        public bool AlreadyExpired { get; set; } = false;

        /// <summary>
        /// <c>IDLETIME</c> seconds for the LRU clock, or null.
        /// </summary>
        public long? IdleTimeSeconds { get; set; } = null;

        /// <summary>
        /// <c>FREQ</c> for the LFU counter, or null.
        /// </summary>
        public int? Frequency { get; set; } = null;

        #endregion
    }
}
