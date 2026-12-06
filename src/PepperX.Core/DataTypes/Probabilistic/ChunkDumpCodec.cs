namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;

    /// <summary>
    /// RedisBloom's incremental dump format (<c>BF.SCANDUMP</c>/<c>BF.LOADCHUNK</c> and
    /// <c>CF.SCANDUMP</c>/<c>CF.LOADCHUNK</c>), byte for byte, so a filter dumped from Redis loads here and the reverse.
    /// <para>
    /// Bloom: iterator 0 returns iterator 1 and the packed header (size u64, nfilters u32, options u32, growth u32,
    /// then per link bytes u64, bits u64, size u64, error f64, bpe f64, hashes u32, entries u64, n2 u8; 20 + 53 per
    /// link). A later iterator <c>i</c> addresses data byte <c>i - 1</c> across the links' bit arrays laid end to end
    /// and returns up to <see cref="MaxChunkBytes"/> bytes within one link and iterator <c>i + length</c>; past the end
    /// it returns 0 and an empty string. <c>LOADCHUNK i data</c> writes <c>data</c> at <c>i - length - 1</c>.
    /// </para>
    /// <para>
    /// Cuckoo: position 0 returns position 1 and the packed 38-byte header (numItems, numBuckets, numDeletes,
    /// numFilters as u64; bucketSize, maxIterations, expansion as u16). A later position addresses data byte
    /// <c>p - 1</c> across the sub-filters; a sub-filter no larger than the limit is returned whole from its start
    /// (whatever the offset inside it), a larger one in limit-sized pieces. An empty filter dumps as 0 and nil.
    /// </para>
    /// </summary>
    public static class ChunkDumpCodec
    {
        #region Public-Members

        /// <summary>Largest chunk <c>SCANDUMP</c> returns (<c>MAX_SCANDUMP_SIZE</c>, 16 MiB).</summary>
        public static long MaxChunkBytes
        {
            get
            {
                return _MaxChunkBytes;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxChunkBytes));
                _MaxChunkBytes = value;
            }
        }

        /// <summary>Bytes of the Bloom chain header before the link records (20).</summary>
        public static int BloomHeaderBytes => 20;

        /// <summary>Bytes of one Bloom link record (53).</summary>
        public static int BloomLinkBytes => 53;

        /// <summary>Bytes of the Cuckoo header (38).</summary>
        public static int CuckooHeaderBytes => 38;

        /// <summary>Error text when a Bloom header or chunk is rejected.</summary>
        public static string BloomBadData => "ERR received bad data";

        /// <summary>Error text when a Bloom chunk's offset is past the data.</summary>
        public static string BloomNoLink => "ERR invalid offset - no link found";

        /// <summary>Error text when a Bloom chunk runs past its link.</summary>
        public static string BloomTooBig => "ERR invalid chunk - Too big for current filter";

        #endregion

        #region Private-Members

        private static long _MaxChunkBytes = 16L * 1024 * 1024;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The Bloom dump header (<c>SBChain_GetEncodedHeader</c>).
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <returns>Header bytes.</returns>
        public static byte[] EncodeBloomHeader(ScalingBloomFilter filter)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            int n = filter.Links.Count;
            byte[] buf = new byte[BloomHeaderBytes + BloomLinkBytes * n];
            Span<byte> s = buf;
            BinaryPrimitives.WriteUInt64LittleEndian(s.Slice(0), filter.Size);
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(8), (uint)n);
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(12), (uint)filter.Options);
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(16), filter.Growth);
            for (int i = 0; i < n; i++)
            {
                BloomFilter l = filter.Links[i];
                Span<byte> r = s.Slice(BloomHeaderBytes + BloomLinkBytes * i);
                BinaryPrimitives.WriteUInt64LittleEndian(r.Slice(0), l.Bytes);
                BinaryPrimitives.WriteUInt64LittleEndian(r.Slice(8), l.Bits);
                BinaryPrimitives.WriteUInt64LittleEndian(r.Slice(16), l.Size);
                BinaryPrimitives.WriteDoubleLittleEndian(r.Slice(24), l.Error);
                BinaryPrimitives.WriteDoubleLittleEndian(r.Slice(32), l.BitsPerEntry);
                BinaryPrimitives.WriteUInt32LittleEndian(r.Slice(40), l.Hashes);
                BinaryPrimitives.WriteUInt64LittleEndian(r.Slice(44), l.Entries);
                r[52] = l.N2;
            }
            return buf;
        }

        /// <summary>
        /// A Bloom filter with zeroed bit arrays from a dump header (<c>SB_NewChainFromHeader</c>), or null when
        /// Redis would reply <see cref="BloomBadData"/>.
        /// </summary>
        /// <param name="header">Header bytes.</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>Filter or null.</returns>
        public static ScalingBloomFilter? DecodeBloomHeader(ReadOnlySpan<byte> header, long maxBytes)
        {
            if (header.Length < BloomHeaderBytes) return null;
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(header.Slice(0));
            uint n = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8));
            uint options = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12));
            uint growth = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16));
            if (n == 0) return null;
            if ((ulong)header.Length != (ulong)BloomHeaderBytes + (ulong)BloomLinkBytes * n) return null;
            SketchPageTracker tracker = new SketchPageTracker();
            List<BloomFilter> links = new List<BloomFilter>();
            long remaining = maxBytes;
            bool force64 = (options & (uint)BloomOptionsEnum.Force64) != 0;
            for (int i = 0; i < n; i++)
            {
                ReadOnlySpan<byte> r = header.Slice(BloomHeaderBytes + BloomLinkBytes * i);
                BloomFilter? link = BloomFilter.FromHeader(
                    BinaryPrimitives.ReadUInt64LittleEndian(r.Slice(0)),
                    BinaryPrimitives.ReadUInt64LittleEndian(r.Slice(8)),
                    BinaryPrimitives.ReadUInt64LittleEndian(r.Slice(16)),
                    BinaryPrimitives.ReadDoubleLittleEndian(r.Slice(24)),
                    BinaryPrimitives.ReadUInt32LittleEndian(r.Slice(40)),
                    BinaryPrimitives.ReadDoubleLittleEndian(r.Slice(32)),
                    BinaryPrimitives.ReadUInt64LittleEndian(r.Slice(44)),
                    r[52],
                    force64,
                    tracker,
                    remaining);
                if (link == null) return null;
                remaining -= (long)link.Bytes;
                links.Add(link);
            }
            return ScalingBloomFilter.FromLinks(size, options, growth, links, tracker, maxBytes);
        }

        /// <summary>
        /// One <c>BF.SCANDUMP</c> step.
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <param name="iterator">Iterator from the caller.</param>
        /// <param name="nextIterator">Iterator to reply with.</param>
        /// <returns>Bytes to reply with (empty past the end).</returns>
        public static byte[] BloomScanDump(ScalingBloomFilter filter, long iterator, out long nextIterator)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            if (iterator == 0)
            {
                nextIterator = 1;
                return EncodeBloomHeader(filter);
            }
            int linkIx;
            long offset;
            if (!FindBloomLink(filter, iterator, out linkIx, out offset))
            {
                nextIterator = 0;
                return Array.Empty<byte>();
            }
            BloomFilter link = filter.Links[linkIx];
            long length = Math.Min(MaxChunkBytes, (long)link.Bytes - offset);
            byte[] chunk = new byte[length];
            link.Data.CopyTo(offset, chunk);
            nextIterator = iterator + length;
            return chunk;
        }

        /// <summary>
        /// Apply one <c>BF.LOADCHUNK</c> data chunk (<c>SBChain_LoadEncodedChunk</c>; iterator 1 on an empty key is
        /// the header, handled by <see cref="DecodeBloomHeader"/>).
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <param name="iterator">Iterator.</param>
        /// <param name="data">Chunk.</param>
        /// <returns>Null on success, else the Redis error text.</returns>
        public static string? BloomLoadChunk(ScalingBloomFilter filter, long iterator, ReadOnlySpan<byte> data)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            if (iterator <= 0 || (ulong)iterator < (ulong)data.Length) return BloomBadData;
            int linkIx;
            long offset;
            if (!FindBloomLink(filter, iterator - data.Length, out linkIx, out offset)) return BloomNoLink;
            BloomFilter link = filter.Links[linkIx];
            if ((ulong)data.Length > link.Bytes - (ulong)offset) return BloomTooBig;
            link.Data.CopyFrom(offset, data);
            return null;
        }

        /// <summary>
        /// The Cuckoo dump header (<c>fillCFHeader</c>).
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <returns>38 bytes.</returns>
        public static byte[] EncodeCuckooHeader(CuckooFilter filter)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            byte[] buf = new byte[CuckooHeaderBytes];
            Span<byte> s = buf;
            BinaryPrimitives.WriteUInt64LittleEndian(s.Slice(0), filter.NumItems);
            BinaryPrimitives.WriteUInt64LittleEndian(s.Slice(8), filter.NumBuckets);
            BinaryPrimitives.WriteUInt64LittleEndian(s.Slice(16), filter.NumDeletes);
            BinaryPrimitives.WriteUInt64LittleEndian(s.Slice(24), filter.NumFilters);
            BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(32), filter.BucketSize);
            BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(34), filter.MaxIterations);
            BinaryPrimitives.WriteUInt16LittleEndian(s.Slice(36), filter.Expansion);
            return buf;
        }

        /// <summary>
        /// A Cuckoo filter with zeroed sub-filters from a dump header (<c>CFHeader_Load</c>), or null when Redis would
        /// reply <c>Couldn't create filter!</c> (the caller checks the 38-byte length first: <c>Invalid header</c>).
        /// </summary>
        /// <param name="header">Header bytes.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>Filter or null.</returns>
        public static CuckooFilter? DecodeCuckooHeader(ReadOnlySpan<byte> header, ProbabilisticSettings settings)
        {
            if (header.Length != CuckooHeaderBytes) return null;
            return CuckooFilter.FromHeader(
                BinaryPrimitives.ReadUInt64LittleEndian(header.Slice(0)),
                BinaryPrimitives.ReadUInt64LittleEndian(header.Slice(8)),
                BinaryPrimitives.ReadUInt64LittleEndian(header.Slice(16)),
                BinaryPrimitives.ReadUInt64LittleEndian(header.Slice(24)),
                BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(32)),
                BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(34)),
                BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(36)),
                settings,
                null);
        }

        /// <summary>
        /// One <c>CF.SCANDUMP</c> step (position already checked non-negative).
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <param name="position">Position.</param>
        /// <param name="nextPosition">Position to reply with.</param>
        /// <returns>Bytes, or null for a nil reply (empty filter or past the end).</returns>
        public static byte[]? CuckooScanDump(CuckooFilter filter, long position, out long nextPosition)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            nextPosition = 0;
            if (filter.NumItems == 0) return null;
            if (position == 0)
            {
                nextPosition = 1;
                return EncodeCuckooHeader(filter);
            }
            long offset = position - 1;
            long currentSize = 0;
            int ix = 0;
            for (; ix < filter.Filters.Count; ix++)
            {
                currentSize = filter.Filters[ix].ByteLength;
                if (offset < currentSize) break;
                offset -= currentSize;
            }
            if (ix == filter.Filters.Count) return null;
            CuckooSubFilter f = filter.Filters[ix];
            long start;
            long length;
            if (currentSize <= MaxChunkBytes)
            {
                start = 0;
                length = currentSize;
            }
            else
            {
                start = offset;
                length = Math.Min(MaxChunkBytes, currentSize - offset);
            }
            byte[] chunk = new byte[length];
            f.Data.CopyTo(start, chunk);
            nextPosition = position + length;
            return chunk;
        }

        /// <summary>
        /// Apply one <c>CF.LOADCHUNK</c> data chunk (<c>CF_LoadEncodedChunk</c>; position 1 is the header).
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <param name="position">Position.</param>
        /// <param name="data">Chunk.</param>
        /// <returns>False when Redis replies <c>Couldn't load chunk!</c>.</returns>
        public static bool CuckooLoadChunk(CuckooFilter filter, long position, ReadOnlySpan<byte> data)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            if (data.Length == 0 || position <= 0 || (ulong)(position - 1) < (ulong)data.Length) return false;
            long offset = position - data.Length - 1;
            CuckooSubFilter? f = null;
            for (int ix = 0; ix < filter.Filters.Count; ix++)
            {
                f = filter.Filters[ix];
                if (offset < f.ByteLength) break;
                offset -= f.ByteLength;
            }
            if (f == null || f.ByteLength < offset + data.Length) return false;
            f.Data.CopyFrom(offset, data);
            return true;
        }

        /// <summary>
        /// Every <c>BF.SCANDUMP</c> step from iterator 0 until the end.
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <returns>Steps (iterator and data), without the final empty one.</returns>
        public static List<ChunkDumpStep> DumpBloom(ScalingBloomFilter filter)
        {
            List<ChunkDumpStep> steps = new List<ChunkDumpStep>();
            long iter = 0;
            while (true)
            {
                long next;
                byte[] data = BloomScanDump(filter, iter, out next);
                if (next == 0) break;
                steps.Add(new ChunkDumpStep(next, data));
                iter = next;
            }
            return steps;
        }

        /// <summary>
        /// Every <c>CF.SCANDUMP</c> step from position 0 until the end.
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <returns>Steps (position and data), without the final nil one.</returns>
        public static List<ChunkDumpStep> DumpCuckoo(CuckooFilter filter)
        {
            List<ChunkDumpStep> steps = new List<ChunkDumpStep>();
            long pos = 0;
            while (true)
            {
                long next;
                byte[]? data = CuckooScanDump(filter, pos, out next);
                if (data == null) break;
                steps.Add(new ChunkDumpStep(next, data));
                pos = next;
            }
            return steps;
        }

        #endregion

        #region Private-Methods

        private static bool FindBloomLink(ScalingBloomFilter filter, long iterator, out int linkIx, out long offset)
        {
            linkIx = -1;
            offset = 0;
            if (iterator < 1) return false;
            ulong cur = (ulong)(iterator - 1);
            ulong seek = 0;
            for (int i = 0; i < filter.Links.Count; i++)
            {
                ulong bytes = filter.Links[i].Bytes;
                if (seek + bytes > cur)
                {
                    linkIx = i;
                    offset = (long)(cur - seek);
                    return true;
                }
                seek += bytes;
            }
            return false;
        }

        #endregion
    }
}
