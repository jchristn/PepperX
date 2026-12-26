namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Memory-mode accounting. Holds the deterministic per-entry formula from the plan (section 3.3) and the
    /// node-wide counters: used bytes (what the memory limit is enforced against), the share held by live
    /// entries, the share held by staged payloads (in-flight writes, multipart parts, and payloads of deleted
    /// keys not yet released), and a total per value type. Admission reserves bytes atomically against the
    /// limit, so concurrent writers never take used bytes past it. Request history is never counted (D24).
    /// This type is thread-safe.
    /// </summary>
    public sealed class MemoryAccountant
    {
        #region Public-Members

        /// <summary>
        /// Fixed bytes per entry.
        /// </summary>
        public static long EntryOverheadBytes
        {
            get
            {
                return _EntryOverheadBytes;
            }
        }

        /// <summary>
        /// Bytes per string payload segment.
        /// </summary>
        public static long SegmentOverheadBytes
        {
            get
            {
                return _SegmentOverheadBytes;
            }
        }

        /// <summary>
        /// Accounted bytes added by a hash field that carries an expiry.
        /// </summary>
        public static long HashFieldExpiryBytes
        {
            get
            {
                return _HashFieldExpiryBytes;
            }
        }

        /// <summary>
        /// Accounted bytes added by a set member that carries an expiry (as for hash fields).
        /// </summary>
        public static long SetMemberExpiryBytes
        {
            get
            {
                return _SetMemberExpiryBytes;
            }
        }

        /// <summary>
        /// Fixed accounted bytes per stream entry.
        /// </summary>
        public static long StreamEntryBytes
        {
            get
            {
                return _StreamEntryOverheadBytes;
            }
        }

        /// <summary>
        /// Accounted bytes per stream consumer group.
        /// </summary>
        public static long StreamGroupBytes
        {
            get
            {
                return _StreamGroupBytes;
            }
        }

        /// <summary>
        /// Accounted bytes per stream consumer.
        /// </summary>
        public static long StreamConsumerBytes
        {
            get
            {
                return _StreamConsumerBytes;
            }
        }

        /// <summary>
        /// Accounted bytes per pending entry of a consumer group.
        /// </summary>
        public static long StreamPendingBytes
        {
            get
            {
                return _StreamPendingBytes;
            }
        }

        /// <summary>
        /// Bytes used, including outstanding reservations. The memory limit is enforced against this value.
        /// </summary>
        public long UsedBytes
        {
            get
            {
                return Interlocked.Read(ref _UsedBytes);
            }
        }

        /// <summary>
        /// Bytes held by live entries.
        /// </summary>
        public long EntryBytes
        {
            get
            {
                return Interlocked.Read(ref _EntryBytes);
            }
        }

        /// <summary>
        /// Bytes held by payloads no live entry owns (in-flight writes, multipart parts, and payloads of deleted
        /// keys whose storage has not been released yet).
        /// </summary>
        public long StagedBytes
        {
            get
            {
                return Interlocked.Read(ref _StagedBytes);
            }
        }

        #endregion

        #region Private-Members

        private static readonly long _EntryOverheadBytes = 96;
        private static readonly long _SegmentOverheadBytes = 24;
        private static readonly long _LabelOverheadBytes = 24;
        private static readonly long _TagOverheadBytes = 48;
        private static readonly long _HashFieldOverheadBytes = 64;
        private static readonly long _PieceOverheadBytes = 160;
        private static readonly long _HashFieldExpiryBytes = 32;
        private static readonly long _ListElementOverheadBytes = 32;
        private static readonly long _SetMemberOverheadBytes = 48;
        private static readonly long _SetMemberExpiryBytes = 32;
        private static readonly long _SortedSetMemberOverheadBytes = 96;
        private static readonly long _StreamFieldOverheadBytes = 48;
        private static readonly long _StreamEntryOverheadBytes = 64;
        private static readonly long _StreamGroupBytes = 128;
        private static readonly long _StreamConsumerBytes = 96;
        private static readonly long _StreamPendingBytes = 80;
        private static readonly long _JsonNodeBytes = 32;
        private static readonly long _SketchOverheadBytes = 128;
        private static readonly long _TimeSeriesSampleBytes = 16;
        private static readonly long _TimeSeriesChunkBytes = 64;
        private static readonly long _TimeSeriesRuleBytes = 96;
        private static readonly long _VectorLinkBytes = 16;
        private static readonly long _VectorElementOverheadBytes = 64;

        private long _UsedBytes = 0;
        private long _EntryBytes = 0;
        private long _StagedBytes = 0;
        private readonly long[] _TypeBytes = new long[Enum.GetValues(typeof(ValueTypeEnum)).Length];

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an accountant with every counter at zero.
        /// </summary>
        public MemoryAccountant()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Bytes held by live entries of one value type.
        /// </summary>
        /// <param name="valueType">Value type.</param>
        /// <returns>Bytes.</returns>
        public long GetTypeBytes(ValueTypeEnum valueType)
        {
            return Interlocked.Read(ref _TypeBytes[(int)valueType]);
        }

        /// <summary>
        /// Reserve bytes against a limit. Succeeds only when used bytes plus the reservation stay within the
        /// limit; the check and the increment are one atomic step.
        /// </summary>
        /// <param name="bytes">Bytes to reserve; zero or less always succeeds without a change.</param>
        /// <param name="limit">The memory limit.</param>
        /// <returns>True when reserved.</returns>
        public bool TryReserve(long bytes, long limit)
        {
            if (bytes <= 0) return true;
            while (true)
            {
                long current = Interlocked.Read(ref _UsedBytes);
                long next = current + bytes;
                if (next > limit) return false;
                if (Interlocked.CompareExchange(ref _UsedBytes, next, current) == current) return true;
            }
        }

        /// <summary>
        /// Give back bytes that were reserved or charged.
        /// </summary>
        /// <param name="bytes">Bytes to release.</param>
        public void Release(long bytes)
        {
            if (bytes != 0) Interlocked.Add(ref _UsedBytes, -bytes);
        }

        /// <summary>
        /// Change used bytes without admission (shrinking changes, or growth that was already admitted).
        /// </summary>
        /// <param name="bytes">Signed change.</param>
        public void Charge(long bytes)
        {
            if (bytes != 0) Interlocked.Add(ref _UsedBytes, bytes);
        }

        /// <summary>
        /// Record a change in the bytes held by live entries of a type. Does not change used bytes.
        /// </summary>
        /// <param name="valueType">Value type.</param>
        /// <param name="delta">Signed change.</param>
        public void AddEntryBytes(ValueTypeEnum valueType, long delta)
        {
            if (delta == 0) return;
            Interlocked.Add(ref _EntryBytes, delta);
            Interlocked.Add(ref _TypeBytes[(int)valueType], delta);
        }

        /// <summary>
        /// Record a change in staged bytes. Does not change used bytes.
        /// </summary>
        /// <param name="delta">Signed change.</param>
        public void AddStagedBytes(long delta)
        {
            if (delta != 0) Interlocked.Add(ref _StagedBytes, delta);
        }

        /// <summary>
        /// Accounted bytes of a string payload: its length plus 24 per 64 KiB segment.
        /// </summary>
        /// <param name="length">Payload length.</param>
        /// <param name="segments">Segment count.</param>
        /// <returns>Bytes.</returns>
        public static long StringValueBytes(long length, int segments)
        {
            return length + (_SegmentOverheadBytes * segments);
        }

        /// <summary>
        /// Accounted bytes of a string payload of a given length, with the segment count the payload has.
        /// </summary>
        /// <param name="length">Payload length.</param>
        /// <returns>Bytes.</returns>
        public static long StringValueBytes(long length)
        {
            if (length <= 0) return 0;
            long segments = (length + MemoryPayload.SegmentBytes - 1) / MemoryPayload.SegmentBytes;
            return length + (_SegmentOverheadBytes * segments);
        }

        /// <summary>
        /// Accounted bytes of everything in an entry except its value: 96, twice the key length (UTF-16), the
        /// labels, the tags, and the metadata object.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObjectBytes">Metadata object bytes.</param>
        /// <returns>Bytes.</returns>
        public static long EntryBaseBytes(string key, IReadOnlyList<string>? labels, IReadOnlyDictionary<string, string>? tags, long metadataObjectBytes)
        {
            return EntryBaseBytes(key, labels, tags, metadataObjectBytes, null);
        }

        /// <summary>
        /// Accounted bytes of everything in an entry except its value, as
        /// <see cref="EntryBaseBytes(string, IReadOnlyList{string}?, IReadOnlyDictionary{string, string}?, long)"/>, plus
        /// the object's user metadata, content headers, checksum, and part layout (S06,
        /// <see cref="ObjectAttributes.AccountedBytes()"/>).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObjectBytes">Metadata object bytes.</param>
        /// <param name="attributes">Attributes, or null.</param>
        /// <returns>Bytes.</returns>
        public static long EntryBaseBytes(string key, IReadOnlyList<string>? labels, IReadOnlyDictionary<string, string>? tags, long metadataObjectBytes, ObjectAttributes? attributes)
        {
            long total = _EntryOverheadBytes + (2L * (key == null ? 0 : key.Length));
            total += LabelBytes(labels);
            total += TagBytes(tags);
            total += metadataObjectBytes < 0 ? 0 : metadataObjectBytes;
            total += ObjectAttributes.AccountedBytes(attributes);
            return total;
        }

        /// <summary>
        /// Accounted bytes of a label set: each label's length times two plus 24.
        /// </summary>
        /// <param name="labels">Labels, or null.</param>
        /// <returns>Bytes.</returns>
        public static long LabelBytes(IReadOnlyList<string>? labels)
        {
            if (labels == null) return 0;
            long total = 0;
            for (int i = 0; i < labels.Count; i++) total += (labels[i].Length * 2L) + _LabelOverheadBytes;
            return total;
        }

        /// <summary>
        /// Accounted bytes of a tag set: each tag's key and value length times two plus 48.
        /// </summary>
        /// <param name="tags">Tags, or null.</param>
        /// <returns>Bytes.</returns>
        public static long TagBytes(IReadOnlyDictionary<string, string>? tags)
        {
            if (tags == null) return 0;
            long total = 0;
            foreach (KeyValuePair<string, string> tag in tags) total += ((tag.Key.Length + (tag.Value == null ? 0 : tag.Value.Length)) * 2L) + _TagOverheadBytes;
            return total;
        }

        /// <summary>
        /// Bytes that describe the pieces of a file: 160 per piece (the piece, its identifiers, and its place in the list). The
        /// payloads the pieces read are charged apart, each once and in full.
        /// </summary>
        /// <param name="pieces">Pieces.</param>
        /// <returns>Accounted bytes.</returns>
        public static long PieceBytes(int pieces)
        {
            return _PieceOverheadBytes * pieces;
        }

        /// <summary>
        /// Accounted bytes of one hash field: field length plus value length plus 64.
        /// </summary>
        /// <param name="fieldLength">Field length in bytes.</param>
        /// <param name="valueLength">Value length in bytes.</param>
        /// <returns>Bytes.</returns>
        public static long HashFieldBytes(int fieldLength, int valueLength)
        {
            return fieldLength + valueLength + _HashFieldOverheadBytes;
        }

        /// <summary>
        /// Accounted bytes of one list element: its length plus 32.
        /// </summary>
        /// <param name="length">Element length.</param>
        /// <returns>Bytes.</returns>
        public static long ListElementBytes(int length)
        {
            return length + _ListElementOverheadBytes;
        }

        /// <summary>
        /// Accounted bytes of one set member: its length plus 48.
        /// </summary>
        /// <param name="length">Member length.</param>
        /// <returns>Bytes.</returns>
        public static long SetMemberBytes(int length)
        {
            return length + _SetMemberOverheadBytes;
        }

        /// <summary>
        /// Accounted bytes of one sorted-set member: its length plus 96.
        /// </summary>
        /// <param name="length">Member length.</param>
        /// <returns>Bytes.</returns>
        public static long SortedSetMemberBytes(int length)
        {
            return length + _SortedSetMemberOverheadBytes;
        }

        /// <summary>
        /// Accounted bytes of one stream field-value pair: field length plus value length plus 48.
        /// </summary>
        /// <param name="fieldLength">Field length.</param>
        /// <param name="valueLength">Value length.</param>
        /// <returns>Bytes.</returns>
        public static long StreamFieldBytes(int fieldLength, int valueLength)
        {
            return fieldLength + valueLength + _StreamFieldOverheadBytes;
        }

        /// <summary>
        /// Accounted bytes of a JSON document: canonical text length times two plus 32 per node.
        /// </summary>
        /// <param name="textLength">Canonical text length in characters.</param>
        /// <param name="nodeCount">Node count.</param>
        /// <returns>Bytes.</returns>
        public static long JsonBytes(long textLength, long nodeCount)
        {
            return (textLength * 2) + (_JsonNodeBytes * nodeCount);
        }

        /// <summary>
        /// Accounted bytes of a probabilistic sketch: allocated bytes plus 128.
        /// </summary>
        /// <param name="allocatedBytes">Allocated sketch bytes.</param>
        /// <returns>Bytes.</returns>
        public static long SketchBytes(long allocatedBytes)
        {
            return allocatedBytes + _SketchOverheadBytes;
        }

        /// <summary>
        /// Accounted bytes of a time series: 16 per sample, 64 per chunk, the label bytes, and 96 per rule.
        /// </summary>
        /// <param name="samples">Sample count.</param>
        /// <param name="chunks">Chunk count.</param>
        /// <param name="labelBytes">Label bytes (name and value lengths times two).</param>
        /// <param name="rules">Compaction rule count.</param>
        /// <returns>Bytes.</returns>
        public static long TimeSeriesBytes(long samples, long chunks, long labelBytes, long rules)
        {
            return (_TimeSeriesSampleBytes * samples) + (_TimeSeriesChunkBytes * chunks) + labelBytes + (_TimeSeriesRuleBytes * rules);
        }

        /// <summary>
        /// Accounted bytes of one vector-set element: element length, quantized vector bytes, attribute bytes,
        /// 16 per HNSW link, and 64.
        /// </summary>
        /// <param name="elementLength">Element name length.</param>
        /// <param name="vectorBytes">Quantized vector bytes.</param>
        /// <param name="attributeBytes">Attribute bytes.</param>
        /// <param name="links">Links in the graph.</param>
        /// <returns>Bytes.</returns>
        public static long VectorElementBytes(int elementLength, int vectorBytes, int attributeBytes, int links)
        {
            return elementLength + vectorBytes + attributeBytes + (_VectorLinkBytes * links) + _VectorElementOverheadBytes;
        }

        #endregion
    }
}
