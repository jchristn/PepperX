namespace PepperX.StorageNode.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Volumes;

    /// <summary>
    /// Every shard of a storage node, in memory and in order: about 300 bytes each. Built by a scan at start, while shards are already
    /// written and deleted. Thread-safe.
    /// </summary>
    internal sealed class ShardInventory
    {
        private readonly object _Lock = new object();
        private readonly Dictionary<ShardId, ShardRecord> _ById = new Dictionary<ShardId, ShardRecord>();
        private readonly SortedSet<ShardRecord> _Ordered = new SortedSet<ShardRecord>(ShardRecord.Order);
        private readonly Dictionary<IShardVolume, long> _Counts = new Dictionary<IShardVolume, long>();
        private readonly Dictionary<IShardVolume, long> _Bytes = new Dictionary<IShardVolume, long>();
        // Shards deleted while the scan runs. It may have listed them before.
        private HashSet<ShardId>? _DeletedDuringScan = new HashSet<ShardId>();

        internal bool IsReady
        {
            get
            {
                lock (_Lock) return _DeletedDuringScan == null;
            }
        }

        internal void EndScan()
        {
            lock (_Lock) _DeletedDuringScan = null;
        }

        internal ShardRecord? Find(ShardId id)
        {
            lock (_Lock) return _ById.GetValueOrDefault(id);
        }

        internal bool Add(ShardRecord record)
        {
            lock (_Lock)
            {
                if (record.IsFlushed == null && _DeletedDuringScan != null && _DeletedDuringScan.Contains(record.Id)) return false;
                if (!_ById.TryAdd(record.Id, record)) return false;
                _Ordered.Add(record);
                Count(record, 1);
                return true;
            }
        }

        internal bool Remove(ShardId id)
        {
            lock (_Lock)
            {
                _DeletedDuringScan?.Add(id);
                if (!_ById.Remove(id, out ShardRecord? record)) return false;
                _Ordered.Remove(record);
                Count(record, -1);
                return true;
            }
        }

        internal long CountOf(IShardVolume volume)
        {
            lock (_Lock) return _Counts.GetValueOrDefault(volume);
        }

        internal long BytesOf(IShardVolume volume)
        {
            lock (_Lock) return _Bytes.GetValueOrDefault(volume);
        }

        /// <summary>
        /// Up to <paramref name="limit"/> shards that follow a shard, in order.
        /// </summary>
        internal List<ShardRecord> After(ShardId? position, int limit, IShardVolume? volume, DateTime? before)
        {
            List<ShardRecord> result = new List<ShardRecord>();
            lock (_Lock)
            {
                foreach (ShardRecord record in From(position))
                {
                    if (!Matches(record, volume, before)) continue;
                    result.Add(record);
                    if (result.Count >= limit) break;
                }
            }
            return result;
        }

        internal long CountAfter(ShardId? position, IShardVolume? volume, DateTime? before)
        {
            lock (_Lock)
            {
                if (position == null && before == null) return volume == null ? _ById.Count : _Counts.GetValueOrDefault(volume);
                long count = 0;
                foreach (ShardRecord record in From(position))
                {
                    if (Matches(record, volume, before)) count++;
                }
                return count;
            }
        }

        private IEnumerable<ShardRecord> From(ShardId? position)
        {
            if (position == null || _Ordered.Count == 0) return _Ordered;
            // The first shard that can follow: no generation lies between two whole numbers.
            ShardRecord start = new ShardRecord(position.Generation == Int32.MaxValue ? position : new ShardId(position.ExtentId, position.Index, position.Generation + 1), null, 0, DateTime.MinValue, null);
            ShardRecord last = _Ordered.Max!;
            return ShardRecord.Order.Compare(start, last) > 0 ? Array.Empty<ShardRecord>() : _Ordered.GetViewBetween(start, last);
        }

        private static bool Matches(ShardRecord record, IShardVolume? volume, DateTime? before)
        {
            return (volume == null || ReferenceEquals(record.Volume, volume)) && (before == null || record.WrittenUtc < before);
        }

        private void Count(ShardRecord record, int sign)
        {
            _Counts[record.Volume!] = _Counts.GetValueOrDefault(record.Volume!) + sign;
            _Bytes[record.Volume!] = _Bytes.GetValueOrDefault(record.Volume!) + sign * record.SizeBytes;
        }
    }
}
