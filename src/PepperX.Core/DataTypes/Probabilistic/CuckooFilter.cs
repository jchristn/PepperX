namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using PepperX.Core.Enums;

    /// <summary>
    /// A scalable Cuckoo filter, a port of RedisBloom's <c>CuckooFilter</c> (<c>cuckoo.c</c>): 8-bit fingerprints
    /// (<c>hash % 255 + 1</c> of MurmurHash64A with seed 0), the alternate index <c>i ^ (fp * 0x5bd1e995)</c>, kick-out
    /// insertion with roll-back, sub-filters growing by the (power-of-two) expansion, deletion that compacts when
    /// deletes pass 10% of items, and <c>CF.COMPACT</c>. The value behind <c>CF.*</c> (Redis type <c>MBbloomCF</c>).
    /// <para>Image: the sub-filters' slot arrays in order, which is exactly the data part of a <c>CF.SCANDUMP</c>.</para>
    /// </summary>
    public sealed class CuckooFilter : ProbabilisticSketch
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum ValueType => ValueTypeEnum.CuckooFilter;

        /// <summary>Buckets of the first sub-filter (<c>CF.INFO</c> Number of buckets).</summary>
        public ulong NumBuckets { get; private set; }

        /// <summary>Items inserted minus items deleted.</summary>
        public ulong NumItems { get; private set; }

        /// <summary>Deletes since the last compaction.</summary>
        public ulong NumDeletes { get; private set; }

        /// <summary>Number of sub-filters.</summary>
        public ushort NumFilters => (ushort)_Filters.Count;

        /// <summary>Slots per bucket.</summary>
        public ushort BucketSize { get; private set; }

        /// <summary>Kick-out iterations before growing.</summary>
        public ushort MaxIterations { get; private set; }

        /// <summary>Expansion factor (rounded up to a power of two; 0 means the filter never grows).</summary>
        public ushort Expansion { get; private set; }

        /// <summary>The sub-filters, oldest first.</summary>
        public IReadOnlyList<CuckooSubFilter> Filters => _Filters;

        /// <summary><c>CFMemUsage</c>: the filter (40 bytes), 16 per sub-filter, and the slot arrays.</summary>
        public override long AllocatedBytes
        {
            get
            {
                long size = FilterStructBytes + SubFilterStructBytes * _Filters.Count;
                foreach (CuckooSubFilter f in _Filters) size += f.ByteLength;
                return size;
            }
        }

        /// <inheritdoc/>
        public override long MemberCount => (long)NumItems;

        /// <summary>Size of the C <c>CuckooFilter</c> structure on x86-64.</summary>
        public static long FilterStructBytes => 40;

        /// <summary>Size of the C <c>SubCF</c> structure on x86-64.</summary>
        public static long SubFilterStructBytes => 16;

        /// <summary>Largest bucket count of a sub-filter (56 bits, <c>CF_MAX_NUM_BUCKETS</c>).</summary>
        public static ulong MaxNumBuckets => 0x00FFFFFFFFFFFFFFUL;

        #endregion

        #region Private-Members

        private readonly List<CuckooSubFilter> _Filters = new List<CuckooSubFilter>();
        private readonly List<SketchBytes> _Regions = new List<SketchBytes>();
        private readonly long _MaxBytes;

        #endregion

        #region Constructors-and-Factories

        private CuckooFilter(SketchPageTracker? tracker, long maxBytes) : base(tracker)
        {
            _MaxBytes = maxBytes;
        }

        /// <summary>
        /// Create a filter as <c>CuckooFilter_Init</c> does.
        /// </summary>
        /// <param name="capacity">Capacity.</param>
        /// <param name="bucketSize">Slots per bucket.</param>
        /// <param name="maxIterations">Kick-out iterations.</param>
        /// <param name="expansion">Expansion (rounded up to a power of two).</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>The filter, or null when the allocation is refused.</returns>
        public static CuckooFilter? Create(ulong capacity, ushort bucketSize, ushort maxIterations, ushort expansion, long maxBytes)
        {
            CuckooFilter cf = new CuckooFilter(null, maxBytes);
            cf.Expansion = (ushort)NextPowerOfTwo(expansion);
            cf.BucketSize = bucketSize;
            cf.MaxIterations = maxIterations;
            cf.NumBuckets = NextPowerOfTwo(capacity / bucketSize);
            if (cf.NumBuckets == 0) cf.NumBuckets = 1;
            if (cf.Grow() != 0) return null;
            return cf;
        }

        /// <summary>
        /// A filter from a <c>CF.SCANDUMP</c> header with zeroed sub-filters (<c>CFHeader_Load</c>), or null when
        /// RedisBloom's integrity checks fail or the allocation is refused.
        /// </summary>
        /// <param name="numItems">Items.</param>
        /// <param name="numBuckets">Buckets of the first sub-filter.</param>
        /// <param name="numDeletes">Deletes.</param>
        /// <param name="numFilters">Sub-filter count (only the low 16 bits are kept, as in Redis).</param>
        /// <param name="bucketSize">Slots per bucket.</param>
        /// <param name="maxIterations">Kick-out iterations.</param>
        /// <param name="expansion">Expansion.</param>
        /// <param name="settings">Settings (the bucket size, expansion, and sub-filter ranges).</param>
        /// <param name="tracker">Tracker, or null for a new one.</param>
        /// <returns>Filter or null.</returns>
        public static CuckooFilter? FromHeader(ulong numItems, ulong numBuckets, ulong numDeletes, ulong numFilters, ushort bucketSize, ushort maxIterations, ushort expansion, ProbabilisticSettings settings, SketchPageTracker? tracker)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            ushort filters = (ushort)numFilters;
            if (bucketSize < 1 || bucketSize > ProbabilisticSettings.CuckooBucketSizeMax) return null;
            if (filters < 1) return null;
            if (maxIterations < 1 || maxIterations > ProbabilisticSettings.CuckooMaxIterationsMax) return null;
            if (expansion > ProbabilisticSettings.ExpansionMax) return null;
            if (expansion == 0 && filters > 1) return null;
            if (numBuckets == 0 || numBuckets > MaxNumBuckets || (numBuckets & (numBuckets - 1)) != 0) return null;

            CuckooFilter cf = new CuckooFilter(tracker, settings.MaxSketchBytes);
            cf.NumItems = numItems;
            cf.NumBuckets = numBuckets;
            cf.NumDeletes = numDeletes;
            cf.BucketSize = bucketSize;
            cf.MaxIterations = maxIterations;
            cf.Expansion = expansion;
            long total = 0;
            for (int i = 0; i < filters; i++)
            {
                double scaled = numBuckets * Math.Pow(expansion, i);
                ulong buckets = scaled >= 18446744073709551615.0 ? UInt64.MaxValue : (ulong)scaled;
                buckets &= MaxNumBuckets;
                if (buckets == 0) return null;
                if (bucketSize > UInt64.MaxValue / buckets) return null;
                ulong bytes = buckets * bucketSize;
                if (bytes > (ulong)(settings.MaxSketchBytes - total)) return null;
                total += (long)bytes;
                CuckooSubFilter f = new CuckooSubFilter(buckets, (byte)bucketSize, cf.Pages);
                cf._Filters.Add(f);
                cf._Regions.Add(f.Data);
            }
            cf.Relayout();
            return cf;
        }

        /// <summary>
        /// A filter with zeroed sub-filters of the given bucket counts, as RedisBloom's RDB load builds it (each
        /// sub-filter's bucket count is stored rather than derived from the expansion). The caller has applied
        /// RedisBloom's load checks; this returns null only when the allocation is refused.
        /// </summary>
        /// <param name="numItems">Items.</param>
        /// <param name="numBuckets">Buckets of the first sub-filter (as the header records it).</param>
        /// <param name="numDeletes">Deletes.</param>
        /// <param name="bucketSize">Slots per bucket.</param>
        /// <param name="maxIterations">Kick-out iterations.</param>
        /// <param name="expansion">Expansion.</param>
        /// <param name="subFilterBuckets">Bucket count of each sub-filter, in order (at least one).</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>Filter or null.</returns>
        public static CuckooFilter? FromSubFilters(ulong numItems, ulong numBuckets, ulong numDeletes, ushort bucketSize, ushort maxIterations, ushort expansion, IReadOnlyList<ulong> subFilterBuckets, long maxBytes)
        {
            if (subFilterBuckets == null) throw new ArgumentNullException(nameof(subFilterBuckets));
            if (subFilterBuckets.Count == 0 || bucketSize < 1 || bucketSize > ProbabilisticSettings.CuckooBucketSizeMax) throw new ArgumentOutOfRangeException(nameof(subFilterBuckets));
            CuckooFilter cf = new CuckooFilter(null, maxBytes);
            cf.NumItems = numItems;
            cf.NumBuckets = numBuckets;
            cf.NumDeletes = numDeletes;
            cf.BucketSize = bucketSize;
            cf.MaxIterations = maxIterations;
            cf.Expansion = expansion;
            long total = 0;
            foreach (ulong buckets in subFilterBuckets)
            {
                if (buckets == 0 || buckets > MaxNumBuckets) throw new ArgumentOutOfRangeException(nameof(subFilterBuckets));
                if (bucketSize > UInt64.MaxValue / buckets) return null;
                ulong bytes = buckets * bucketSize;
                if (bytes > (ulong)(maxBytes - total)) return null;
                total += (long)bytes;
                CuckooSubFilter f = new CuckooSubFilter(buckets, (byte)bucketSize, cf.Pages);
                cf._Filters.Add(f);
                cf._Regions.Add(f.Data);
            }
            cf.Relayout();
            return cf;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The hash of an item (<c>CUCKOO_GEN_HASH</c>: MurmurHash64A with seed 0).
        /// </summary>
        /// <param name="item">Item bytes.</param>
        /// <returns>Hash.</returns>
        public static ulong Hash(ReadOnlySpan<byte> item)
        {
            return MurmurHash64A.Hash(item, 0);
        }

        /// <summary>
        /// Insert (<c>CuckooFilter_Insert</c>).
        /// </summary>
        /// <param name="hash">Item hash.</param>
        /// <returns>Status.</returns>
        public CuckooInsertStatusEnum Insert(ulong hash)
        {
            byte fp;
            ulong h1;
            ulong h2;
            LookupParams(hash, out fp, out h1, out h2);
            return InsertFingerprint(fp, h1, h2);
        }

        /// <summary>
        /// Insert unless possibly present (<c>CuckooFilter_InsertUnique</c>).
        /// </summary>
        /// <param name="hash">Item hash.</param>
        /// <returns>Status.</returns>
        public CuckooInsertStatusEnum InsertUnique(ulong hash)
        {
            byte fp;
            ulong h1;
            ulong h2;
            LookupParams(hash, out fp, out h1, out h2);
            if (CheckFingerprint(fp, h1, h2)) return CuckooInsertStatusEnum.Exists;
            return InsertFingerprint(fp, h1, h2);
        }

        /// <summary>
        /// Whether the item may be present (<c>CuckooFilter_Check</c>).
        /// </summary>
        /// <param name="hash">Item hash.</param>
        /// <returns>True when possibly present.</returns>
        public bool Check(ulong hash)
        {
            byte fp;
            ulong h1;
            ulong h2;
            LookupParams(hash, out fp, out h1, out h2);
            return CheckFingerprint(fp, h1, h2);
        }

        /// <summary>
        /// Count fingerprint matches in both buckets of every sub-filter (<c>CuckooFilter_Count</c>).
        /// </summary>
        /// <param name="hash">Item hash.</param>
        /// <returns>Count.</returns>
        public ulong Count(ulong hash)
        {
            byte fp;
            ulong h1;
            ulong h2;
            LookupParams(hash, out fp, out h1, out h2);
            ulong total = 0;
            foreach (CuckooSubFilter f in _Filters)
            {
                total += BucketCount(f, Index(f, h1), fp) + BucketCount(f, Index(f, h2), fp);
            }
            return total;
        }

        /// <summary>
        /// Delete one copy of the fingerprint, newest sub-filter first (<c>CuckooFilter_Delete</c>), compacting
        /// when deletes pass 10% of the items and there is more than one sub-filter.
        /// </summary>
        /// <param name="hash">Item hash.</param>
        /// <returns>True when a fingerprint was removed.</returns>
        public bool Delete(ulong hash)
        {
            byte fp;
            ulong h1;
            ulong h2;
            LookupParams(hash, out fp, out h1, out h2);
            for (int i = _Filters.Count; i > 0; i--)
            {
                CuckooSubFilter f = _Filters[i - 1];
                if (BucketDelete(f, Index(f, h1), fp) || BucketDelete(f, Index(f, h2), fp))
                {
                    NumItems--;
                    NumDeletes++;
                    if (_Filters.Count > 1 && NumDeletes > (double)NumItems * 0.10) Compact(false);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Move fingerprints into older sub-filters and free emptied newest sub-filters
        /// (<c>CuckooFilter_Compact</c>; <c>CF.COMPACT</c> passes true).
        /// </summary>
        /// <param name="continueAfterFailure">Keep going after a sub-filter could not be emptied.</param>
        public void Compact(bool continueAfterFailure)
        {
            for (int i = _Filters.Count - 1; i > 0; i--)
            {
                if (!CompactSingle(i) && !continueAfterFailure) break;
            }
            NumDeletes = 0;
        }

        /// <summary>
        /// Restore the counters from a header (used by <c>CF.LOADCHUNK</c> paths that rebuild a filter).
        /// </summary>
        /// <param name="numItems">Items.</param>
        /// <param name="numDeletes">Deletes.</param>
        public void SetCounters(ulong numItems, ulong numDeletes)
        {
            NumItems = numItems;
            NumDeletes = numDeletes;
        }

        /// <inheritdoc/>
        public override void WriteParameters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("NumBuckets", NumBuckets);
            writer.WriteNumber("BucketSize", BucketSize);
            writer.WriteNumber("MaxIterations", MaxIterations);
            writer.WriteNumber("Expansion", Expansion);
            writer.WriteEndObject();
        }

        /// <inheritdoc/>
        public override void WriteCounters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("NumItems", NumItems);
            writer.WriteNumber("NumDeletes", NumDeletes);
            writer.WriteNumber("NumFilters", NumFilters);
            writer.WriteEndObject();
        }

        /// <summary>
        /// Rebuild a filter from its stored header and image.
        /// </summary>
        /// <param name="parameters">Parameters object.</param>
        /// <param name="counters">Counters object.</param>
        /// <param name="image">Image source.</param>
        /// <param name="tracker">Tracker.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>Filter.</returns>
        public static CuckooFilter Load(JsonElement parameters, JsonElement counters, SketchImageSource image, SketchPageTracker tracker, ProbabilisticSettings settings)
        {
            CuckooFilter? cf = FromHeader(
                counters.GetProperty("NumItems").GetUInt64(), parameters.GetProperty("NumBuckets").GetUInt64(), counters.GetProperty("NumDeletes").GetUInt64(),
                counters.GetProperty("NumFilters").GetUInt64(), parameters.GetProperty("BucketSize").GetUInt16(), parameters.GetProperty("MaxIterations").GetUInt16(),
                parameters.GetProperty("Expansion").GetUInt16(), settings, tracker);
            if (cf == null) throw new FormatException("Invalid Cuckoo filter header.");
            foreach (CuckooSubFilter f in cf._Filters) f.Data.Load(image);
            return cf;
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override IReadOnlyList<SketchBytes> Regions => _Regions;

        #endregion

        #region Private-Methods

        private static ulong NextPowerOfTwo(ulong n)
        {
            n--;
            n |= n >> 1;
            n |= n >> 2;
            n |= n >> 4;
            n |= n >> 8;
            n |= n >> 16;
            n |= n >> 32;
            n++;
            return n;
        }

        private static ulong AltHash(byte fp, ulong index)
        {
            return index ^ ((ulong)fp * 0x5bd1e995UL);
        }

        private static void LookupParams(ulong hash, out byte fp, out ulong h1, out ulong h2)
        {
            fp = (byte)(hash % 255 + 1);
            h1 = hash;
            h2 = AltHash(fp, h1);
        }

        private static long Index(CuckooSubFilter f, ulong hash)
        {
            return (uint)((hash % f.NumBuckets) * f.BucketSize);
        }

        private int Grow()
        {
            if (_Filters.Count == UInt16.MaxValue) return -1;
            double growthD = Math.Pow(Expansion, _Filters.Count);
            ulong growth = growthD >= 18446744073709551615.0 ? UInt64.MaxValue : (ulong)growthD;
            if (growth > MaxNumBuckets / NumBuckets) return -1;
            ulong buckets = NumBuckets * growth;
            if (BucketSize > UInt64.MaxValue / buckets) return -1;
            long current = 0;
            foreach (CuckooSubFilter existing in _Filters) current += existing.ByteLength;
            if (buckets * BucketSize > (ulong)(_MaxBytes - current)) return -1;
            CuckooSubFilter f = new CuckooSubFilter(buckets, (byte)BucketSize, Pages);
            _Filters.Add(f);
            _Regions.Add(f.Data);
            Relayout();
            return 0;
        }

        private bool CheckFingerprint(byte fp, ulong h1, ulong h2)
        {
            foreach (CuckooSubFilter f in _Filters)
            {
                if (BucketFind(f, Index(f, h1), fp) || BucketFind(f, Index(f, h2), fp)) return true;
            }
            return false;
        }

        private CuckooInsertStatusEnum InsertFingerprint(byte fp, ulong h1, ulong h2)
        {
            while (true)
            {
                for (int i = _Filters.Count - 1; i >= 0; i--)
                {
                    long slot = FindAvailable(_Filters[i], h1, h2);
                    if (slot >= 0)
                    {
                        _Filters[i].Data.SetByte(slot, fp);
                        NumItems++;
                        return CuckooInsertStatusEnum.Inserted;
                    }
                }

                if (KickOutInsert(_Filters[_Filters.Count - 1], fp, h1))
                {
                    NumItems++;
                    return CuckooInsertStatusEnum.Inserted;
                }

                if (Expansion == 0) return CuckooInsertStatusEnum.NoSpace;
                if (Grow() != 0) return CuckooInsertStatusEnum.MemAllocFailed;
            }
        }

        private static long FindAvailable(CuckooSubFilter f, ulong h1, ulong h2)
        {
            long slot = BucketFindAvailable(f, Index(f, h1));
            if (slot >= 0) return slot;
            return BucketFindAvailable(f, Index(f, h2));
        }

        private static long BucketFindAvailable(CuckooSubFilter f, long start)
        {
            for (int i = 0; i < f.BucketSize; i++)
            {
                if (f.Data.GetByte(start + i) == 0) return start + i;
            }
            return -1;
        }

        private static bool BucketFind(CuckooSubFilter f, long start, byte fp)
        {
            for (int i = 0; i < f.BucketSize; i++)
            {
                if (f.Data.GetByte(start + i) == fp) return true;
            }
            return false;
        }

        private static bool BucketDelete(CuckooSubFilter f, long start, byte fp)
        {
            for (int i = 0; i < f.BucketSize; i++)
            {
                if (f.Data.GetByte(start + i) == fp)
                {
                    f.Data.SetByte(start + i, 0);
                    return true;
                }
            }
            return false;
        }

        private static ulong BucketCount(CuckooSubFilter f, long start, byte fp)
        {
            ulong n = 0;
            for (int i = 0; i < f.BucketSize; i++)
            {
                if (f.Data.GetByte(start + i) == fp) n++;
            }
            return n;
        }

        private bool KickOutInsert(CuckooSubFilter f, byte fp, ulong h1)
        {
            ushort maxIterations = MaxIterations;
            ulong numBuckets = f.NumBuckets;
            ushort bucketSize = BucketSize;
            uint victim = 0;
            ulong ii = h1 % numBuckets;

            ushort counter = 0;
            while (counter++ < maxIterations)
            {
                long bucket = (long)(ii * bucketSize);
                byte displaced = f.Data.GetByte(bucket + victim);
                f.Data.SetByte(bucket + victim, fp);
                fp = displaced;
                ii = AltHash(fp, ii) % numBuckets;
                long empty = BucketFindAvailable(f, (long)(ii * bucketSize));
                if (empty >= 0)
                {
                    f.Data.SetByte(empty, fp);
                    return true;
                }
                victim = (victim + 1) % bucketSize;
            }

            counter = 0;
            while (counter++ < maxIterations)
            {
                victim = (victim + bucketSize - 1) % bucketSize;
                ii = AltHash(fp, ii) % numBuckets;
                long bucket = (long)(ii * bucketSize);
                byte displaced = f.Data.GetByte(bucket + victim);
                f.Data.SetByte(bucket + victim, fp);
                fp = displaced;
            }
            return false;
        }

        private bool CompactSingle(int filterIx)
        {
            CuckooSubFilter current = _Filters[filterIx];
            bool ok = true;
            for (ulong bucketIx = 0; bucketIx < current.NumBuckets; bucketIx++)
            {
                for (int slotIx = 0; slotIx < current.BucketSize; slotIx++)
                {
                    long at = (long)(bucketIx * current.BucketSize) + slotIx;
                    byte fp = current.Data.GetByte(at);
                    if (fp == 0) continue;
                    ulong h1 = bucketIx;
                    ulong h2 = AltHash(fp, bucketIx);
                    bool moved = false;
                    for (int i = 0; i < filterIx; i++)
                    {
                        long slot = FindAvailable(_Filters[i], h1, h2);
                        if (slot >= 0)
                        {
                            _Filters[i].Data.SetByte(slot, fp);
                            current.Data.SetByte(at, 0);
                            moved = true;
                            break;
                        }
                    }
                    if (!moved) ok = false;
                }
            }
            if (ok && filterIx == _Filters.Count - 1)
            {
                _Filters.RemoveAt(filterIx);
                _Regions.RemoveAt(filterIx);
                Relayout();
                MarkTruncated(current.Data.BaseOffset);
            }
            return ok;
        }

        #endregion
    }
}
