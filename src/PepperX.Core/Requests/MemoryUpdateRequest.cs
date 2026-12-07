namespace PepperX.Core.Requests
{
    /// <summary>
    /// Live change of a Memory-mode node's limit, eviction policy, and sampling (<c>PUT /v1.0/admin/memory</c>,
    /// the WebSocket <c>MemoryUpdate</c> operation). Every field is optional; the change applies at once, as
    /// <c>CONFIG SET</c> does, and is saved to the settings file so it survives a restart.
    /// </summary>
    public class MemoryUpdateRequest
    {
        #region Public-Members

        /// <summary>
        /// Memory limit in bytes: 0 (75% of available memory) or 16 MiB to 1 TiB.
        /// </summary>
        public long? MaxMemoryBytes { get; set; } = null;

        /// <summary>
        /// Eviction policy by its Redis name (<c>allkeys-lru</c>) or PascalCase name.
        /// </summary>
        public string? EvictionPolicy { get; set; } = null;

        /// <summary>
        /// Keys sampled per eviction (1 to 64).
        /// </summary>
        public int? EvictionSampleSize { get; set; } = null;

        /// <summary>
        /// Active expiry interval in milliseconds (10 to 10,000).
        /// </summary>
        public int? ActiveExpiryIntervalMs { get; set; } = null;

        /// <summary>
        /// Keys sampled per active expiry round (1 to 1,000).
        /// </summary>
        public int? ActiveExpirySampleSize { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public MemoryUpdateRequest()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The same change as a settings update.
        /// </summary>
        /// <returns>Settings update.</returns>
        public UpdateSettingsRequest ToSettingsUpdate()
        {
            return new UpdateSettingsRequest
            {
                MemoryMaxMemoryBytes = MaxMemoryBytes,
                MemoryEvictionPolicy = EvictionPolicy,
                MemoryEvictionSampleSize = EvictionSampleSize,
                MemoryActiveExpiryIntervalMs = ActiveExpiryIntervalMs,
                MemoryActiveExpirySampleSize = ActiveExpirySampleSize
            };
        }

        #endregion
    }
}
