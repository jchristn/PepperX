namespace PepperX.StorageNode.Core.Models
{
    using System;
    using System.IO;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// What is known about a shard before its body is written. It is the first part of the shard file.
    /// </summary>
    public class ShardHead
    {
        /// <summary>
        /// Extent identifier.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Container of the extent, or the name of a group of system extents.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Position of the shard in its extent.
        /// </summary>
        public int ShardIndex { get; set; } = 0;

        /// <summary>
        /// Number of shards of the extent when this one was written.
        /// </summary>
        public int ShardCount { get; set; } = 1;

        /// <summary>
        /// Generation of the shard.
        /// </summary>
        public int Generation { get; set; } = 1;

        /// <summary>
        /// Number of the arrangement that the shard belongs to. It increases when an extent is rewritten with another scheme, and stays the
        /// same when a lost shard is rebuilt. Shards of different layouts cannot be combined.
        /// </summary>
        public int LayoutVersion { get; set; } = 1;

        /// <summary>
        /// Protection policy the extent was written with.
        /// </summary>
        public string PolicyId { get; set; } = String.Empty;

        /// <summary>
        /// What the shard holds.
        /// </summary>
        public ShardSchemeEnum Scheme { get; set; } = ShardSchemeEnum.Replication;

        /// <summary>
        /// Data shards of an erasure-coded extent. 0 for a replicated one.
        /// </summary>
        public int DataShards { get; set; } = 0;

        /// <summary>
        /// Parity shards of an erasure-coded extent. 0 for a replicated one.
        /// </summary>
        public int ParityShards { get; set; } = 0;

        /// <summary>
        /// Fewest shards that the write needed to be confirmed. A rebuild from storage nodes alone restores an extent by itself only when
        /// that many are found.
        /// </summary>
        public int MinWriteShards { get; set; } = 1;

        /// <summary>
        /// Size of every chunk of the body except the last, in bytes.
        /// </summary>
        public int ChunkBytes { get; set; } = 1048576;

        /// <summary>
        /// When the extent was written, in UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Controller that wrote the shard.
        /// </summary>
        public string? WriterNodeId { get; set; } = null;

        /// <summary>
        /// For a system extent, its kind: an expiry record, a manifest, a backup export, or a part of a multipart upload. Null for the
        /// payload of an object.
        /// </summary>
        public string? SystemKind { get; set; } = null;

        /// <summary>
        /// For a system extent, its name within its kind.
        /// </summary>
        public string? SystemName { get; set; } = null;

        /// <summary>
        /// For a system extent, its version. The highest version of a name is the current one.
        /// </summary>
        public long SystemVersion { get; set; } = 0;

        /// <summary>
        /// Identifier of the shard.
        /// </summary>
        /// <returns>Identifier.</returns>
        /// <exception cref="ArgumentException">A part is malformed.</exception>
        public ShardId ToId()
        {
            return new ShardId(ExtentId, ShardIndex, Generation);
        }

        /// <summary>
        /// Check that the values make sense together.
        /// </summary>
        /// <exception cref="InvalidDataException">They do not.</exception>
        public void Validate()
        {
            try
            {
                ToId();
            }
            catch (ArgumentException e)
            {
                throw new InvalidDataException(e.Message, e);
            }
            if (ChunkBytes < 1 || ChunkBytes > StorageNodeConstants.MaxChunkBytes) throw new InvalidDataException("ChunkBytes is 1 to " + StorageNodeConstants.MaxChunkBytes + ".");
            if (LayoutVersion < 1) throw new InvalidDataException("LayoutVersion is 1 or higher.");
            if (Scheme == ShardSchemeEnum.ErasureCoding && (DataShards < 1 || ParityShards < 1 || ShardIndex >= DataShards + ParityShards))
                throw new InvalidDataException("An erasure-coded shard needs DataShards and ParityShards, and an index below their sum.");
        }

        /// <summary>
        /// Check a shard that is about to be written. Stricter than <see cref="Validate"/>, which must accept every shard that is on a volume already.
        /// </summary>
        /// <exception cref="InvalidDataException">A value is out of range, or the values contradict each other.</exception>
        public void ValidateForWrite()
        {
            Validate();
            if (ChunkBytes < StorageNodeConstants.MinChunkBytes) throw new InvalidDataException("ChunkBytes is " + ChunkBytes + "; it must be " + StorageNodeConstants.MinChunkBytes + " to " + StorageNodeConstants.MaxChunkBytes + ".");
            if (ShardCount < 1) throw new InvalidDataException("ShardCount is " + ShardCount + "; it must be 1 or more.");
            if (Scheme == ShardSchemeEnum.ErasureCoding && ShardCount != DataShards + ParityShards) throw new InvalidDataException("ShardCount is " + ShardCount + "; it must be DataShards and ParityShards together, " + (DataShards + ParityShards) + ".");
        }
    }
}
