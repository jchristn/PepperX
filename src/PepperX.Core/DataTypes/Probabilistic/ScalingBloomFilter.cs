namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using PepperX.Core.Enums;

    /// <summary>
    /// A scalable Bloom filter, a port of RedisBloom's <c>SBChain</c>: a chain of <see cref="BloomFilter"/> links
    /// where each new link has <c>expansion</c> times the previous capacity and half its error rate, added when the
    /// newest link is full (non-scaling filters fail instead). The value behind <c>BF.*</c> (Redis type
    /// <c>MBbloom--</c>).
    /// <para>Image: the links' bit arrays in order, which is exactly the data part of a <c>BF.SCANDUMP</c>.</para>
    /// </summary>
    public sealed class ScalingBloomFilter : ProbabilisticSketch
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum ValueType => ValueTypeEnum.BloomFilter;

        /// <summary>The links, oldest first.</summary>
        public IReadOnlyList<BloomFilter> Links => _Links;

        /// <summary>Items added across all links (<c>size</c>, <c>BF.CARD</c>).</summary>
        public ulong Size { get; private set; }

        /// <summary>Chain options.</summary>
        public BloomOptionsEnum Options { get; private set; }

        /// <summary>Expansion factor (<c>growth</c>).</summary>
        public uint Growth { get; private set; }

        /// <summary>Whether the chain never adds links.</summary>
        public bool NonScaling => (Options & BloomOptionsEnum.NoScaling) != 0;

        /// <summary>Total capacity across links (<c>BF.INFO</c> Capacity).</summary>
        public ulong Capacity
        {
            get
            {
                ulong total = 0;
                foreach (BloomFilter l in _Links) total += l.Entries;
                return total;
            }
        }

        /// <summary>
        /// <c>BFMemUsage</c>: the chain (32 bytes), one 64-byte link record per link, and the bit arrays.
        /// </summary>
        public override long AllocatedBytes
        {
            get
            {
                long size = ChainStructBytes + LinkStructBytes * (long)_Links.Count;
                foreach (BloomFilter l in _Links) size += (long)l.Bytes;
                return size;
            }
        }

        /// <inheritdoc/>
        public override long MemberCount => (long)Size;

        /// <summary>Size of the C <c>SBChain</c> structure on x86-64.</summary>
        public static long ChainStructBytes => 32;

        /// <summary>Size of the C <c>SBLink</c> structure on x86-64.</summary>
        public static long LinkStructBytes => 64;

        /// <summary>Error tightening ratio for each new link (0.5).</summary>
        public static double ErrorTighteningRatio => 0.5;

        #endregion

        #region Private-Members

        private readonly List<BloomFilter> _Links = new List<BloomFilter>();
        private readonly List<SketchBytes> _Regions = new List<SketchBytes>();
        private long _MaxBytes;

        #endregion

        #region Constructors-and-Factories

        private ScalingBloomFilter(SketchPageTracker? tracker, long maxBytes) : base(tracker)
        {
            _MaxBytes = maxBytes;
        }

        /// <summary>
        /// Create a chain as <c>SB_NewChain</c> does (the first link's error is halved unless non-scaling).
        /// </summary>
        /// <param name="capacity">Initial capacity.</param>
        /// <param name="errorRate">Requested error rate.</param>
        /// <param name="options">Options (commands pass <see cref="BloomOptionsEnum.Force64"/> |
        /// <see cref="BloomOptionsEnum.NoRound"/>, plus <see cref="BloomOptionsEnum.NoScaling"/>).</param>
        /// <param name="growth">Expansion factor.</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <param name="filter">The chain.</param>
        /// <returns>0 on success, 1 for invalid arguments, -1 when the allocation is refused.</returns>
        public static int TryCreate(ulong capacity, double errorRate, BloomOptionsEnum options, uint growth, long maxBytes, out ScalingBloomFilter? filter)
        {
            filter = null;
            if (capacity == 0 || errorRate == 0 || errorRate >= 1) return 1;
            ScalingBloomFilter sb = new ScalingBloomFilter(null, maxBytes);
            sb.Growth = growth;
            sb.Options = options;
            double tightening = (options & BloomOptionsEnum.NoScaling) != 0 ? 1 : ErrorTighteningRatio;
            int rc = sb.AddLink(capacity, errorRate * tightening);
            if (rc != 0) return rc;
            filter = sb;
            return 0;
        }

        /// <summary>
        /// A chain from its header fields with zeroed bit arrays (the loaders fill them), or null when RedisBloom's
        /// integrity checks fail.
        /// </summary>
        /// <param name="size">Total items.</param>
        /// <param name="options">Options.</param>
        /// <param name="growth">Expansion.</param>
        /// <param name="links">Links built with <see cref="BloomFilter.FromHeader"/>.</param>
        /// <param name="tracker">Tracker the links were built with.</param>
        /// <param name="maxBytes">Allocation ceiling for later links.</param>
        /// <returns>Chain or null.</returns>
        public static ScalingBloomFilter? FromLinks(ulong size, uint options, uint growth, IReadOnlyList<BloomFilter> links, SketchPageTracker tracker, long maxBytes)
        {
            if (links == null || links.Count == 0) return null;
            uint known = (uint)(BloomOptionsEnum.NoRound | BloomOptionsEnum.EntriesIsBits | BloomOptionsEnum.Force64 | BloomOptionsEnum.NoScaling);
            if ((options & ~known) != 0) return null;
            ulong total = 0;
            foreach (BloomFilter l in links)
            {
                if (l.Size > UInt64.MaxValue - total) return null;
                total += l.Size;
            }
            if (total != size) return null;

            ScalingBloomFilter sb = new ScalingBloomFilter(tracker, maxBytes);
            sb.Size = size;
            sb.Options = (BloomOptionsEnum)options;
            sb.Growth = growth;
            foreach (BloomFilter l in links)
            {
                if ((options & (uint)BloomOptionsEnum.Force64) != 0) l.Force64 = true;
                sb._Links.Add(l);
                sb._Regions.Add(l.Data);
            }
            sb.Relayout();
            return sb;
        }

        /// <summary>
        /// Placeholder tracker for building links before a chain exists.
        /// </summary>
        /// <returns>A tracker with the default page size.</returns>
        public static SketchPageTracker NewTracker()
        {
            return new SketchPageTracker();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add an item (<c>SBChain_Add</c>).
        /// </summary>
        /// <param name="item">Item bytes.</param>
        /// <returns>1 when added, 0 when already present, -2 when a non-scaling filter is full, -1 when a link
        /// could not be added.</returns>
        public int Add(ReadOnlySpan<byte> item)
        {
            ulong a;
            ulong b;
            BloomFilter.Hash(item, (Options & BloomOptionsEnum.Force64) != 0, out a, out b);
            for (int i = _Links.Count - 1; i >= 0; i--)
            {
                if (_Links[i].Check(a, b)) return 0;
            }

            BloomFilter cur = _Links[_Links.Count - 1];
            if (cur.Size >= cur.Entries)
            {
                if (NonScaling) return -2;
                if (Growth == 0 || cur.Entries > UInt64.MaxValue / Growth) return -1;
                double error = cur.Error * ErrorTighteningRatio;
                if (AddLink(cur.Entries * Growth, error) != 0) return -1;
                cur = _Links[_Links.Count - 1];
            }

            if (cur.Size == UInt64.MaxValue || Size == UInt64.MaxValue) return -1;
            if (cur.Add(a, b))
            {
                cur.Size++;
                Size++;
                return 1;
            }
            return 0;
        }

        /// <summary>
        /// Whether an item may be present (<c>SBChain_Check</c>).
        /// </summary>
        /// <param name="item">Item bytes.</param>
        /// <returns>True when possibly present.</returns>
        public bool Check(ReadOnlySpan<byte> item)
        {
            ulong a;
            ulong b;
            BloomFilter.Hash(item, (Options & BloomOptionsEnum.Force64) != 0, out a, out b);
            for (int i = _Links.Count - 1; i >= 0; i--)
            {
                if (_Links[i].Check(a, b)) return true;
            }
            return false;
        }

        /// <summary>
        /// The image pages needed to check or add items, or null when adding them could append a link, whose place in the
        /// image is not known yet.
        /// </summary>
        /// <param name="items">Items.</param>
        /// <param name="adding">Whether the items may be added.</param>
        /// <returns>Page numbers, or null when the whole filter is needed.</returns>
        internal HashSet<long>? PagesFor(IReadOnlyList<byte[]> items, bool adding)
        {
            BloomFilter last = _Links[_Links.Count - 1];
            if (adding && (last.Size >= last.Entries || (ulong)items.Count > last.Entries - last.Size)) return null;
            HashSet<long> pages = new HashSet<long>();
            foreach (byte[] item in items)
            {
                BloomFilter.Hash(item, (Options & BloomOptionsEnum.Force64) != 0, out ulong a, out ulong b);
                foreach (BloomFilter link in _Links) link.AddPages(a, b, Pages.PageSizeBytes, pages);
            }
            return pages;
        }

        /// <inheritdoc/>
        public override void WriteParameters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("Options", (uint)Options);
            writer.WriteNumber("Growth", Growth);
            writer.WriteEndObject();
        }

        /// <inheritdoc/>
        public override void WriteCounters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("Size", Size);
            writer.WriteStartArray("Links");
            foreach (BloomFilter l in _Links)
            {
                writer.WriteStartObject();
                writer.WriteNumber("Bytes", l.Bytes);
                writer.WriteNumber("Bits", l.Bits);
                writer.WriteNumber("Size", l.Size);
                writer.WriteNumber("Error", l.Error);
                writer.WriteNumber("Hashes", l.Hashes);
                writer.WriteNumber("Bpe", l.BitsPerEntry);
                writer.WriteNumber("Entries", l.Entries);
                writer.WriteNumber("N2", l.N2);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        /// <summary>
        /// Rebuild a chain from its stored header and image.
        /// </summary>
        /// <param name="parameters">Parameters object.</param>
        /// <param name="counters">Counters object.</param>
        /// <param name="image">Image source.</param>
        /// <param name="tracker">Tracker (its page size must match the stored pages).</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>The chain.</returns>
        public static ScalingBloomFilter Load(JsonElement parameters, JsonElement counters, SketchImageSource image, SketchPageTracker tracker, long maxBytes)
        {
            uint options = parameters.GetProperty("Options").GetUInt32();
            uint growth = parameters.GetProperty("Growth").GetUInt32();
            ulong size = counters.GetProperty("Size").GetUInt64();
            List<BloomFilter> links = new List<BloomFilter>();
            foreach (JsonElement l in counters.GetProperty("Links").EnumerateArray())
            {
                BloomFilter? link = BloomFilter.FromHeader(
                    l.GetProperty("Bytes").GetUInt64(), l.GetProperty("Bits").GetUInt64(), l.GetProperty("Size").GetUInt64(),
                    l.GetProperty("Error").GetDouble(), l.GetProperty("Hashes").GetUInt32(), l.GetProperty("Bpe").GetDouble(),
                    l.GetProperty("Entries").GetUInt64(), l.GetProperty("N2").GetByte(), (options & (uint)BloomOptionsEnum.Force64) != 0, tracker, maxBytes);
                if (link == null) throw new FormatException("Invalid Bloom link header.");
                links.Add(link);
            }
            ScalingBloomFilter? sb = FromLinks(size, options, growth, links, tracker, maxBytes);
            if (sb == null) throw new FormatException("Invalid Bloom chain header.");
            foreach (BloomFilter l in sb._Links) l.Data.Load(image);
            return sb;
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override IReadOnlyList<SketchBytes> Regions => _Regions;

        #endregion

        #region Private-Methods

        private int AddLink(ulong size, double errorRate)
        {
            BloomFilter? link;
            int rc = BloomFilter.TryCreate(size, errorRate, Options, Pages, _MaxBytes - CurrentBytes(), out link);
            if (rc != 0 || link == null) return rc == 1 ? 1 : -1;
            _Links.Add(link);
            _Regions.Add(link.Data);
            Relayout();
            return 0;
        }

        private long CurrentBytes()
        {
            long total = 0;
            foreach (BloomFilter l in _Links) total += (long)l.Bytes;
            return total;
        }

        #endregion
    }
}
