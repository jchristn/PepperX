namespace PepperX.Core.Memory
{
    /// <summary>
    /// What one active expiry pass did.
    /// </summary>
    public sealed class MemoryActiveExpiryResult
    {
        #region Public-Members

        /// <summary>
        /// Sampling rounds over keys with an expiry.
        /// </summary>
        public int Rounds { get; set; } = 0;

        /// <summary>
        /// Keys sampled.
        /// </summary>
        public long Sampled { get; set; } = 0;

        /// <summary>
        /// Keys removed because they had expired.
        /// </summary>
        public long Expired { get; set; } = 0;

        /// <summary>
        /// Sampled keys passed over because their stripe was busy.
        /// </summary>
        public long Skipped { get; set; } = 0;

        /// <summary>
        /// Hash entries examined for field expiry.
        /// </summary>
        public long HashesSampled { get; set; } = 0;

        /// <summary>
        /// Hash fields removed because they had expired.
        /// </summary>
        public long FieldsExpired { get; set; } = 0;

        /// <summary>
        /// Set members removed because they had expired (D36).
        /// </summary>
        public long MembersExpired { get; set; } = 0;

        /// <summary>
        /// Keys removed because their last field or member expired.
        /// </summary>
        public long KeysRemovedByFields { get; set; } = 0;

        /// <summary>
        /// Wall time of the pass in milliseconds.
        /// </summary>
        public double ElapsedMs { get; set; } = 0;

        /// <summary>
        /// Whether the pass stopped because it used its time budget.
        /// </summary>
        public bool BudgetExhausted { get; set; } = false;

        #endregion
    }
}
