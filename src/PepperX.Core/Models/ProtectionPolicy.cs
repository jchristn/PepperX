namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// How the extents of a container are kept safe.
    /// </summary>
    public class ProtectionPolicy
    {
        /// <summary>
        /// Identifier, prefix pol_. The one that exists from the start is pol_default.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Name, unique, 1 to 64 characters.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Copies, or data and parity shards.
        /// </summary>
        public ProtectionSchemeEnum Scheme { get; set; } = ProtectionSchemeEnum.Replication;

        /// <summary>
        /// Copies of each extent. Null with erasure coding.
        /// </summary>
        public int? Copies { get; set; } = null;

        /// <summary>
        /// Data shards of each extent. Null with replication.
        /// </summary>
        public int? DataShards { get; set; } = null;

        /// <summary>
        /// Parity shards of each extent. Null with replication.
        /// </summary>
        public int? ParityShards { get; set; } = null;

        /// <summary>
        /// Shards that must be safe before a write is acknowledged.
        /// </summary>
        public int MinWriteShards { get; set; } = 1;

        /// <summary>
        /// What two shards of an extent never share.
        /// </summary>
        public FailureDomainLevelEnum FailureDomainLevel { get; set; } = FailureDomainLevelEnum.Host;

        /// <summary>
        /// Bytes with a checksum of their own.
        /// </summary>
        public int ChunkBytes { get; set; } = 1048576;

        /// <summary>
        /// With erasure coding, extents smaller than this are kept as copies. Null with replication.
        /// </summary>
        public long? SmallObjectReplicationBelowBytes { get; set; } = null;

        /// <summary>
        /// Whether containers without a policy of their own use it.
        /// </summary>
        public bool IsDefault { get; set; } = false;

        /// <summary>
        /// Whether the storage nodes of now can hold all its shards.
        /// </summary>
        public bool IsSatisfiable { get; set; } = true;

        /// <summary>
        /// Bytes stored for each byte of data.
        /// </summary>
        public double StorageOverhead { get; set; } = 1;

        /// <summary>
        /// Containers that name it.
        /// </summary>
        public long ContainerCount { get; set; } = 0;

        /// <summary>
        /// Extents written with it.
        /// </summary>
        public long ExtentCount { get; set; } = 0;

        /// <summary>
        /// Bytes of those extents, before copies and parity.
        /// </summary>
        public long ExtentBytes { get; set; } = 0;

        /// <summary>
        /// Extents that should follow this policy and are still stored another way. Re-protecting brings it to 0.
        /// </summary>
        public long OutdatedExtentCount { get; set; } = 0;

        /// <summary>
        /// The job that rewrites existing extents with it.
        /// </summary>
        public string? ReprotectJobId { get; set; } = null;

        /// <summary>
        /// When it was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When it last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
