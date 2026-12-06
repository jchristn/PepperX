namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A live change to a Memory-mode node's limit, eviction policy, or sampling (<c>PUT /v1.0/admin/memory</c> or the
    /// WebSocket <c>MemoryUpdate</c> operation). Only the properties that are set are sent. A Durable node refuses it with
    /// <c>NotSupportedInMode</c>.
    /// </summary>
    public class MemoryUpdateRequest
    {
        #region Public-Members

        /// <summary>Memory limit in bytes: 0 (75% of available memory) or 16 MiB to 1 TiB.</summary>
        public long? MaxMemoryBytes { get; set; } = null;

        /// <summary>Eviction policy, for example <c>allkeys-lru</c>.</summary>
        public string? EvictionPolicy { get; set; } = null;

        /// <summary>Keys sampled per eviction decision, 1 to 64.</summary>
        public int? EvictionSampleSize { get; set; } = null;

        /// <summary>Milliseconds between active expiry passes, 10 to 10000.</summary>
        public int? ActiveExpiryIntervalMs { get; set; } = null;

        /// <summary>Keys sampled per active expiry pass, 1 to 1000.</summary>
        public int? ActiveExpirySampleSize { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty update that changes nothing.
        /// </summary>
        public MemoryUpdateRequest()
        {
        }

        #endregion
    }
}
