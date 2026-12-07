namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.Enums;

    /// <summary>
    /// Stream helpers for <see cref="MemoryStreamOperations"/>: trimming, reference checks, and the consumer-group
    /// read counters and lag, as Redis computes them (<c>t_stream.c</c>).
    /// </summary>
    internal static class MemoryStreamSupport
    {
        #region Public-Members

        /// <summary>
        /// The value of an unknown consumer-group read counter.
        /// </summary>
        internal static long InvalidEntriesRead
        {
            get
            {
                return _InvalidEntriesRead;
            }
        }

        #endregion

        #region Private-Members

        private static readonly long _InvalidEntriesRead = -1;
        private static readonly ByteKey _NoConsumer = new ByteKey(Array.Empty<byte>());

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The owner of a pending entry released by <c>XNACK</c> (no consumer).
        /// </summary>
        internal static ByteKey NoConsumer
        {
            get
            {
                return _NoConsumer;
            }
        }

        /// <summary>
        /// A stored entry as a result envelope (the field arrays are shared, not copied).
        /// </summary>
        /// <param name="entry">Stored entry.</param>
        /// <returns>Envelope.</returns>
        internal static StreamEntry ToEntry(MemoryStreamEntry entry)
        {
            return new StreamEntry(entry.Id, entry.FieldsAndValues);
        }

        /// <summary>
        /// Bytes as text for error messages.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Text.</returns>
        internal static string Text(byte[] bytes)
        {
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>
        /// The accounted payload bytes of an entry's fields and values (for <c>MAXSIZE</c>).
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>Bytes.</returns>
        internal static long PayloadBytes(MemoryStreamEntry entry)
        {
            long bytes = 0;
            byte[][] fields = entry.FieldsAndValues;
            for (int i = 0; i < fields.Length; i++) bytes += fields[i].Length;
            return bytes;
        }

        /// <summary>
        /// Idle time of a pending entry: -1 for an entry released by <c>XNACK</c>.
        /// </summary>
        /// <param name="nowMs">Now (Unix ms).</param>
        /// <param name="pending">Pending entry.</param>
        /// <returns>Milliseconds.</returns>
        internal static long IdleMs(long nowMs, MemoryStreamPendingEntry pending)
        {
            if (pending.DeliveryTimeMs < 0) return -1;
            long idle = nowMs - pending.DeliveryTimeMs;
            return idle < 0 ? 0 : idle;
        }

        /// <summary>
        /// Whether a pending entry meets a minimum idle time (an entry released by <c>XNACK</c> always does).
        /// </summary>
        /// <param name="nowMs">Now (Unix ms).</param>
        /// <param name="pending">Pending entry.</param>
        /// <param name="minIdleMs">Minimum idle time.</param>
        /// <returns>True when idle long enough.</returns>
        internal static bool IdleEnough(long nowMs, MemoryStreamPendingEntry pending, long minIdleMs)
        {
            if (minIdleMs <= 0 || pending.DeliveryTimeMs < 0) return true;
            return nowMs - pending.DeliveryTimeMs >= minIdleMs;
        }

        /// <summary>
        /// Groups in name order (Redis keeps them in a radix tree).
        /// </summary>
        /// <param name="stream">Stream.</param>
        /// <returns>Groups.</returns>
        internal static List<MemoryStreamGroup> SortedGroups(MemoryStreamValue stream)
        {
            List<MemoryStreamGroup> groups = new List<MemoryStreamGroup>(stream.Groups.Count);
            foreach (KeyValuePair<ByteKey, MemoryStreamGroup> pair in stream.Groups) groups.Add(pair.Value);
            groups.Sort(CompareGroups);
            return groups;
        }

        /// <summary>
        /// Consumers in name order.
        /// </summary>
        /// <param name="group">Group.</param>
        /// <returns>Consumers.</returns>
        internal static List<MemoryStreamConsumer> SortedConsumers(MemoryStreamGroup group)
        {
            List<MemoryStreamConsumer> consumers = new List<MemoryStreamConsumer>(group.ConsumerMap.Count);
            foreach (KeyValuePair<ByteKey, MemoryStreamConsumer> pair in group.ConsumerMap) consumers.Add(pair.Value);
            consumers.Sort(CompareConsumers);
            return consumers;
        }

        /// <summary>
        /// Whether an entry is still referenced by a group: not yet delivered to it, or pending in it.
        /// </summary>
        /// <param name="stream">Stream.</param>
        /// <param name="id">Entry id.</param>
        /// <returns>True when referenced.</returns>
        internal static bool IsReferenced(MemoryStreamValue stream, StreamId id)
        {
            foreach (KeyValuePair<ByteKey, MemoryStreamGroup> pair in stream.Groups)
            {
                if (id > pair.Value.LastDeliveredId) return true;
                if (pair.Value.PendingMap.ContainsKey(id)) return true;
            }

            return false;
        }

        /// <summary>
        /// Remove an entry id from the pending lists of every group.
        /// </summary>
        /// <param name="stream">Stream.</param>
        /// <param name="id">Entry id.</param>
        internal static void RemoveReferences(MemoryStreamValue stream, StreamId id)
        {
            foreach (KeyValuePair<ByteKey, MemoryStreamGroup> pair in stream.Groups) stream.Acknowledge(pair.Value, id);
        }

        /// <summary>
        /// Delete an entry as <c>XDEL</c> does, recording the largest deleted id.
        /// </summary>
        /// <param name="stream">Stream.</param>
        /// <param name="id">Entry id.</param>
        /// <returns>True when deleted.</returns>
        internal static bool Delete(MemoryStreamValue stream, StreamId id)
        {
            if (!stream.RemoveEntry(id)) return false;
            if (id > stream.MaxDeletedId) stream.MaxDeletedId = id;
            return true;
        }

        /// <summary>
        /// Delete an entry under a reference policy (<c>XDELEX</c>, <c>XACKDEL</c>): 1 deleted, 2 kept because
        /// still referenced (<c>ACKED</c>), -1 not found.
        /// </summary>
        /// <param name="stream">Stream.</param>
        /// <param name="id">Entry id.</param>
        /// <param name="policy">Policy.</param>
        /// <returns>Code.</returns>
        internal static long DeleteWithPolicy(MemoryStreamValue stream, StreamId id, StreamReferencePolicyEnum policy)
        {
            MemoryStreamEntry found;
            if (!stream.Entries.TryGet(id, out found)) return -1;
            if (policy == StreamReferencePolicyEnum.Acked && IsReferenced(stream, id)) return 2;
            Delete(stream, id);
            if (policy == StreamReferencePolicyEnum.DelRef) RemoveReferences(stream, id);
            return 1;
        }

        /// <summary>
        /// Trim a stream (<c>XTRIM</c>, or the trim of <c>XADD</c>). Approximate trimming removes whole nodes only,
        /// up to <c>LIMIT</c> (default 100 times <c>stream-node-max-entries</c>, 0 for no limit), as Redis does;
        /// nodes are laid out from the current head as Redis lays out appended entries
        /// (<see cref="StreamNodeSizer"/>). Trimming does not move the max deleted id.
        /// </summary>
        /// <param name="stream">Stream.</param>
        /// <param name="spec">Trim specification.</param>
        /// <param name="policy">Reference policy for the trimmed entries.</param>
        /// <param name="nodeMaxEntries">The live <c>stream-node-max-entries</c> (0 for no entry limit).</param>
        /// <param name="nodeMaxBytes">The live <c>stream-node-max-bytes</c> (0 for no byte limit).</param>
        /// <returns>Entries removed.</returns>
        internal static long Trim(MemoryStreamValue stream, StreamTrimSpec spec, StreamReferencePolicyEnum policy, long nodeMaxEntries, long nodeMaxBytes)
        {
            long length = stream.Entries.Count;
            if (length == 0 || spec.Strategy == StreamTrimStrategyEnum.None) return 0;

            bool byMinId = spec.Strategy == StreamTrimStrategyEnum.MinId;
            long max = spec.MaxLength < 0 ? 0 : spec.MaxLength;
            if (spec.Approximate) return TrimNodes(stream, spec, policy, byMinId, max, nodeMaxEntries, nodeMaxBytes);

            long target;
            if (byMinId)
            {
                StreamId below;
                if (!spec.MinId.TryDecrement(out below)) return 0;
                target = 0;
                foreach (MemoryStreamEntry e in stream.Entries.Range(StreamId.Min, below, false)) target++;
            }
            else
            {
                if (length <= max) return 0;
                target = length - max;
            }

            if (target <= 0) return 0;

            List<StreamId> remove = new List<StreamId>();
            foreach (MemoryStreamEntry e in stream.Entries.Range(StreamId.Min, StreamId.Max, false))
            {
                if (remove.Count >= target) break;
                if (byMinId && e.Id >= spec.MinId) break;
                if (policy == StreamReferencePolicyEnum.Acked && IsReferenced(stream, e.Id)) continue;
                remove.Add(e.Id);
            }

            foreach (StreamId id in remove)
            {
                stream.RemoveEntry(id);
                if (policy == StreamReferencePolicyEnum.DelRef) RemoveReferences(stream, id);
            }

            return remove.Count;
        }

        /// <summary>
        /// Redis's approximate trim (<c>streamTrim</c> with <c>~</c>) over nodes laid out from the head: whole
        /// nodes go while the stream stays at or above <c>MAXLEN</c> (or the node ends
        /// below <c>MINID</c>) and the work stays within <c>LIMIT</c> (0 for none); the first node that cannot go
        /// whole stops it. Only <c>KEEPREF</c> removes whole nodes, so the other policies trim nothing this way.
        /// </summary>
        private static long TrimNodes(MemoryStreamValue stream, StreamTrimSpec spec, StreamReferencePolicyEnum policy, bool byMinId, long max, long nodeMaxEntries, long nodeMaxBytes)
        {
            if (policy != StreamReferencePolicyEnum.KeepRef) return 0;
            if (!byMinId && stream.Entries.Count <= max) return 0;
            long limit = spec.Limit.HasValue ? spec.Limit.Value : StreamNodeSizer.DefaultTrimLimit(nodeMaxEntries);
            long remaining = stream.Entries.Count;
            List<StreamId> remove = new List<StreamId>();
            List<StreamId> node = new List<StreamId>();
            StreamNodeSizer sizer = new StreamNodeSizer(nodeMaxEntries, nodeMaxBytes);
            bool stopped = false;
            foreach (MemoryStreamEntry e in stream.Entries.Range(StreamId.Min, StreamId.Max, false))
            {
                if (sizer.Append(e.Id, e.FieldsAndValues) && node.Count > 0)
                {
                    if (!TakeNode(node, remove, ref remaining, spec, byMinId, max, limit))
                    {
                        stopped = true;
                        break;
                    }
                    node.Clear();
                }
                node.Add(e.Id);
            }
            if (!stopped && node.Count > 0) TakeNode(node, remove, ref remaining, spec, byMinId, max, limit);

            foreach (StreamId id in remove) stream.RemoveEntry(id);
            return remove.Count;
        }

        private static bool TakeNode(List<StreamId> node, List<StreamId> remove, ref long remaining, StreamTrimSpec spec, bool byMinId, long max, long limit)
        {
            if (!byMinId && remaining <= max) return false;
            if (limit > 0 && remove.Count + node.Count > limit) return false;
            bool eligible = byMinId ? node[node.Count - 1] < spec.MinId : remaining - node.Count >= max;
            if (!eligible) return false;
            remove.AddRange(node);
            remaining -= node.Count;
            return true;
        }

        /// <summary>
        /// Advance a group past a delivered entry, keeping its read counter as Redis does.
        /// </summary>
        /// <param name="stream">Stream.</param>
        /// <param name="group">Group.</param>
        /// <param name="id">Delivered entry id.</param>
        internal static void Advance(MemoryStreamValue stream, MemoryStreamGroup group, StreamId id)
        {
            if (id <= group.LastDeliveredId) return;
            if (group.EntriesRead != _InvalidEntriesRead && !HasTombstones(stream, id))
                group.EntriesRead++;
            else if (stream.EntriesAdded != 0)
                group.EntriesRead = EstimateDistance(stream, id);
            group.LastDeliveredId = id;
        }

        /// <summary>
        /// A group's read counter for replies, or null when unknown.
        /// </summary>
        /// <param name="group">Group.</param>
        /// <returns>Counter.</returns>
        internal static long? EntriesRead(MemoryStreamGroup group)
        {
            return group.EntriesRead == _InvalidEntriesRead ? (long?)null : group.EntriesRead;
        }

        /// <summary>
        /// A group's lag (entries not yet delivered to it), or null when it cannot be known.
        /// </summary>
        /// <param name="stream">Stream.</param>
        /// <param name="group">Group.</param>
        /// <returns>Lag.</returns>
        internal static long? Lag(MemoryStreamValue stream, MemoryStreamGroup group)
        {
            // Redis streamReplyWithCGLag.
            if (stream.EntriesAdded == 0) return 0;
            MemoryStreamEntry? first = stream.Entries.First;
            if (first == null) return 0;
            if (group.LastDeliveredId < first.Id && stream.MaxDeletedId < first.Id) return stream.Entries.Count;
            if (group.EntriesRead != _InvalidEntriesRead && !HasTombstones(stream, group.LastDeliveredId))
                return stream.EntriesAdded - group.EntriesRead;
            long read = EstimateDistance(stream, group.LastDeliveredId);
            if (read == _InvalidEntriesRead) return null;
            return stream.EntriesAdded - read;
        }

        #endregion

        #region Private-Methods

        private static long EstimateDistance(MemoryStreamValue stream, StreamId id)
        {
            if (stream.EntriesAdded == 0) return 0;
            long length = stream.Entries.Count;
            if (length == 0 && id <= stream.LastId) return stream.EntriesAdded;
            if (id != StreamId.Min && id < stream.MaxDeletedId) return _InvalidEntriesRead;
            int cmpLast = id.CompareTo(stream.LastId);
            if (cmpLast == 0) return stream.EntriesAdded;
            if (cmpLast > 0) return _InvalidEntriesRead;

            MemoryStreamEntry? first = stream.Entries.First;
            if (first == null) return _InvalidEntriesRead;
            if (stream.MaxDeletedId == StreamId.Min || stream.MaxDeletedId < first.Id)
            {
                int cmpFirst = id.CompareTo(first.Id);
                if (cmpFirst < 0) return stream.EntriesAdded - length;
                if (cmpFirst == 0) return stream.EntriesAdded - length + 1;
            }

            return _InvalidEntriesRead;
        }

        private static bool HasTombstones(MemoryStreamValue stream, StreamId start)
        {
            if (stream.Entries.Count == 0 || stream.MaxDeletedId == StreamId.Min) return false;
            MemoryStreamEntry? first = stream.Entries.First;
            if (first == null || first.Id > stream.MaxDeletedId) return false;
            return start <= stream.MaxDeletedId;
        }

        private static int CompareGroups(MemoryStreamGroup a, MemoryStreamGroup b)
        {
            return a.Name.CompareTo(b.Name);
        }

        private static int CompareConsumers(MemoryStreamConsumer a, MemoryStreamConsumer b)
        {
            return a.Name.CompareTo(b.Name);
        }

        #endregion
    }
}
