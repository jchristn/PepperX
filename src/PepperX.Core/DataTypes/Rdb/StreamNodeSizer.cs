namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Where Redis starts a new stream node (one listpack in the stream's radix tree) when entries are appended in
    /// id order (<c>streamAppendItem</c> in <c>t_stream.c</c>): a node closes when its listpack would reach
    /// <c>stream-node-max-bytes</c> or when it holds <c>stream-node-max-entries</c> entries (0 means no entry limit).
    /// The byte count follows the listpack layout Redis writes (master entry, then each entry with its flags, id
    /// deltas, the field names only when they differ from the master's, and the back-count). The DUMP encoder, the
    /// approximate trims, and the <c>XINFO STREAM</c> node counts of both engines lay out nodes with it.
    /// </summary>
    internal sealed class StreamNodeSizer
    {
        #region Internal-Members

        /// <summary>
        /// Redis's default <c>stream-node-max-entries</c>.
        /// </summary>
        internal const long DefaultMaxEntries = 100;

        /// <summary>
        /// Redis's default <c>stream-node-max-bytes</c>.
        /// </summary>
        internal const long DefaultMaxBytes = 4096;

        /// <summary>
        /// Entries in the current node.
        /// </summary>
        internal long Count
        {
            get
            {
                return _Count;
            }
        }

        /// <summary>
        /// Nodes started so far.
        /// </summary>
        internal long Nodes
        {
            get
            {
                return _Nodes;
            }
        }

        #endregion

        #region Private-Members

        private static readonly long _ListpackMaxSize = 1L << 30;
        private static readonly long _TrimLimitPerNodeEntry = 100;
        private static readonly long _TrimLimitFallback = 10000;
        private static readonly long _TrimLimitMax = 1000000;

        private readonly long _MaxEntries;
        private readonly long _MaxBytes;
        private readonly List<byte[]> _MasterFields = new List<byte[]>();
        private StreamId _Master = StreamId.Min;
        private long _MasterBytes = 0;
        private long _EntryBytes = 0;
        private long _Count = 0;
        private long _Nodes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxEntries"><c>stream-node-max-entries</c> (0 for no entry limit).</param>
        /// <param name="maxBytes"><c>stream-node-max-bytes</c> (0 for the 1 GiB listpack limit).</param>
        internal StreamNodeSizer(long maxEntries, long maxBytes = DefaultMaxBytes)
        {
            if (maxEntries < 0) throw new ArgumentOutOfRangeException(nameof(maxEntries));
            if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
            _MaxEntries = maxEntries;
            _MaxBytes = maxBytes == 0 || maxBytes > _ListpackMaxSize ? _ListpackMaxSize : maxBytes;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Redis's default <c>LIMIT</c> of an approximate trim: 100 times <c>stream-node-max-entries</c>, 10,000 when
        /// that is 0, and at most 1,000,000.
        /// </summary>
        /// <param name="maxEntries"><c>stream-node-max-entries</c>.</param>
        /// <returns>Entries.</returns>
        internal static long DefaultTrimLimit(long maxEntries)
        {
            long limit = maxEntries > _TrimLimitMax ? _TrimLimitMax : maxEntries * _TrimLimitPerNodeEntry;
            if (limit <= 0) limit = _TrimLimitFallback;
            if (limit > _TrimLimitMax) limit = _TrimLimitMax;
            return limit;
        }

        /// <summary>
        /// Redis's <c>radix-tree-nodes</c> estimate for a number of nodes (keys). Redis reports the internal node
        /// count of its radix tree, which depends on how the master ids share prefixes; this is exact for one key
        /// and for master ids that differ only in their last differing byte, and an estimate otherwise.
        /// </summary>
        /// <param name="keys">Radix-tree keys (stream nodes).</param>
        /// <returns>Radix-tree nodes.</returns>
        internal static long EstimateRadixTreeNodes(long keys)
        {
            return keys <= 1 ? 1 : keys + 2;
        }

        /// <summary>
        /// Append an entry and report whether it starts a new node.
        /// </summary>
        /// <param name="id">Entry id.</param>
        /// <param name="fields">Field names and values, alternating.</param>
        /// <returns>True when the entry is the first of a new node.</returns>
        internal bool Append(StreamId id, IReadOnlyList<byte[]> fields)
        {
            bool same;
            return Append(id, fields, out same);
        }

        /// <summary>
        /// Append an entry and report whether it starts a new node and whether it shares the master's field names.
        /// </summary>
        /// <param name="id">Entry id.</param>
        /// <param name="fields">Field names and values, alternating.</param>
        /// <param name="sameFields">Whether the entry's field names equal its node's master fields.</param>
        /// <returns>True when the entry is the first of a new node.</returns>
        internal bool Append(StreamId id, IReadOnlyList<byte[]> fields, out bool sameFields)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            bool started = false;
            if (_Count > 0)
            {
                long total = 0;
                for (int i = 0; i < fields.Count; i++) total += fields[i].Length;
                if (ByteCount() + total >= _MaxBytes) started = true;
                else if (_MaxEntries > 0 && _Count >= _MaxEntries) started = true;
            }
            else
            {
                started = true;
            }

            if (started) Start(id, fields);

            int numFields = fields.Count / 2;
            bool same = numFields == _MasterFields.Count;
            for (int i = 0; same && i < numFields; i++) same = fields[i * 2].AsSpan().SequenceEqual(_MasterFields[i]);
            long size = ListpackCodec.IntegerEntrySize(same ? 2 : 0);
            size += ListpackCodec.IntegerEntrySize(unchecked((long)(id.Ms - _Master.Ms)));
            size += ListpackCodec.IntegerEntrySize(unchecked((long)(id.Seq - _Master.Seq)));
            if (!same) size += ListpackCodec.IntegerEntrySize(numFields);
            for (int i = 0; i < numFields; i++)
            {
                if (!same) size += ListpackCodec.EntrySize(fields[i * 2]);
                size += ListpackCodec.EntrySize(fields[i * 2 + 1]);
            }
            long lpCount = same ? numFields + 3 : numFields * 2 + 4;
            size += ListpackCodec.IntegerEntrySize(lpCount);
            _EntryBytes += size;
            _Count++;
            sameFields = same;
            return started;
        }

        #endregion

        #region Private-Methods

        private long ByteCount()
        {
            // Listpack header and end byte, the valid-count and deleted-count entries, the master fields, the
            // master's terminating 0, then the entries.
            return 6 + 1 + ListpackCodec.IntegerEntrySize(_Count) + _MasterBytes + _EntryBytes;
        }

        private void Start(StreamId id, IReadOnlyList<byte[]> fields)
        {
            _Master = id;
            _MasterFields.Clear();
            for (int i = 0; i < fields.Count; i += 2) _MasterFields.Add(fields[i]);
            _MasterBytes = ListpackCodec.IntegerEntrySize(0) + ListpackCodec.IntegerEntrySize(_MasterFields.Count);
            foreach (byte[] f in _MasterFields) _MasterBytes += ListpackCodec.EntrySize(f);
            _MasterBytes += ListpackCodec.IntegerEntrySize(0);
            _EntryBytes = 0;
            _Count = 0;
            _Nodes++;
        }

        #endregion
    }
}
