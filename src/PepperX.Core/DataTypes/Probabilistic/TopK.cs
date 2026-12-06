namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Threading;
    using PepperX.Core.Enums;

    /// <summary>
    /// A Top-K sketch, a port of RedisBloom 8.12's HeavyKeeper (<c>topk.c</c>): <c>depth</c> rows of <c>width</c>
    /// (fingerprint, counter) buckets indexed by 32-bit MurmurHash2 with the row as seed, fingerprints from
    /// MurmurHash2 with seed 1919, probabilistic decay through the 256-entry <c>pow(decay, n)</c> lookup table and
    /// the per-command SplitMix64 generator, and a min-heap of the <c>k</c> heaviest items. The value behind
    /// <c>TOPK.*</c> (Redis type <c>TopK-TYPE</c>).
    /// <para>
    /// Image: the buckets (fingerprint and counter, 4 bytes each, little-endian), then the heap: <c>k</c> slots of
    /// fingerprint, counter, and item length (0xFFFFFFFF for an empty slot), then the item bytes in slot order.
    /// </para>
    /// </summary>
    public sealed class TopK : ProbabilisticSketch
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum ValueType => ValueTypeEnum.TopK;

        /// <summary>Number of top items kept.</summary>
        public uint K { get; }

        /// <summary>Buckets per row.</summary>
        public uint Width { get; }

        /// <summary>Rows.</summary>
        public uint Depth { get; }

        /// <summary>Decay base.</summary>
        public double Decay { get; }

        /// <summary><c>TopKMemUsage</c>: the structure (2,088 bytes with its lookup table), 8 per bucket, 24 per heap slot.</summary>
        public override long AllocatedBytes => StructBytes + 8L * Width * Depth + 24L * K;

        /// <inheritdoc/>
        public override long MemberCount
        {
            get
            {
                long n = 0;
                foreach (HeapSlot s in _Heap)
                {
                    if (s.Count != 0) n++;
                }
                return n;
            }
        }

        /// <summary>Size of the C <c>TopK</c> structure on x86-64.</summary>
        public static long StructBytes => 2088;

        /// <summary>Seed of the fingerprint hash (<c>GA</c>, 1919).</summary>
        public static uint FingerprintSeed => 1919;

        /// <summary>Entries in the decay lookup table (256).</summary>
        public static int LookupTableSize => 256;

        /// <summary>Default width (8) of <c>TOPK.RESERVE key k</c>.</summary>
        public static uint DefaultWidth => 8;

        /// <summary>Default depth (7).</summary>
        public static uint DefaultDepth => 7;

        /// <summary>Default decay (0.9).</summary>
        public static double DefaultDecay => 0.9;

        #endregion

        #region Private-Members

        private static long _SeedState = InitialSeedState();
        private readonly SketchBytes _Buckets;
        private SketchBytes _HeapRegion;
        private readonly List<SketchBytes> _Regions = new List<SketchBytes>();
        private readonly HeapSlot[] _Heap;
        private readonly double[] _Lookup;
        private bool _HeapStale = true;
        private long _HeapBytes;

        #endregion

        #region Constructors-and-Factories

        private TopK(uint k, uint width, uint depth, double decay, SketchPageTracker? tracker) : base(tracker)
        {
            K = k;
            Width = width;
            Depth = depth;
            Decay = decay;
            _Buckets = new SketchBytes(8L * width * depth, Pages);
            _Heap = new HeapSlot[k];
            _Lookup = new double[LookupTableSize];
            for (int i = 0; i < LookupTableSize; i++) _Lookup[i] = Math.Pow(decay, i);
            _HeapBytes = 12L * k;
            _HeapRegion = new SketchBytes(0, Pages);
            _Regions.Add(_Buckets);
            _Regions.Add(_HeapRegion);
            Relayout();
        }

        /// <summary>
        /// Create an empty sketch (<c>TopK_Create</c>).
        /// </summary>
        /// <param name="k">k (at least 1).</param>
        /// <param name="width">Width (at least 1).</param>
        /// <param name="depth">Depth (at least 1).</param>
        /// <param name="decay">Decay in (0, 1].</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>The sketch, or null when the allocation is refused.</returns>
        public static TopK? Create(uint k, uint width, uint depth, double decay, long maxBytes)
        {
            if (k == 0 || width == 0 || depth == 0 || !(decay > 0 && decay <= 1)) throw new ArgumentOutOfRangeException(nameof(k));
            if (8.0 * width * depth + 24.0 * k > maxBytes) return null;
            return new TopK(k, width, depth, decay, null);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A fresh per-command seed, as RedisBloom draws one from its module-wide SplitMix64 state for every
        /// <c>TOPK.ADD</c> and <c>TOPK.INCRBY</c> (shifted right once to stay a non-negative 64-bit integer).
        /// </summary>
        /// <returns>Seed.</returns>
        public static ulong NextCommandSeed()
        {
            ulong state = (ulong)Interlocked.Add(ref _SeedState, unchecked((long)0x9e3779b97f4a7c15UL));
            return Mix(state) >> 1;
        }

        /// <summary>
        /// The next value of a SplitMix64 generator (<c>TopK_NextRandom</c>).
        /// </summary>
        /// <param name="state">Generator state, advanced.</param>
        /// <returns>Pseudorandom value.</returns>
        public static ulong NextRandom(ref ulong state)
        {
            state += 0x9e3779b97f4a7c15UL;
            return Mix(state);
        }

        /// <summary>
        /// Add an item with an increment (<c>TopK_Add</c>).
        /// </summary>
        /// <param name="item">Item bytes.</param>
        /// <param name="increment">Increment (0 to 100,000 from the commands).</param>
        /// <param name="rngState">The command's generator state, advanced by each decay draw.</param>
        /// <param name="expelled">The item pushed out of the top list, or null.</param>
        /// <returns>True when an item was expelled from the heap (its slot was taken), even an empty one.</returns>
        public bool Add(ReadOnlySpan<byte> item, uint increment, ref ulong rngState, out byte[]? expelled)
        {
            expelled = null;
            uint maxCount = 0;
            uint fp = MurmurHash2.Hash(item, FingerprintSeed);
            uint heapMin = _Heap[0].Count;

            for (uint i = 0; i < Depth; i++)
            {
                uint loc = MurmurHash2.Hash(item, i) % Width;
                long at = 8L * ((long)i * Width + loc);
                uint count = _Buckets.GetUInt32(at + 4);
                if (count == 0)
                {
                    _Buckets.SetUInt32(at, fp);
                    count = increment;
                    _Buckets.SetUInt32(at + 4, count);
                    maxCount = Math.Max(maxCount, count);
                }
                else if (_Buckets.GetUInt32(at) == fp)
                {
                    count += increment;
                    _Buckets.SetUInt32(at + 4, count);
                    maxCount = Math.Max(maxCount, count);
                }
                else
                {
                    for (uint local = increment; local > 0; local--)
                    {
                        double decay;
                        if (count < LookupTableSize)
                        {
                            decay = _Lookup[count];
                        }
                        else
                        {
                            decay = Math.Pow(_Lookup[LookupTableSize - 1], count / (uint)(LookupTableSize - 1)) * _Lookup[count % (uint)(LookupTableSize - 1)];
                        }
                        double chance = (NextRandom(ref rngState) >> 11) * (1.0 / 9007199254740992.0);
                        if (chance < decay)
                        {
                            count--;
                            _Buckets.SetUInt32(at + 4, count);
                            if (count == 0)
                            {
                                _Buckets.SetUInt32(at, fp);
                                count = local;
                                _Buckets.SetUInt32(at + 4, count);
                                maxCount = Math.Max(maxCount, count);
                                break;
                            }
                        }
                    }
                }
            }

            if (maxCount >= heapMin)
            {
                int existing = FindInHeap(item, fp);
                long oldBytes = _HeapBytes;
                if (existing >= 0)
                {
                    _Heap[existing].Count = maxCount;
                    HeapifyDown(existing);
                    HeapChanged(oldBytes);
                }
                else
                {
                    expelled = _Heap[0].Item;
                    if (_Heap[0].Item != null) _HeapBytes -= _Heap[0].Item!.Length;
                    _Heap[0].Count = maxCount;
                    _Heap[0].Fingerprint = fp;
                    _Heap[0].Item = item.ToArray();
                    _HeapBytes += item.Length;
                    HeapifyDown(0);
                    HeapChanged(oldBytes);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Whether an item is in the top list (<c>TopK_Query</c>).
        /// </summary>
        /// <param name="item">Item bytes.</param>
        /// <returns>True when listed.</returns>
        public bool Query(ReadOnlySpan<byte> item)
        {
            return FindInHeap(item, MurmurHash2.Hash(item, FingerprintSeed)) >= 0;
        }

        /// <summary>
        /// An item's estimated count (<c>TopK_Count</c>).
        /// </summary>
        /// <param name="item">Item bytes.</param>
        /// <returns>Count.</returns>
        public uint Count(ReadOnlySpan<byte> item)
        {
            uint fp = MurmurHash2.Hash(item, FingerprintSeed);
            uint heapMin = _Heap[0].Count;
            bool inHeap = FindInHeap(item, fp) >= 0;
            uint res = 0;
            for (uint i = 0; i < Depth; i++)
            {
                uint loc = MurmurHash2.Hash(item, i) % Width;
                long at = 8L * ((long)i * Width + loc);
                uint count = _Buckets.GetUInt32(at + 4);
                if (_Buckets.GetUInt32(at) == fp && (!inHeap || count >= heapMin)) res = Math.Max(res, count);
            }
            return res;
        }

        /// <summary>
        /// The heap sorted by count, highest first, with ties in heap order (<c>TopK_List</c>; glibc's merge-sort
        /// <c>qsort</c> is stable), stopping at the first empty count as <c>TOPK.LIST</c> does.
        /// </summary>
        /// <returns>Entries.</returns>
        public List<TopKEntry> List()
        {
            List<int> order = new List<int>(_Heap.Length);
            for (int i = 0; i < _Heap.Length; i++) order.Add(i);
            HeapSlot[] heap = _Heap;
            MergeSortByCountDescending(order, heap);
            List<TopKEntry> result = new List<TopKEntry>();
            foreach (int i in order)
            {
                if (heap[i].Count == 0) break;
                result.Add(new TopKEntry(heap[i].Item ?? Array.Empty<byte>(), heap[i].Count));
            }
            return result;
        }

        /// <inheritdoc/>
        public override void WriteParameters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("K", K);
            writer.WriteNumber("Width", Width);
            writer.WriteNumber("Depth", Depth);
            writer.WriteNumber("Decay", Decay);
            writer.WriteEndObject();
        }

        /// <inheritdoc/>
        public override void WriteCounters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("HeapBytes", _HeapBytes);
            writer.WriteEndObject();
        }

        /// <summary>
        /// Rebuild a sketch from its stored header and image.
        /// </summary>
        /// <param name="parameters">Parameters object.</param>
        /// <param name="counters">Counters object.</param>
        /// <param name="image">Image source.</param>
        /// <param name="tracker">Tracker.</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>Sketch.</returns>
        public static TopK Load(JsonElement parameters, JsonElement counters, SketchImageSource image, SketchPageTracker tracker, long maxBytes)
        {
            uint k = parameters.GetProperty("K").GetUInt32();
            uint width = parameters.GetProperty("Width").GetUInt32();
            uint depth = parameters.GetProperty("Depth").GetUInt32();
            double decay = parameters.GetProperty("Decay").GetDouble();
            long heapBytes = counters.GetProperty("HeapBytes").GetInt64();
            if (k == 0 || width == 0 || depth == 0 || !(decay > 0 && decay <= 1) || 8.0 * width * depth + 24.0 * k > maxBytes || heapBytes < 12L * k || heapBytes > maxBytes)
            {
                throw new FormatException("Invalid Top-K header.");
            }
            TopK t = new TopK(k, width, depth, decay, tracker);
            t._Buckets.Load(image);
            byte[] heap = new byte[heapBytes];
            image.CopyTo(t._Buckets.Length, heap);
            long itemAt = 12L * k;
            for (int i = 0; i < k; i++)
            {
                t._Heap[i].Fingerprint = BinaryPrimitives.ReadUInt32LittleEndian(heap.AsSpan(i * 12));
                t._Heap[i].Count = BinaryPrimitives.ReadUInt32LittleEndian(heap.AsSpan(i * 12 + 4));
                uint len = BinaryPrimitives.ReadUInt32LittleEndian(heap.AsSpan(i * 12 + 8));
                if (len == UInt32.MaxValue) continue;
                if (itemAt + len > heapBytes) throw new FormatException("Invalid Top-K heap.");
                t._Heap[i].Item = heap.AsSpan((int)itemAt, (int)len).ToArray();
                itemAt += len;
            }
            if (itemAt != heapBytes) throw new FormatException("Invalid Top-K heap.");
            t._HeapBytes = heapBytes;
            t._HeapStale = true;
            return t;
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override IReadOnlyList<SketchBytes> Regions => _Regions;

        /// <inheritdoc/>
        protected override void PrepareImage()
        {
            if (!_HeapStale) return;
            bool tracking = Pages.Enabled;
            Pages.Enabled = false;
            try
            {
                SketchBytes region = new SketchBytes(_HeapBytes, Pages);
                byte[] slot = new byte[12];
                long itemAt = 12L * K;
                for (int i = 0; i < _Heap.Length; i++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(slot.AsSpan(0), _Heap[i].Fingerprint);
                    BinaryPrimitives.WriteUInt32LittleEndian(slot.AsSpan(4), _Heap[i].Count);
                    byte[]? item = _Heap[i].Item;
                    BinaryPrimitives.WriteUInt32LittleEndian(slot.AsSpan(8), item == null ? UInt32.MaxValue : (uint)item.Length);
                    region.CopyFrom(12L * i, slot);
                    if (item != null && item.Length > 0)
                    {
                        region.CopyFrom(itemAt, item);
                        itemAt += item.Length;
                    }
                }
                _HeapRegion = region;
                _Regions[1] = region;
                Relayout();
                _HeapStale = false;
            }
            finally
            {
                Pages.Enabled = tracking;
            }
        }

        #endregion

        #region Private-Methods

        private static long InitialSeedState()
        {
            byte[] b = new byte[8];
            System.Security.Cryptography.RandomNumberGenerator.Fill(b);
            return BitConverter.ToInt64(b, 0);
        }

        private static ulong Mix(ulong z)
        {
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
            z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
            return z ^ (z >> 31);
        }

        private void HeapChanged(long oldBytes)
        {
            _HeapStale = true;
            Pages.MarkRange(_Buckets.Length, Math.Max(oldBytes, _HeapBytes));
        }

        private int FindInHeap(ReadOnlySpan<byte> item, uint fp)
        {
            for (int i = (int)K - 1; i >= 0; i--)
            {
                if (_Heap[i].Fingerprint != fp) continue;
                byte[]? stored = _Heap[i].Item;
                int len = stored == null ? 0 : stored.Length;
                if (len != item.Length) continue;
                if (stored == null || item.SequenceEqual(stored)) return i;
            }
            return -1;
        }

        private void HeapifyDown(int startIndex)
        {
            long len = _Heap.Length;
            long start = startIndex;
            long child = start;
            if (len < 2 || (len - 2) / 2 < child) return;
            child = 2 * child + 1;
            if ((child + 1) < len && _Heap[child].Count > _Heap[child + 1].Count) ++child;
            if (_Heap[child].Count > _Heap[start].Count) return;

            HeapSlot top = _Heap[start];
            do
            {
                _Heap[start] = _Heap[child];
                start = child;
                if ((len - 2) / 2 < child) break;
                child = 2 * child + 1;
                if ((child + 1) < len && _Heap[child].Count > _Heap[child + 1].Count) ++child;
            }
            while (_Heap[child].Count < top.Count);
            _Heap[start] = top;
        }

        private static void MergeSortByCountDescending(List<int> order, HeapSlot[] heap)
        {
            if (order.Count < 2) return;
            int[] a = order.ToArray();
            int[] tmp = new int[a.Length];
            MergeSort(a, tmp, 0, a.Length, heap);
            for (int i = 0; i < a.Length; i++) order[i] = a[i];
        }

        private static void MergeSort(int[] a, int[] tmp, int lo, int hi, HeapSlot[] heap)
        {
            if (hi - lo < 2) return;
            int mid = lo + (hi - lo) / 2;
            MergeSort(a, tmp, lo, mid, heap);
            MergeSort(a, tmp, mid, hi, heap);
            int i = lo;
            int j = mid;
            int k = lo;
            while (i < mid && j < hi)
            {
                if (heap[a[j]].Count > heap[a[i]].Count) tmp[k++] = a[j++];
                else tmp[k++] = a[i++];
            }
            while (i < mid) tmp[k++] = a[i++];
            while (j < hi) tmp[k++] = a[j++];
            Array.Copy(tmp, lo, a, lo, hi - lo);
        }

        #endregion

        #region Private-Types

        private struct HeapSlot
        {
            public uint Fingerprint;
            public uint Count;
            public byte[]? Item;
        }

        #endregion
    }
}
