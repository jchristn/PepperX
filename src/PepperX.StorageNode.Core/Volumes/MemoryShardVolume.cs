namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Shards in the memory of this process. They are gone when it ends.
    /// </summary>
    internal sealed class MemoryShardVolume : IShardVolume
    {
        public string VolumeId { get; }

        public string Path => "memory";

        public VolumeHealthEnum Health => VolumeHealthEnum.Healthy;

        public string? HealthReason => null;

        public long ErrorCount => Interlocked.Read(ref _ErrorCount);

        public long CapacityBytes { get; }

        public long ReservedBytes => 0;

        public long FreeBytes => Math.Max(0, CapacityBytes - Interlocked.Read(ref _UsedBytes));

        private readonly ConcurrentDictionary<ShardId, MemoryShard> _Shards = new ConcurrentDictionary<ShardId, MemoryShard>();
        private long _UsedBytes = 0;
        private long _ErrorCount = 0;

        internal MemoryShardVolume(string volumeId, long capacityBytes)
        {
            VolumeId = volumeId;
            CapacityBytes = capacityBytes;
        }

        public bool CheckPresence()
        {
            return true;
        }

        public IEnumerable<ShardInventoryEntry> Scan(CancellationToken token)
        {
            foreach (KeyValuePair<ShardId, MemoryShard> shard in _Shards)
            {
                token.ThrowIfCancellationRequested();
                yield return EntryOf(shard.Key, shard.Value);
            }
        }

        public IShardWriter Create(ShardHead head, bool deferFlush, Action<ShardInventoryEntry> published, Action<bool> ended)
        {
            return new MemoryShardWriter(this, head, published, ended);
        }

        public ShardContent? Open(ShardId id, Func<int, long> offsetOf, Func<int, long> countOf)
        {
            if (!_Shards.TryGetValue(id, out MemoryShard? shard)) return null;
            long body = shard.Description.BodyBytes;
            long offset = offsetOf(shard.Description.Head.ChunkBytes);
            long count = countOf(shard.Description.Head.ChunkBytes);
            if (offset > body) throw new StorageNodeException(StorageNodeErrorEnum.RangeNotSatisfiable, "The range starts at " + offset + ", and shard " + id + " has " + body + " bytes.");
            long window = count < 0 ? body - offset : Math.Min(count, body - offset);
            return new ShardContent(shard.Description, new VerifiedBodyStream(new MemoryChunkSource(shard.Chunks), shard.Crcs, shard.Description.Head.ChunkBytes, body, offset, window, id.ToString()));
        }

        public Task FlushAsync(IReadOnlyList<ShardId> ids, Action<ShardId, Exception?> done, CancellationToken token)
        {
            foreach (ShardId id in ids) done(id, null);
            return Task.CompletedTask;
        }

        public bool Delete(ShardId id)
        {
            if (!_Shards.TryRemove(id, out MemoryShard? shard)) return false;
            Release(shard.SizeBytes);
            return true;
        }

        public void CountError(string reason, bool isWriteError)
        {
            Interlocked.Increment(ref _ErrorCount);
        }

        public void Dispose()
        {
        }

        /// <summary>
        /// Take room for a part of a shard.
        /// </summary>
        /// <exception cref="StorageNodeException">There is not enough.</exception>
        internal void Reserve(long bytes)
        {
            if (Interlocked.Add(ref _UsedBytes, bytes) <= CapacityBytes) return;
            Release(bytes);
            throw new StorageNodeException(StorageNodeErrorEnum.InsufficientStorage, "The storage node has no memory left for shards (Memory.MaxMemoryBytes is " + CapacityBytes + ").");
        }

        internal void Release(long bytes)
        {
            Interlocked.Add(ref _UsedBytes, -bytes);
        }

        internal void Publish(ShardId id, MemoryShard shard)
        {
            if (!_Shards.TryAdd(id, shard)) throw new StorageNodeException(StorageNodeErrorEnum.Conflict, "Shard " + id + " exists already.");
        }

        internal ShardInventoryEntry EntryOf(ShardId id, MemoryShard shard)
        {
            return new ShardInventoryEntry { ExtentId = id.ExtentId, ShardIndex = id.Index, Generation = id.Generation, VolumeId = VolumeId, FileSizeBytes = shard.SizeBytes, LastWriteUtc = shard.WrittenUtc };
        }
    }
}
