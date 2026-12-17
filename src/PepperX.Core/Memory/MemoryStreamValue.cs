namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A stream: entries in a <see cref="StreamTree"/>, the last identifier, the maximum deleted identifier,
    /// the entries-added counter, and consumer groups. Accounted bytes: per entry, field and value lengths plus
    /// 48 per pair plus 64; plus 128 per group, 96 per consumer, and 80 per pending entry. Groups, consumers,
    /// and pending entries change only through this type's methods so accounting stays exact.
    /// </summary>
    public sealed class MemoryStreamValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType => ValueTypeEnum.Stream;

        /// <summary>
        /// Accounted bytes.
        /// </summary>
        public override long ValueBytes
        {
            get
            {
                return _EntryBytes
                    + (_Groups.Count * MemoryAccountant.StreamGroupBytes)
                    + (_ConsumerCount * MemoryAccountant.StreamConsumerBytes)
                    + (_PendingCount * MemoryAccountant.StreamPendingBytes);
            }
        }

        /// <summary>
        /// Entry count.
        /// </summary>
        public override long MemberCount
        {
            get
            {
                return _Entries.Count;
            }
        }

        /// <summary>
        /// Deliveries of all groups that are not acknowledged.
        /// </summary>
        internal long PendingCount
        {
            get
            {
                return _PendingCount;
            }
        }

        /// <summary>
        /// The entries (read-only use).
        /// </summary>
        public StreamTree Entries
        {
            get
            {
                return _Entries;
            }
        }

        /// <summary>
        /// Groups by name (read-only use).
        /// </summary>
        public IReadOnlyDictionary<ByteKey, MemoryStreamGroup> Groups
        {
            get
            {
                return _Groups;
            }
        }

        /// <summary>
        /// Last identifier generated or added.
        /// </summary>
        public StreamId LastId { get; set; } = StreamId.Min;

        /// <summary>
        /// Largest identifier deleted.
        /// </summary>
        public StreamId MaxDeletedId { get; set; } = StreamId.Min;

        /// <summary>
        /// Entries ever added.
        /// </summary>
        public long EntriesAdded { get; set; } = 0;

        #endregion

        #region Private-Members

        private readonly StreamTree _Entries = new StreamTree();
        private readonly Dictionary<ByteKey, MemoryStreamGroup> _Groups = new Dictionary<ByteKey, MemoryStreamGroup>();
        private long _EntryBytes = 0;
        private long _ConsumerCount = 0;
        private long _PendingCount = 0;
        private long _EntryVersion = 0;
        private long _CachedNodes = -1;
        private long _CachedNodesVersion = -1;
        private long _CachedNodesMaxEntries = -1;
        private long _CachedNodesMaxBytes = -1;
        private readonly object _NodeCacheLock = new object();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty stream.
        /// </summary>
        public MemoryStreamValue()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add an entry. Does not change <see cref="LastId"/> or <see cref="EntriesAdded"/>.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>False when the identifier exists.</returns>
        public bool AddEntry(MemoryStreamEntry entry)
        {
            if (!_Entries.Add(entry)) return false;
            _EntryBytes += entry.AccountedBytes;
            _EntryVersion++;
            return true;
        }

        /// <summary>
        /// Remove an entry.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <returns>True when removed.</returns>
        public bool RemoveEntry(StreamId id)
        {
            MemoryStreamEntry removed;
            if (!_Entries.Remove(id, out removed)) return false;
            _EntryBytes -= removed.AccountedBytes;
            _EntryVersion++;
            return true;
        }

        /// <summary>
        /// The number of stream nodes Redis would hold for the current entries appended in id order with a
        /// <c>stream-node-max-entries</c> of <paramref name="maxEntries"/> (<c>radix-tree-keys</c>). Cached until the
        /// entries or the setting change, so repeated <c>XINFO STREAM</c> calls do not walk the stream.
        /// </summary>
        /// <param name="maxEntries"><c>stream-node-max-entries</c> (0 for no entry limit).</param>
        /// <param name="maxBytes"><c>stream-node-max-bytes</c> (0 for no byte limit).</param>
        /// <returns>Nodes.</returns>
        internal long NodeCount(long maxEntries, long maxBytes)
        {
            // Readers share the key lock, so the cache has its own.
            lock (_NodeCacheLock)
            {
                if (_CachedNodesVersion == _EntryVersion && _CachedNodesMaxEntries == maxEntries && _CachedNodesMaxBytes == maxBytes) return _CachedNodes;
                PepperX.Core.DataTypes.Rdb.StreamNodeSizer sizer = new PepperX.Core.DataTypes.Rdb.StreamNodeSizer(maxEntries, maxBytes);
                foreach (MemoryStreamEntry e in _Entries.Range(StreamId.Min, StreamId.Max, false)) sizer.Append(e.Id, e.FieldsAndValues);
                _CachedNodes = sizer.Nodes;
                _CachedNodesVersion = _EntryVersion;
                _CachedNodesMaxEntries = maxEntries;
                _CachedNodesMaxBytes = maxBytes;
                return _CachedNodes;
            }
        }

        /// <summary>
        /// Create a group.
        /// </summary>
        /// <param name="name">Group name.</param>
        /// <param name="lastDeliveredId">Starting last delivered identifier.</param>
        /// <returns>The group, or null when one with the name exists.</returns>
        public MemoryStreamGroup? CreateGroup(ByteKey name, StreamId lastDeliveredId)
        {
            if (_Groups.ContainsKey(name)) return null;
            MemoryStreamGroup group = new MemoryStreamGroup(name, lastDeliveredId);
            _Groups[name] = group;
            return group;
        }

        /// <summary>
        /// Destroy a group with its consumers and pending entries.
        /// </summary>
        /// <param name="name">Group name.</param>
        /// <returns>True when destroyed.</returns>
        public bool DestroyGroup(ByteKey name)
        {
            MemoryStreamGroup? group;
            if (!_Groups.TryGetValue(name, out group)) return false;
            _ConsumerCount -= group.ConsumerMap.Count;
            _PendingCount -= group.PendingMap.Count;
            _Groups.Remove(name);
            return true;
        }

        /// <summary>
        /// Get or create a consumer.
        /// </summary>
        /// <param name="group">Group.</param>
        /// <param name="name">Consumer name.</param>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <param name="created">True when created.</param>
        /// <returns>The consumer.</returns>
        public MemoryStreamConsumer GetOrCreateConsumer(MemoryStreamGroup group, ByteKey name, long nowMs, out bool created)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));
            MemoryStreamConsumer? consumer;
            if (group.ConsumerMap.TryGetValue(name, out consumer))
            {
                created = false;
                return consumer;
            }

            consumer = new MemoryStreamConsumer(name, nowMs);
            group.ConsumerMap[name] = consumer;
            _ConsumerCount++;
            created = true;
            return consumer;
        }

        /// <summary>
        /// Delete a consumer and its pending entries.
        /// </summary>
        /// <param name="group">Group.</param>
        /// <param name="name">Consumer name.</param>
        /// <returns>Pending entries the consumer had, or -1 when it did not exist.</returns>
        public long DeleteConsumer(MemoryStreamGroup group, ByteKey name)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));
            MemoryStreamConsumer? consumer;
            if (!group.ConsumerMap.TryGetValue(name, out consumer)) return -1;
            long pending = consumer.PendingSet.Count;
            foreach (StreamId id in consumer.PendingSet) group.PendingMap.Remove(id);
            _PendingCount -= pending;
            group.ConsumerMap.Remove(name);
            _ConsumerCount--;
            return pending;
        }

        /// <summary>
        /// Record a delivery: add the identifier to the group's pending list for a consumer, or move and
        /// re-deliver it when already pending.
        /// </summary>
        /// <param name="group">Group.</param>
        /// <param name="consumer">Consumer.</param>
        /// <param name="id">Entry identifier.</param>
        /// <param name="nowMs">Delivery time, Unix milliseconds.</param>
        /// <returns>The pending entry.</returns>
        public MemoryStreamPendingEntry Deliver(MemoryStreamGroup group, MemoryStreamConsumer consumer, StreamId id, long nowMs)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));
            if (consumer == null) throw new ArgumentNullException(nameof(consumer));
            MemoryStreamPendingEntry? pending;
            if (group.PendingMap.TryGetValue(id, out pending))
            {
                MemoryStreamConsumer? previous;
                if (!pending.Consumer.Equals(consumer.Name) && group.ConsumerMap.TryGetValue(pending.Consumer, out previous)) previous.PendingSet.Remove(id);
                pending.Consumer = consumer.Name;
                pending.DeliveryTimeMs = nowMs;
                pending.DeliveryCount++;
                consumer.PendingSet.Add(id);
                return pending;
            }

            pending = new MemoryStreamPendingEntry(id, consumer.Name, nowMs);
            group.PendingMap[id] = pending;
            consumer.PendingSet.Add(id);
            _PendingCount++;
            return pending;
        }

        /// <summary>
        /// Move a pending entry to another consumer without counting a delivery (XCLAIM JUSTID and XAUTOCLAIM
        /// JUSTID semantics are the engine's; this only re-homes the entry).
        /// </summary>
        /// <param name="group">Group.</param>
        /// <param name="pending">Pending entry.</param>
        /// <param name="consumer">New owner.</param>
        public void Reassign(MemoryStreamGroup group, MemoryStreamPendingEntry pending, MemoryStreamConsumer consumer)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));
            if (pending == null) throw new ArgumentNullException(nameof(pending));
            if (consumer == null) throw new ArgumentNullException(nameof(consumer));
            MemoryStreamConsumer? previous;
            if (group.ConsumerMap.TryGetValue(pending.Consumer, out previous)) previous.PendingSet.Remove(pending.Id);
            pending.Consumer = consumer.Name;
            consumer.PendingSet.Add(pending.Id);
        }

        /// <summary>
        /// Acknowledge a pending entry.
        /// </summary>
        /// <param name="group">Group.</param>
        /// <param name="id">Entry identifier.</param>
        /// <returns>True when it was pending.</returns>
        public bool Acknowledge(MemoryStreamGroup group, StreamId id)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));
            MemoryStreamPendingEntry? pending;
            if (!group.PendingMap.TryGetValue(id, out pending)) return false;
            group.PendingMap.Remove(id);
            MemoryStreamConsumer? consumer;
            if (group.ConsumerMap.TryGetValue(pending.Consumer, out consumer)) consumer.PendingSet.Remove(id);
            _PendingCount--;
            return true;
        }

        #endregion
    }
}
