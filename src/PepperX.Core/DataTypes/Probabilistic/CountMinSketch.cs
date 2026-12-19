namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// A count-min sketch, a port of RedisBloom 8.12's <c>CMSketch</c> (<c>cms.c</c>): <c>depth</c> rows of
    /// <c>width</c> counters of 1, 2, 4, or 8 bytes, row <c>i</c> indexed by 32-bit MurmurHash2 with seed <c>i</c>,
    /// increments that are all-or-nothing against cell overflow and underflow, weighted merges with overflow
    /// checks, and <c>INITBYPROB</c> sizing (<c>ceil(2 / error)</c> by <c>ceil(log10f(prob) / log10f(0.5))</c>). The
    /// value behind <c>CMS.*</c> (Redis type <c>CMSk-TYPE</c>).
    /// <para>Image: the cells, row after row, little-endian.</para>
    /// </summary>
    public sealed class CountMinSketch : ProbabilisticSketch
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum ValueType => ValueTypeEnum.CountMinSketch;

        /// <summary>Counters per row.</summary>
        public ulong Width { get; }

        /// <summary>Rows.</summary>
        public ulong Depth { get; }

        /// <summary>Total of all increments (<c>CMS.INFO</c> count).</summary>
        public ulong Counter { get; private set; }

        /// <summary>Bytes per cell (1, 2, 4, or 8).</summary>
        public byte CellSize { get; }

        /// <summary>The largest value a cell holds (<c>CMS_CELL_MAX</c>; 8-byte cells stop at 2^63 - 1).</summary>
        public ulong CellMax => CellMaxFor(CellSize);

        /// <summary><c>CMSMemUsage</c>: the structure (40 bytes) and the cells.</summary>
        public override long AllocatedBytes => StructBytes + (long)(Width * Depth * CellSize);

        /// <inheritdoc/>
        public override long MemberCount => (long)Counter;

        /// <summary>Size of the C <c>CMSketch</c> structure on x86-64.</summary>
        public static long StructBytes => 40;

        /// <summary>Default cell size (4 bytes).</summary>
        public static byte DefaultCellSize => 4;

        #endregion

        #region Private-Members

        private const long _WorkMask = 1023;

        private readonly SketchBytes _Cells;
        private readonly List<SketchBytes> _Regions = new List<SketchBytes>();

        #endregion

        #region Constructors-and-Factories

        private CountMinSketch(ulong width, ulong depth, byte cellSize, SketchPageTracker? tracker) : base(tracker)
        {
            Width = width;
            Depth = depth;
            CellSize = cellSize;
            _Cells = new SketchBytes((long)(width * depth * cellSize), Pages);
            _Regions.Add(_Cells);
            Relayout();
        }

        /// <summary>
        /// Create a zeroed sketch (<c>NewCMSketch</c>).
        /// </summary>
        /// <param name="width">Width.</param>
        /// <param name="depth">Depth.</param>
        /// <param name="cellSize">Cell size (1, 2, 4, or 8).</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>The sketch, or null when the allocation is refused.</returns>
        public static CountMinSketch? Create(ulong width, ulong depth, byte cellSize, long maxBytes)
        {
            if (width == 0 || depth == 0 || !IsValidCellSize(cellSize)) throw new ArgumentOutOfRangeException(nameof(width));
            if (width > UInt64.MaxValue / depth || width * depth > UInt64.MaxValue / cellSize) return null;
            if (width * depth * cellSize > (ulong)maxBytes) return null;
            return new CountMinSketch(width, depth, cellSize, null);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a cell size is valid.
        /// </summary>
        /// <param name="cellSize">Cell size.</param>
        /// <returns>True for 1, 2, 4, or 8.</returns>
        public static bool IsValidCellSize(long cellSize)
        {
            return cellSize == 1 || cellSize == 2 || cellSize == 4 || cellSize == 8;
        }

        /// <summary>
        /// The largest cell value for a cell size.
        /// </summary>
        /// <param name="cellSize">Cell size.</param>
        /// <returns>Maximum.</returns>
        public static ulong CellMaxFor(byte cellSize)
        {
            return cellSize == 8 ? (ulong)Int64.MaxValue : (1UL << (8 * cellSize)) - 1;
        }

        /// <summary>
        /// Dimensions for an error bound and a probability (<c>CMS_DimFromProb</c>, with its single-precision
        /// logarithms).
        /// </summary>
        /// <param name="error">Overestimation bound in (0, 1).</param>
        /// <param name="delta">Probability in (0, 1).</param>
        /// <param name="width">Width.</param>
        /// <param name="depth">Depth.</param>
        public static void DimensionsFromProbability(double error, double delta, out ulong width, out ulong depth)
        {
            width = (ulong)Math.Ceiling(2 / error);
            float ratio = MathF.Log10((float)delta) / MathF.Log10(0.5f);
            depth = (ulong)Math.Ceiling((double)ratio);
        }

        /// <summary>
        /// Read one cell.
        /// </summary>
        /// <param name="index">Cell index (row * width + column).</param>
        /// <returns>Value.</returns>
        public ulong GetCell(ulong index)
        {
            long at = (long)(index * CellSize);
            switch (CellSize)
            {
                case 1: return _Cells.GetByte(at);
                case 2: return _Cells.GetUInt16(at);
                case 4: return _Cells.GetUInt32(at);
                default: return _Cells.GetUInt64(at);
            }
        }

        /// <summary>
        /// Change an item's count (<c>CMS_IncrBy</c>).
        /// </summary>
        /// <param name="item">Item bytes.</param>
        /// <param name="value">Signed increment (not <see cref="Int64.MinValue"/>).</param>
        /// <param name="count">The new estimate.</param>
        /// <returns>Status; on overflow or underflow nothing changed.</returns>
        public CountMinStatusEnum IncrementBy(ReadOnlySpan<byte> item, long value, out ulong count)
        {
            count = 0;
            ulong cellMax = CellMax;
            ulong magnitude = value < 0 ? (ulong)(-value) : (ulong)value;
            if (value > 0 && magnitude > (ulong)Int64.MaxValue - Counter) return CountMinStatusEnum.Overflow;
            if (value < 0 && magnitude > Counter) return CountMinStatusEnum.Underflow;

            ulong minCount = UInt64.MaxValue;
            for (ulong i = 0; i < Depth; i++)
            {
                ulong loc = (MurmurHash2.Hash(item, (uint)i) % Width) + (i * Width);
                ulong cell = GetCell(loc);
                if ((value > 0 && magnitude > cellMax - cell) || (value < 0 && magnitude > cell))
                {
                    for (ulong j = 0; j < i; j++)
                    {
                        ulong undo = (MurmurHash2.Hash(item, (uint)j) % Width) + (j * Width);
                        ulong c = GetCell(undo);
                        SetCell(undo, value < 0 ? c + magnitude : c - magnitude);
                    }
                    return value > 0 ? CountMinStatusEnum.Overflow : CountMinStatusEnum.Underflow;
                }
                ulong updated = value < 0 ? cell - magnitude : cell + magnitude;
                SetCell(loc, updated);
                if (updated < minCount) minCount = updated;
            }
            Counter = value < 0 ? Counter - magnitude : Counter + magnitude;
            count = minCount;
            return CountMinStatusEnum.Ok;
        }

        /// <summary>
        /// Estimate an item's count (<c>CMS_Query</c>).
        /// </summary>
        /// <param name="item">Item bytes.</param>
        /// <returns>Estimate.</returns>
        public ulong Query(ReadOnlySpan<byte> item)
        {
            ulong minCount = UInt64.MaxValue;
            for (ulong i = 0; i < Depth; i++)
            {
                uint hash = MurmurHash2.Hash(item, (uint)i);
                ulong c = GetCell((hash % Width) + (i * Width));
                if (c < minCount) minCount = c;
            }
            return minCount;
        }

        /// <summary>
        /// Replace this sketch's cells and count with the weighted sum of sources (<c>CMS_Merge</c>). The caller has
        /// checked that every source has this sketch's width, depth, and cell size; this sketch may be a source.
        /// </summary>
        /// <param name="sources">Sources.</param>
        /// <param name="weights">Weights, one per source.</param>
        /// <returns>False (nothing changed) when a cell would leave [0, cell max] or the total would overflow or
        /// be negative.</returns>
        public bool Merge(IReadOnlyList<CountMinSketch> sources, IReadOnlyList<long> weights)
        {
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (weights == null) throw new ArgumentNullException(nameof(weights));
            List<CountMinSketch> distinct = new List<CountMinSketch>();
            List<long> sums = new List<long>();
            bool isSmall = Combine(sources, weights, distinct, sums);
            Int128 cellMax = (Int128)CellMax;
            Int128 min64 = Int64.MinValue;
            Int128 max64 = Int64.MaxValue;
            ulong cells = Width * Depth;
            for (ulong c = 0; c < cells; c++)
            {
                if (isSmall)
                {
                    long sum = 0;
                    for (int k = 0; k < distinct.Count; k++) sum += (long)distinct[k].GetCell(c) * sums[k];
                    if (sum < 0 || sum > cellMax) return false;
                    if ((c & _WorkMask) == 0) CommandBudget.Work((_WorkMask + 1) * distinct.Count);
                    continue;
                }
                CommandBudget.Work(sources.Count);
                Int128 item = 0;
                for (int k = 0; k < sources.Count; k++)
                {
                    Int128 mul = (Int128)(long)sources[k].GetCell(c) * weights[k];
                    if (mul < min64 || mul > max64) return false;
                    item += mul;
                    if (item < min64 || item > max64) return false;
                }
                if (item < 0 || item > cellMax) return false;
            }
            Int128 total = 0;
            for (int k = 0; k < sources.Count; k++)
            {
                Int128 mul = (Int128)sources[k].Counter * weights[k];
                if (mul < min64 || mul > max64) return false;
                total += mul;
                if (total < min64 || total > max64) return false;
            }
            if (total < 0) return false;

            for (ulong c = 0; c < cells; c++)
            {
                long item = 0;
                for (int k = 0; k < distinct.Count; k++) item += (long)distinct[k].GetCell(c) * sums[k];
                SetCell(c, (ulong)item);
            }
            Counter = (ulong)(long)total;
            return true;
        }

        /// <inheritdoc/>
        public override void WriteParameters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("Width", Width);
            writer.WriteNumber("Depth", Depth);
            writer.WriteNumber("CellSize", CellSize);
            writer.WriteEndObject();
        }

        /// <inheritdoc/>
        public override void WriteCounters(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            writer.WriteNumber("Count", Counter);
            writer.WriteEndObject();
        }

        /// <summary>
        /// Rebuild a sketch from its stored header and image, with RedisBloom's load checks.
        /// </summary>
        /// <param name="parameters">Parameters object.</param>
        /// <param name="counters">Counters object.</param>
        /// <param name="image">Image source.</param>
        /// <param name="tracker">Tracker.</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>Sketch.</returns>
        public static CountMinSketch Load(JsonElement parameters, JsonElement counters, SketchImageSource image, SketchPageTracker tracker, long maxBytes)
        {
            ulong width = parameters.GetProperty("Width").GetUInt64();
            ulong depth = parameters.GetProperty("Depth").GetUInt64();
            byte cellSize = parameters.GetProperty("CellSize").GetByte();
            ulong count = counters.GetProperty("Count").GetUInt64();
            if (width == 0 || depth == 0 || !IsValidCellSize(cellSize) || width > UInt64.MaxValue / depth || width * depth > UInt64.MaxValue / cellSize
                || width * depth * cellSize > (ulong)maxBytes || count > (ulong)Int64.MaxValue)
            {
                throw new FormatException("Invalid count-min sketch header.");
            }
            CountMinSketch cms = new CountMinSketch(width, depth, cellSize, tracker);
            cms.Counter = count;
            cms._Cells.Load(image);
            if (cellSize == 8)
            {
                for (ulong i = 0; i < width * depth; i++)
                {
                    if (cms.GetCell(i) > cms.CellMax) throw new FormatException("Invalid count-min sketch cell.");
                }
            }
            return cms;
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override IReadOnlyList<SketchBytes> Regions => _Regions;

        #endregion

        #region Private-Methods

        private void SetCell(ulong index, ulong value)
        {
            long at = (long)(index * CellSize);
            switch (CellSize)
            {
                case 1:
                    _Cells.SetByte(at, (byte)value);
                    break;
                case 2:
                    _Cells.SetUInt16(at, (ushort)value);
                    break;
                case 4:
                    _Cells.SetUInt32(at, (uint)value);
                    break;
                default:
                    _Cells.SetUInt64(at, value);
                    break;
            }
        }

        // One weight per sketch, for a source that is named more than once. Returns whether no order of the sources can overflow on
        // the way, so that only the sums matter. The sums may wrap, as the sum of a cell does.
        private static bool Combine(IReadOnlyList<CountMinSketch> sources, IReadOnlyList<long> weights, List<CountMinSketch> distinct, List<long> sums)
        {
            Dictionary<CountMinSketch, int> places = new Dictionary<CountMinSketch, int>(ReferenceEqualityComparer.Instance);
            List<UInt128> sizes = new List<UInt128>();
            for (int k = 0; k < sources.Count; k++)
            {
                int place;
                if (!places.TryGetValue(sources[k], out place))
                {
                    place = distinct.Count;
                    places[sources[k]] = place;
                    distinct.Add(sources[k]);
                    sums.Add(0);
                    sizes.Add(0);
                }
                sums[place] = unchecked(sums[place] + weights[k]);
                sizes[place] += (UInt128)Int128.Abs(weights[k]);
            }
            UInt128 most = 0;
            for (int k = 0; k < distinct.Count; k++)
            {
                ulong largest = 0;
                ulong cells = distinct[k].Width * distinct[k].Depth;
                CommandBudget.Work((long)cells);
                for (ulong c = 0; c < cells; c++) largest = Math.Max(largest, distinct[k].GetCell(c));
                if (largest > (ulong)Int64.MaxValue || (largest != 0 && sizes[k] > (UInt128)Int64.MaxValue / largest)) return false;
                most += sizes[k] * largest;
                if (most > (UInt128)Int64.MaxValue) return false;
            }
            return true;
        }

        #endregion
    }
}
