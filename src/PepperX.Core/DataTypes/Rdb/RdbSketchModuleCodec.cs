namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Text.Json;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;

    /// <summary>
    /// The module value Redis 8.12.1 writes for Bloom (<c>MBbloom--</c>), Cuckoo (<c>MBbloomCF</c>), Count-min
    /// (<c>CMSk-TYPE</c>), Top-K (<c>TopK-TYPE</c>), and t-digest (<c>TDIS-TYPE</c>), to and from the PepperX envelope.
    /// <para>
    /// Encoding writes RedisBloom 8.12's current encoding versions (Bloom 4, Cuckoo 4, Count-min 1, Top-K 0,
    /// t-digest 0) with its items in its order (<c>BFRdbSave</c>, <c>CFRdbSave</c>, <c>CMSRdbSave</c>,
    /// <c>TopKRdbSave</c>, <c>TDigestRdbSave</c>), so a payload is byte-identical to Redis's for the same sketch.
    /// Two things Redis writes are not values: a Top-K heap bucket carries the item's pointer, written here as zero
    /// (Redis ignores it on load), and t-digest compresses before saving, which this codec does on a copy.
    /// </para>
    /// <para>
    /// Decoding accepts every encoding version RedisBloom's loaders accept (Bloom 0 to 4, Cuckoo 0 to 4, Count-min
    /// 0 and 1, Top-K 0, t-digest any) and applies their checks, raising <see cref="RdbFormatException"/> where Redis
    /// replies <c>ERR Bad data format</c>.
    /// </para>
    /// </summary>
    public static class RdbSketchModuleCodec
    {
        #region Public-Members

        /// <summary>
        /// Bloom encoding version written (<c>BF_MIN_GROWTH_ENC</c>, the highest Redis loads).
        /// </summary>
        public static int BloomEncodingVersion => 4;

        /// <summary>
        /// Cuckoo encoding version written (<c>CF_MIN_EXPANSION_VERSION</c>).
        /// </summary>
        public static int CuckooEncodingVersion => 4;

        /// <summary>
        /// Count-min encoding version written (<c>CMS_ENC_VER</c>).
        /// </summary>
        public static int CountMinEncodingVersion => 1;

        /// <summary>
        /// Top-K encoding version written (<c>TOPK_ENC_VER</c>).
        /// </summary>
        public static int TopKEncodingVersion => 0;

        /// <summary>
        /// t-digest encoding version written (<c>TDIGEST_ENC_VER</c>; its loader ignores the version).
        /// </summary>
        public static int TDigestEncodingVersion => 0;

        /// <summary>
        /// Size of one Top-K heap bucket in Redis's saved heap (<c>sizeof(HeapBucket)</c>: fingerprint, item length,
        /// item pointer, count, padding).
        /// </summary>
        public static int TopKHeapBucketBytes => 24;

        #endregion

        #region Private-Members

        private static readonly ulong _CuckooMaxNumBuckets = 0x00FFFFFFFFFFFFFFUL;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode an envelope as Redis's module value.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <returns>Module value.</returns>
        public static RdbModuleValue Encode(SketchEnvelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            switch (envelope.Sketch)
            {
                case ScalingBloomFilter bloom:
                    return EncodeBloom(bloom);
                case CuckooFilter cuckoo:
                    return EncodeCuckoo(cuckoo);
                case CountMinSketch cms:
                    return EncodeCountMin(cms);
                case TopK topk:
                    return EncodeTopK(topk);
                case TDigest digest:
                    return EncodeTDigest(digest);
                default:
                    throw new ArgumentException("Unknown sketch type.", nameof(envelope));
            }
        }

        /// <summary>
        /// Decode Redis's module value.
        /// </summary>
        /// <param name="module">Module value.</param>
        /// <returns>Envelope.</returns>
        /// <exception cref="RdbFormatException">The value does not load.</exception>
        public static SketchEnvelope Decode(RdbModuleValue module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            ItemReader r = new ItemReader(module);
            ProbabilisticSketch sketch;
            try
            {
                switch (module.TypeName)
                {
                    case "MBbloom--":
                        sketch = DecodeBloom(r, module.EncodingVersion);
                        break;
                    case "MBbloomCF":
                        sketch = DecodeCuckoo(r, module.EncodingVersion);
                        break;
                    case "CMSk-TYPE":
                        sketch = DecodeCountMin(r, module.EncodingVersion);
                        break;
                    case "TopK-TYPE":
                        sketch = DecodeTopK(r, module.EncodingVersion);
                        break;
                    case "TDIS-TYPE":
                        sketch = DecodeTDigest(r);
                        break;
                    default:
                        throw new RdbFormatException("Module type " + module.TypeName + " is not a sketch.");
                }
            }
            catch (FormatException e)
            {
                throw new RdbFormatException(e.Message);
            }
            r.End();
            return new SketchEnvelope(sketch);
        }

        #endregion

        #region Private-Methods-Bloom

        private static RdbModuleValue EncodeBloom(ScalingBloomFilter sb)
        {
            RdbModuleValue m = new RdbModuleValue { TypeName = "MBbloom--", EncodingVersion = BloomEncodingVersion };
            m.Items.Add(RdbModuleItem.Unsigned(sb.Size));
            m.Items.Add(RdbModuleItem.Unsigned((ulong)sb.Links.Count));
            m.Items.Add(RdbModuleItem.Unsigned((ulong)(uint)sb.Options));
            m.Items.Add(RdbModuleItem.Unsigned(sb.Growth));
            foreach (BloomFilter link in sb.Links)
            {
                m.Items.Add(RdbModuleItem.Unsigned(link.Entries));
                m.Items.Add(RdbModuleItem.FromDouble(link.Error));
                m.Items.Add(RdbModuleItem.Unsigned(link.Hashes));
                m.Items.Add(RdbModuleItem.FromDouble(link.BitsPerEntry));
                m.Items.Add(RdbModuleItem.Unsigned(link.Bits));
                m.Items.Add(RdbModuleItem.Unsigned(link.N2));
                byte[] data = new byte[link.Data.Length];
                link.Data.CopyTo(0, data);
                m.Items.Add(RdbModuleItem.FromBytes(data));
                m.Items.Add(RdbModuleItem.Unsigned(link.Size));
            }
            return m;
        }

        private static ScalingBloomFilter DecodeBloom(ItemReader r, int encver)
        {
            if (encver > 4) throw new RdbFormatException("Bloom encoding version " + encver + " is newer than RedisBloom loads.");
            ulong size = r.Unsigned();
            ulong nfilters = r.Unsigned();
            if (nfilters == 0 || nfilters > Int32.MaxValue) throw new RdbFormatException("Invalid Bloom filter count.");
            ulong options = 0;
            if (encver >= 2)
            {
                options = r.Unsigned();
                if (options > UInt32.MaxValue) throw new RdbFormatException("Invalid Bloom options.");
            }
            ulong growth = 2;
            if (encver >= 4)
            {
                growth = r.Unsigned();
                if (growth > UInt32.MaxValue) throw new RdbFormatException("Invalid Bloom expansion.");
            }
            uint known = (uint)(BloomOptionsEnum.NoRound | BloomOptionsEnum.EntriesIsBits | BloomOptionsEnum.Force64 | BloomOptionsEnum.NoScaling);
            bool scaling = (options & (ulong)BloomOptionsEnum.NoScaling) == 0;
            if ((options & ~(ulong)known) != 0 || (scaling && growth == 0)) throw new RdbFormatException("Invalid Bloom options.");
            bool force64 = (options & (ulong)BloomOptionsEnum.Force64) != 0;

            long maxBytes = ProbabilisticSettings.Default.MaxSketchBytes;
            long remaining = maxBytes;
            SketchPageTracker tracker = ScalingBloomFilter.NewTracker();
            List<BloomFilter> links = new List<BloomFilter>();
            MemoryStream image = new MemoryStream();
            for (ulong i = 0; i < nfilters; i++)
            {
                ulong entries = r.Unsigned();
                double error = r.Double();
                ulong hashes = r.Unsigned();
                double bpe = r.Double();
                if (hashes > UInt32.MaxValue || !Double.IsFinite(error) || !Double.IsFinite(bpe) || error <= 0 || error >= 1.0 || bpe <= 0)
                {
                    throw new RdbFormatException("Invalid Bloom link header.");
                }
                ulong bits;
                byte n2 = 0;
                if (encver == 0)
                {
                    double serialized = (double)entries * bpe;
                    if (!Double.IsFinite(serialized) || serialized <= 0 || serialized >= 18446744073709551615.0) throw new RdbFormatException("Invalid Bloom bit count.");
                    bits = (ulong)serialized;
                }
                else
                {
                    bits = r.Unsigned();
                    ulong n2Value = r.Unsigned();
                    if (n2Value > 63) throw new RdbFormatException("Invalid Bloom bit exponent.");
                    n2 = (byte)n2Value;
                }
                byte[] data = r.Bytes();
                if (data.Length == 0) throw new RdbFormatException("Empty Bloom bit array.");
                if (encver == 0)
                {
                    if ((double)data.Length < Math.Ceiling(bits / 8.0)) throw new RdbFormatException("Short Bloom bit array.");
                }
                else if (bits != (ulong)data.Length * 8)
                {
                    throw new RdbFormatException("Bloom bit count does not match the array.");
                }
                ulong linkSize = r.Unsigned();
                if (linkSize > entries) throw new RdbFormatException("Bloom link holds more items than its capacity.");
                BloomFilter? link = BloomFilter.FromHeader((ulong)data.Length, bits, linkSize, error, (uint)hashes, bpe, entries, n2, force64, tracker, remaining);
                if (link == null) throw new RdbFormatException("Invalid Bloom link.");
                remaining -= data.Length;
                links.Add(link);
                image.Write(data, 0, data.Length);
            }
            ScalingBloomFilter? sb = ScalingBloomFilter.FromLinks(size, (uint)options, (uint)growth, links, tracker, maxBytes);
            if (sb == null) throw new RdbFormatException("Invalid Bloom filter.");
            if (scaling && links[links.Count - 1].Entries > UInt64.MaxValue / growth) throw new RdbFormatException("Bloom capacity overflows.");
            sb.LoadImage(SketchImageSource.FromBytes(image.ToArray()));
            return sb;
        }

        #endregion

        #region Private-Methods-Cuckoo

        private static RdbModuleValue EncodeCuckoo(CuckooFilter cf)
        {
            RdbModuleValue m = new RdbModuleValue { TypeName = "MBbloomCF", EncodingVersion = CuckooEncodingVersion };
            m.Items.Add(RdbModuleItem.Unsigned(cf.NumFilters));
            m.Items.Add(RdbModuleItem.Unsigned(cf.NumBuckets));
            m.Items.Add(RdbModuleItem.Unsigned(cf.NumItems));
            m.Items.Add(RdbModuleItem.Unsigned(cf.NumDeletes));
            m.Items.Add(RdbModuleItem.Unsigned(cf.BucketSize));
            m.Items.Add(RdbModuleItem.Unsigned(cf.MaxIterations));
            m.Items.Add(RdbModuleItem.Unsigned(cf.Expansion));
            foreach (CuckooSubFilter f in cf.Filters)
            {
                m.Items.Add(RdbModuleItem.Unsigned(f.NumBuckets));
                byte[] data = new byte[f.Data.Length];
                f.Data.CopyTo(0, data);
                m.Items.Add(RdbModuleItem.FromBytes(data));
            }
            return m;
        }

        private static CuckooFilter DecodeCuckoo(ItemReader r, int encver)
        {
            if (encver > 4) throw new RdbFormatException("Cuckoo encoding version " + encver + " is newer than RedisBloom loads.");
            ulong numFilters = r.Unsigned();
            ulong numBuckets = r.Unsigned();
            if (numFilters == 0 || numFilters > UInt16.MaxValue || numBuckets == 0 || numBuckets > _CuckooMaxNumBuckets) throw new RdbFormatException("Invalid Cuckoo header.");
            ulong numItems = r.Unsigned();
            ulong numDeletes = 0;
            ulong bucketSize;
            ulong maxIterations;
            ulong expansion;
            ProbabilisticSettings settings = ProbabilisticSettings.Default;
            if (encver < 4)
            {
                // Older versions kept none of these: RedisBloom uses its configured values.
                bucketSize = (ulong)settings.CuckooBucketSize;
                maxIterations = (ulong)settings.CuckooMaxIterations;
                expansion = (ulong)settings.CuckooExpansion;
            }
            else
            {
                numDeletes = r.Unsigned();
                bucketSize = r.Unsigned();
                maxIterations = r.Unsigned();
                expansion = r.Unsigned();
                if (bucketSize > UInt16.MaxValue || maxIterations > UInt16.MaxValue || expansion > UInt16.MaxValue) throw new RdbFormatException("Invalid Cuckoo parameters.");
            }

            // CuckooFilter_ValidateIntegrity: each setting within its configuration range.
            if (bucketSize < 1 || bucketSize > (ulong)ProbabilisticSettings.CuckooBucketSizeMax
                || numFilters > (ulong)ProbabilisticSettings.CuckooMaxExpansionsMax
                || maxIterations < 1 || maxIterations > (ulong)ProbabilisticSettings.CuckooMaxIterationsMax
                || expansion > (ulong)ProbabilisticSettings.ExpansionMax
                || (expansion == 0 && numFilters > 1)
                || (numBuckets & (numBuckets - 1)) != 0)
            {
                throw new RdbFormatException("Invalid Cuckoo parameters.");
            }

            List<ulong> sizes = new List<ulong>();
            List<byte[]> datas = new List<byte[]>();
            for (ulong i = 0; i < numFilters; i++)
            {
                ulong sub = numBuckets;
                if (encver >= 4)
                {
                    sub = r.Unsigned();
                    if (sub == 0 || sub > _CuckooMaxNumBuckets || (sub & (sub - 1)) != 0) throw new RdbFormatException("Invalid Cuckoo sub-filter size.");
                }
                byte[] data = r.Bytes();
                if (bucketSize > UInt64.MaxValue / sub || (ulong)data.Length != bucketSize * sub) throw new RdbFormatException("Cuckoo sub-filter length does not match.");
                sizes.Add(sub);
                datas.Add(data);
            }
            CuckooFilter? cf = CuckooFilter.FromSubFilters(numItems, numBuckets, numDeletes, (ushort)bucketSize, (ushort)maxIterations, (ushort)expansion, sizes, settings.MaxSketchBytes);
            if (cf == null) throw new RdbFormatException("The Cuckoo filter is too large.");
            for (int i = 0; i < datas.Count; i++) cf.Filters[i].Data.CopyFrom(0, datas[i]);
            return cf;
        }

        #endregion

        #region Private-Methods-CountMin

        private static RdbModuleValue EncodeCountMin(CountMinSketch cms)
        {
            RdbModuleValue m = new RdbModuleValue { TypeName = "CMSk-TYPE", EncodingVersion = CountMinEncodingVersion };
            m.Items.Add(RdbModuleItem.Unsigned(cms.Width));
            m.Items.Add(RdbModuleItem.Unsigned(cms.Depth));
            m.Items.Add(RdbModuleItem.Unsigned(cms.Counter));
            m.Items.Add(RdbModuleItem.Unsigned(cms.CellSize));
            m.Items.Add(RdbModuleItem.FromBytes(cms.GetImage()));
            return m;
        }

        private static CountMinSketch DecodeCountMin(ItemReader r, int encver)
        {
            if (encver > 1) throw new RdbFormatException("Count-min encoding version " + encver + " is newer than RedisBloom loads.");
            ulong width = r.Unsigned();
            ulong depth = r.Unsigned();
            ulong counter = r.Unsigned();
            ulong cellSize = (ulong)CountMinSketch.DefaultCellSize;
            if (encver >= 1) cellSize = r.Unsigned();
            if (!CountMinSketch.IsValidCellSize(cellSize > 8 ? 0 : (long)cellSize)) throw new RdbFormatException("Invalid count-min cell size.");
            if (width == 0 || depth == 0 || width > UInt64.MaxValue / depth || width * depth > UInt64.MaxValue / cellSize) throw new RdbFormatException("Invalid count-min dimensions.");
            byte[] cells = r.Bytes();
            if ((ulong)cells.Length != width * depth * cellSize) throw new RdbFormatException("Count-min array length does not match.");
            if (counter > (ulong)Int64.MaxValue) throw new RdbFormatException("Count-min total overflows.");
            JsonDocument parameters = Json(w =>
            {
                w.WriteNumber("Width", width);
                w.WriteNumber("Depth", depth);
                w.WriteNumber("CellSize", cellSize);
            });
            JsonDocument counters = Json(w => w.WriteNumber("Count", counter));
            return CountMinSketch.Load(parameters.RootElement, counters.RootElement, SketchImageSource.FromBytes(cells), new SketchPageTracker(), ProbabilisticSettings.Default.MaxSketchBytes);
        }

        #endregion

        #region Private-Methods-TopK

        private static RdbModuleValue EncodeTopK(TopK topk)
        {
            RdbModuleValue m = new RdbModuleValue { TypeName = "TopK-TYPE", EncodingVersion = TopKEncodingVersion };
            m.Items.Add(RdbModuleItem.Unsigned(topk.K));
            m.Items.Add(RdbModuleItem.Unsigned(topk.Width));
            m.Items.Add(RdbModuleItem.Unsigned(topk.Depth));
            m.Items.Add(RdbModuleItem.FromDouble(topk.Decay));

            // PepperX's image: the buckets (fingerprint, count) exactly as Redis lays them out, then the heap as
            // 12-byte slots (fingerprint, count, item length or UInt32.MaxValue for none) and the item bytes.
            byte[] image = topk.GetImage();
            int bucketBytes = (int)(8L * topk.Width * topk.Depth);
            m.Items.Add(RdbModuleItem.FromBytes(image.AsSpan(0, bucketBytes).ToArray()));
            ReadOnlySpan<byte> slots = image.AsSpan(bucketBytes);
            byte[] heap = new byte[TopKHeapBucketBytes * (int)topk.K];
            List<byte[]> items = new List<byte[]>();
            int itemAt = 12 * (int)topk.K;
            for (int i = 0; i < topk.K; i++)
            {
                uint fp = BinaryPrimitives.ReadUInt32LittleEndian(slots.Slice(i * 12));
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(slots.Slice(i * 12 + 4));
                uint len = BinaryPrimitives.ReadUInt32LittleEndian(slots.Slice(i * 12 + 8));
                byte[] saved;
                uint itemLength = 0;
                if (len == UInt32.MaxValue)
                {
                    saved = new byte[1];
                }
                else
                {
                    ReadOnlySpan<byte> item = slots.Slice(itemAt, (int)len);
                    itemAt += (int)len;
                    // TopKRdbSave writes strlen(item) + 1 bytes.
                    int nul = item.IndexOf((byte)0);
                    if (nul >= 0) item = item.Slice(0, nul);
                    saved = new byte[item.Length + 1];
                    item.CopyTo(saved);
                    itemLength = (uint)item.Length;
                }
                Span<byte> bucket = heap.AsSpan(i * TopKHeapBucketBytes, TopKHeapBucketBytes);
                BinaryPrimitives.WriteUInt32LittleEndian(bucket, fp);
                BinaryPrimitives.WriteUInt32LittleEndian(bucket.Slice(4), itemLength);
                BinaryPrimitives.WriteUInt32LittleEndian(bucket.Slice(16), count);
                items.Add(saved);
            }
            m.Items.Add(RdbModuleItem.FromBytes(heap));
            foreach (byte[] item in items) m.Items.Add(RdbModuleItem.FromBytes(item));
            return m;
        }

        private static TopK DecodeTopK(ItemReader r, int encver)
        {
            if (encver > 0) throw new RdbFormatException("Top-K encoding version " + encver + " is newer than RedisBloom loads.");
            ulong k64 = r.Unsigned();
            ulong width64 = r.Unsigned();
            ulong depth64 = r.Unsigned();
            double decay = r.Double();
            // TopKRdbLoad keeps the low 32 bits of each.
            uint k = (uint)k64;
            uint width = (uint)width64;
            uint depth = (uint)depth64;
            if (k == 0 || width == 0 || depth == 0) throw new RdbFormatException("Invalid Top-K dimensions.");
            byte[] buckets = r.Bytes();
            if ((ulong)buckets.LongLength != 8UL * width * depth) throw new RdbFormatException("Top-K bucket array length does not match.");
            byte[] heap = r.Bytes();
            if ((ulong)heap.LongLength != (ulong)TopKHeapBucketBytes * k) throw new RdbFormatException("Top-K heap length does not match.");
            // RedisBloom does not check the decay; PepperX's sketch needs it in (0, 1], which every TOPK.RESERVE gives.
            if (!(decay > 0 && decay <= 1)) throw new RdbFormatException("Top-K decay is outside (0, 1].");

            MemoryStream slots = new MemoryStream();
            MemoryStream itemBytes = new MemoryStream();
            byte[] slot = new byte[12];
            for (int i = 0; i < k; i++)
            {
                byte[] item = r.Bytes();
                if (item.Length == 0 || item[item.Length - 1] != 0) throw new RdbFormatException("A Top-K item is not NUL-terminated.");
                uint fp = BinaryPrimitives.ReadUInt32LittleEndian(heap.AsSpan(i * TopKHeapBucketBytes));
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(heap.AsSpan(i * TopKHeapBucketBytes + 16));
                BinaryPrimitives.WriteUInt32LittleEndian(slot.AsSpan(0), fp);
                BinaryPrimitives.WriteUInt32LittleEndian(slot.AsSpan(4), count);
                if (item.Length == 1 && count == 0)
                {
                    // An unused slot: TopKRdbSave writes a lone NUL for it.
                    BinaryPrimitives.WriteUInt32LittleEndian(slot.AsSpan(8), UInt32.MaxValue);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(slot.AsSpan(8), (uint)(item.Length - 1));
                    itemBytes.Write(item, 0, item.Length - 1);
                }
                slots.Write(slot, 0, slot.Length);
            }
            itemBytes.Position = 0;
            itemBytes.CopyTo(slots);
            long heapBytes = slots.Length;
            MemoryStream image = new MemoryStream();
            image.Write(buckets, 0, buckets.Length);
            slots.Position = 0;
            slots.CopyTo(image);
            JsonDocument parameters = Json(w =>
            {
                w.WriteNumber("K", k);
                w.WriteNumber("Width", width);
                w.WriteNumber("Depth", depth);
                w.WriteNumber("Decay", decay);
            });
            JsonDocument counters = Json(w => w.WriteNumber("HeapBytes", heapBytes));
            return TopK.Load(parameters.RootElement, counters.RootElement, SketchImageSource.FromBytes(image.ToArray()), new SketchPageTracker(), ProbabilisticSettings.Default.MaxSketchBytes);
        }

        #endregion

        #region Private-Methods-TDigest

        private static RdbModuleValue EncodeTDigest(TDigest live)
        {
            // TDigestRdbSave compresses first, so the payload never holds unmerged nodes; compress a copy.
            TDigest t = TDigest.Load(
                JsonDocument.Parse(live.GetParametersJson()).RootElement,
                JsonDocument.Parse(live.GetCountersJson()).RootElement,
                SketchImageSource.FromBytes(live.GetImage()),
                new SketchPageTracker(),
                Int64.MaxValue);
            t.Compress();
            RdbModuleValue m = new RdbModuleValue { TypeName = "TDIS-TYPE", EncodingVersion = TDigestEncodingVersion };
            m.Items.Add(RdbModuleItem.FromDouble(t.Compression));
            m.Items.Add(RdbModuleItem.FromDouble(t.Min));
            m.Items.Add(RdbModuleItem.FromDouble(t.Max));
            m.Items.Add(RdbModuleItem.Unsigned((ulong)t.Capacity));
            m.Items.Add(RdbModuleItem.Unsigned((ulong)t.MergedNodes));
            m.Items.Add(RdbModuleItem.Unsigned((ulong)t.UnmergedNodes));
            m.Items.Add(RdbModuleItem.Unsigned((ulong)t.TotalCompressions));
            m.Items.Add(RdbModuleItem.FromDouble(t.MergedWeight));
            m.Items.Add(RdbModuleItem.FromDouble(t.UnmergedWeight));
            for (int i = 0; i < t.MergedNodes; i++) m.Items.Add(RdbModuleItem.FromDouble(t.GetMean(i)));
            for (int i = 0; i < t.MergedNodes; i++) m.Items.Add(RdbModuleItem.FromDouble(t.GetWeight(i)));
            return m;
        }

        private static TDigest DecodeTDigest(ItemReader r)
        {
            double compression = r.Double();
            int capacity;
            if (!TDigest.TryCapacity(compression, out capacity)) throw new RdbFormatException("Invalid t-digest compression.");
            double min = r.Double();
            double max = r.Double();
            if (!Double.IsFinite(min) || !Double.IsFinite(max)) throw new RdbFormatException("Invalid t-digest bounds.");
            long loadedCap = r.Signed();
            if (loadedCap <= 0 || loadedCap > Int32.MaxValue || loadedCap != capacity) throw new RdbFormatException("t-digest capacity does not match its compression.");
            long merged = r.Signed();
            long unmerged = r.Signed();
            if (merged < 0 || merged > Int32.MaxValue || unmerged < 0 || unmerged > Int32.MaxValue || merged > capacity || unmerged > capacity - merged)
            {
                throw new RdbFormatException("Invalid t-digest node counts.");
            }
            long compressions = r.Signed();
            if (compressions < 0 || compressions == Int64.MaxValue) throw new RdbFormatException("Invalid t-digest compression count.");
            long mergedWeight = Weight(r.Double());
            long unmergedWeight = Weight(r.Double());
            if (unmerged != 0 || unmergedWeight != 0) throw new RdbFormatException("A saved t-digest has unmerged nodes.");

            CommandBudget.Hold(16L * capacity);
            byte[] nodes = new byte[16L * capacity];
            for (int i = 0; i < merged; i++)
            {
                double mean = r.Double();
                if (!Double.IsFinite(mean)) throw new RdbFormatException("Invalid t-digest centroid.");
                BinaryPrimitives.WriteDoubleLittleEndian(nodes.AsSpan(16 * i), mean);
            }
            long sum = 0;
            for (int i = 0; i < merged; i++)
            {
                long weight = Weight(r.Double());
                if (weight == 0 || weight > Int64.MaxValue - sum) throw new RdbFormatException("Invalid t-digest weight.");
                sum += weight;
                BinaryPrimitives.WriteInt64LittleEndian(nodes.AsSpan(16 * i + 8), weight);
            }
            if (sum != mergedWeight) throw new RdbFormatException("t-digest weights do not add up.");

            JsonDocument parameters = Json(w =>
            {
                w.WriteNumber("Compression", compression);
                w.WriteNumber("Capacity", capacity);
            });
            JsonDocument counters = Json(w =>
            {
                w.WriteNumber("Min", min);
                w.WriteNumber("Max", max);
                w.WriteNumber("MergedNodes", merged);
                w.WriteNumber("UnmergedNodes", 0);
                w.WriteNumber("TotalCompressions", compressions);
                w.WriteNumber("MergedWeight", mergedWeight);
                w.WriteNumber("UnmergedWeight", 0);
            });
            return TDigest.Load(parameters.RootElement, counters.RootElement, SketchImageSource.FromBytes(nodes), new SketchPageTracker(), ProbabilisticSettings.Default.MaxSketchBytes);
        }

        private static long Weight(double serialized)
        {
            // TDigestRdbLoadWeight: finite, non-negative, below LLONG_MAX, and integral.
            if (!Double.IsFinite(serialized) || serialized < 0 || serialized >= 9223372036854775807.0 || Math.Truncate(serialized) != serialized)
            {
                throw new RdbFormatException("Invalid t-digest weight.");
            }
            return (long)serialized;
        }

        #endregion

        #region Private-Methods

        private static JsonDocument Json(Action<Utf8JsonWriter> body)
        {
            MemoryStream ms = new MemoryStream();
            using (Utf8JsonWriter w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                body(w);
                w.WriteEndObject();
            }
            return JsonDocument.Parse(ms.ToArray());
        }

        #endregion

        #region Private-Types

        /// <summary>
        /// Reads a module value's items the way a module's <c>rdb_load</c> does: each <c>RedisModule_Load*</c> call
        /// requires the matching opcode (<c>RedisModule_SaveSigned</c> writes an unsigned item and
        /// <c>RedisModule_LoadSigned</c> reads one), and Redis rejects a value whose loader leaves items unread.
        /// </summary>
        private sealed class ItemReader
        {
            private readonly IReadOnlyList<RdbModuleItem> _Items;
            private int _Position = 0;

            internal ItemReader(RdbModuleValue module)
            {
                _Items = module.Items;
            }

            internal ulong Unsigned()
            {
                return unchecked((ulong)Next(RdbModuleOpcodeEnum.UnsignedInteger).Integer);
            }

            internal long Signed()
            {
                return Next(RdbModuleOpcodeEnum.UnsignedInteger).Integer;
            }

            internal double Double()
            {
                return Next(RdbModuleOpcodeEnum.Double).Double;
            }

            internal byte[] Bytes()
            {
                return Next(RdbModuleOpcodeEnum.String).Bytes;
            }

            internal void End()
            {
                if (_Position != _Items.Count) throw new RdbFormatException("The module value has items its loader does not read.");
            }

            private RdbModuleItem Next(RdbModuleOpcodeEnum kind)
            {
                if (_Position >= _Items.Count) throw new RdbFormatException("The module value ends early.");
                RdbModuleItem item = _Items[_Position++];
                if (item.Kind != kind) throw new RdbFormatException("A module item has the wrong kind.");
                return item;
            }
        }

        #endregion
    }
}
