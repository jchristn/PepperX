namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;

    /// <summary>
    /// Snapshots as trees of folders and files (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    public sealed partial class MemorySnapshotMethods
    {
        #region Private-Members

        private const int _HashBytes = 16;

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<List<BackupObjectRecord>> ReadCurrentFromAsync(string snapshotId, string? prefix, string? fromKey, int limit, CancellationToken token = default)
        {
            limit = Math.Max(1, limit);
            List<BackupObjectRecord> result = new List<BackupObjectRecord>();
            IReadOnlyList<BackupObjectRecord> entries = Entries(snapshotId);
            string from = prefix ?? String.Empty;
            if (fromKey != null && RedisKeyComparer.Instance.Compare(fromKey, from) > 0) from = fromKey;
            for (int i = from.Length == 0 ? 0 : LowerBound(entries, from); i < entries.Count && result.Count < limit; i++)
            {
                BackupObjectRecord record = entries[i];
                // In key order: the first key without the prefix ends it.
                if (!String.IsNullOrEmpty(prefix) && !RedisKeyCodec.StartsWith(record.Key, prefix)) break;
                if (IsCurrent(record)) result.Add(record);
            }
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<List<BackupObjectRecord>> ReadCurrentByHashAsync(string snapshotId, byte[] low, byte[] high, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(low);
            ArgumentNullException.ThrowIfNull(high);
            List<BackupObjectRecord> result = new List<BackupObjectRecord>();
            Held? held;
            lock (_Sync) _Snapshots.TryGetValue(snapshotId, out held);
            if (held == null) return Task.FromResult(result);
            List<KeyValuePair<UInt128, BackupObjectRecord>> index = held.ByHash();
            UInt128 first = BinaryPrimitives.ReadUInt128BigEndian(low);
            UInt128 last = BinaryPrimitives.ReadUInt128BigEndian(high);
            int from = 0;
            int to = index.Count;
            while (from < to)
            {
                int middle = (from + to) / 2;
                if (index[middle].Key < first) from = middle + 1;
                else to = middle;
            }
            for (int i = from; i < index.Count && index[i].Key <= last && result.Count < 2; i++) result.Add(index[i].Value);
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<List<SnapshotFolder>> ReadFoldersAsync(string containerId, long objectId, CancellationToken token = default)
        {
            List<SnapshotFolder> result = new List<SnapshotFolder>();
            lock (_Sync)
            {
                foreach (Held held in _Snapshots.Values)
                {
                    if (held.Model.State != SnapshotStateEnum.Ready || !String.Equals(held.Model.ContainerId, containerId, StringComparison.Ordinal)) continue;
                    if (held.Folders.TryGetValue(objectId, out string? path)) result.Add(new SnapshotFolder(Copy(held.Model), path));
                }
            }
            result.Sort((left, right) => String.CompareOrdinal(right.Snapshot.Id, left.Snapshot.Id));
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<FsRootAttributes?> ReadRootFolderAsync(string snapshotId, CancellationToken token = default)
        {
            lock (_Sync)
            {
                return Task.FromResult(_Snapshots.TryGetValue(snapshotId, out Held? held) ? held.Root?.Clone() : null);
            }
        }

        #endregion

        #region Private-Methods

        private static bool IsCurrent(BackupObjectRecord record)
        {
            return record.State == ExtentStateEnum.Active && !record.IsDeleteMarker;
        }

        // The folders a capture holds, by object ID. A folder that nobody opened has no ID yet, and so no place here: it is found
        // from a folder above it.
        private static Dictionary<long, string> FoldersOf(long rootObjectId, List<BackupObjectRecord> entries)
        {
            Dictionary<long, string> folders = new Dictionary<long, string>();
            if (rootObjectId > 0) folders[rootObjectId] = String.Empty;
            foreach (BackupObjectRecord record in entries)
            {
                if (!IsCurrent(record) || record.ObjectId <= 0 || record.Key.Length < 2 || !record.Key.EndsWith('/')) continue;
                folders[record.ObjectId] = record.Key.Substring(0, record.Key.Length - 1);
            }
            return folders;
        }

        private static List<KeyValuePair<UInt128, BackupObjectRecord>> HashIndex(IReadOnlyList<BackupObjectRecord> entries)
        {
            List<KeyValuePair<UInt128, BackupObjectRecord>> index = new List<KeyValuePair<UInt128, BackupObjectRecord>>();
            foreach (BackupObjectRecord record in entries)
            {
                if (!IsCurrent(record)) continue;
                index.Add(new KeyValuePair<UInt128, BackupObjectRecord>(BinaryPrimitives.ReadUInt128BigEndian(SHA256.HashData(RedisKeyCodec.Encode(record.Key)).AsSpan(0, _HashBytes)), record));
            }
            index.Sort((left, right) => left.Key.CompareTo(right.Key));
            return index;
        }

        #endregion
    }
}
