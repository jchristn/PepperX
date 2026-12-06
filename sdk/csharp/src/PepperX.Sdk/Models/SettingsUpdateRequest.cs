namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A partial settings update for <c>PUT /v1.0/admin/settings</c>. Only the properties that are set are sent; the server
    /// saves the result to its settings file. Out-of-range values are refused with 400 naming the field.
    /// </summary>
    public class SettingsUpdateRequest
    {
        #region Public-Members

        /// <summary>Minimum log severity.</summary>
        public string? LogMinimumSeverity { get; set; } = null;

        /// <summary>Verify extent checksums on read.</summary>
        public bool? VerifyChecksumOnRead { get; set; } = null;

        /// <summary><c>Cluster</c> or <c>Local</c>.</summary>
        public string? DeleteCoordinationMode { get; set; } = null;

        /// <summary>Record request history.</summary>
        public bool? RequestHistoryEnabled { get; set; } = null;

        /// <summary>Days request history is kept.</summary>
        public int? RequestHistoryRetentionDays { get; set; } = null;

        /// <summary>Most request-body bytes captured per entry.</summary>
        public int? RequestHistoryMaxRequestBodyBytes { get; set; } = null;

        /// <summary>Most response-body bytes captured per entry.</summary>
        public int? RequestHistoryMaxResponseBodyBytes { get; set; } = null;

        /// <summary>Request history ring size in Memory mode, 0 to 1000000.</summary>
        public int? RequestHistoryMemoryMaxEntries { get; set; } = null;

        /// <summary>Mode for the next start. A switch carries a data-loss warning in the response.</summary>
        public ServerModeEnum? Mode { get; set; } = null;

        /// <summary>Memory limit in bytes: 0 (75% of available memory) or 16 MiB to 1 TiB.</summary>
        public long? MemoryMaxMemoryBytes { get; set; } = null;

        /// <summary>Eviction policy, for example <c>allkeys-lru</c>.</summary>
        public string? MemoryEvictionPolicy { get; set; } = null;

        /// <summary>Keys sampled per eviction decision, 1 to 64.</summary>
        public int? MemoryEvictionSampleSize { get; set; } = null;

        /// <summary>Milliseconds between active expiry passes, 10 to 10000.</summary>
        public int? MemoryActiveExpiryIntervalMs { get; set; } = null;

        /// <summary>Keys sampled per active expiry pass, 1 to 1000.</summary>
        public int? MemoryActiveExpirySampleSize { get; set; } = null;

        /// <summary>Largest single value in Memory mode, 1 KiB to 1 TiB.</summary>
        public long? MemoryMaxObjectBytes { get; set; } = null;

        /// <summary>Lock stripes, 64 to 65536 (next start).</summary>
        public int? MemoryLockStripes { get; set; } = null;

        /// <summary>Durable snapshot delay, 0 to 3600 seconds.</summary>
        public int? StructuredSnapshotDelaySeconds { get; set; } = null;

        /// <summary>Largest envelope write, 1 KiB to 1 GiB.</summary>
        public long? MaxStructuredWriteBytes { get; set; } = null;

        /// <summary>Most members rendered in one envelope read, 1 to 10000000.</summary>
        public int? MaxRenderMembers { get; set; } = null;

        /// <summary>Largest JSON document, 1 KiB to 1 GiB.</summary>
        public long? MaxJsonDocumentBytes { get; set; } = null;

        /// <summary>Exact vector search threshold, 0 to 1000000.</summary>
        public int? VectorExactScanThreshold { get; set; } = null;

        /// <summary>Keyspace notification flags, as in Redis <c>notify-keyspace-events</c>.</summary>
        public string? RespNotifyKeyspaceEvents { get; set; } = null;

        /// <summary>Most commands queued in one transaction, 1 to 1000000.</summary>
        public int? RespMaxTransactionCommands { get; set; } = null;

        /// <summary>Most pub/sub subscriptions per connection (next start).</summary>
        public int? RespMaxSubscriptionsPerConnection { get; set; } = null;

        /// <summary>Pub/sub output buffer per connection, 1 MiB to 1 GiB (next start).</summary>
        public long? RespPubSubOutputBufferBytes { get; set; } = null;

        /// <summary>Entries per stream node, 0 (no limit) to 1000000.</summary>
        public int? RespStreamNodeMaxEntries { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty update that changes nothing.
        /// </summary>
        public SettingsUpdateRequest()
        {
        }

        #endregion
    }
}
