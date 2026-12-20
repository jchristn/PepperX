namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// A policy to create, or the fields of a policy to change. A field that is left out gets its default or stays as it is.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class ProtectionPolicyRequest
    {
        /// <summary>
        /// Name, 1 to 64 characters, unique. Required when creating.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Copies or erasure coding.
        /// </summary>
        public ProtectionSchemeEnum? Scheme { get; set; } = null;

        /// <summary>
        /// Copies, 1 to 8. Replication only.
        /// </summary>
        public int? Copies { get; set; } = null;

        /// <summary>
        /// Data shards, 2 to 16. Erasure coding only.
        /// </summary>
        public int? DataShards { get; set; } = null;

        /// <summary>
        /// Parity shards, 1 to 4: how many may be lost. Erasure coding only.
        /// </summary>
        public int? ParityShards { get; set; } = null;

        /// <summary>
        /// Shards that must be safe before a write succeeds.
        /// </summary>
        public int? MinWriteShards { get; set; } = null;

        /// <summary>
        /// What two shards of one extent never share.
        /// </summary>
        public FailureDomainLevelEnum? FailureDomainLevel { get; set; } = null;

        /// <summary>
        /// Length of a chunk, 65536 to 16777216.
        /// </summary>
        public int? ChunkBytes { get; set; } = null;

        /// <summary>
        /// Smaller objects are copied instead of coded; 0 turns that off, at most 1073741824. Erasure coding only.
        /// </summary>
        public long? SmallObjectReplicationBelowBytes { get; set; } = null;

        /// <summary>
        /// Whether containers without a policy of their own follow it.
        /// </summary>
        public bool? IsDefault { get; set; } = null;

        /// <summary>
        /// Also rewrite the extents that should follow it. Only when updating.
        /// </summary>
        public bool? Reprotect { get; set; } = null;
    }
}
