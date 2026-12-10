namespace PepperX.Core.Helpers
{
    using System;
    using System.Numerics;
    using System.Threading;

    /// <summary>
    /// A 64-bit counter split into per-processor cells, each on its own 128-byte cache line, for statistics updated
    /// on every request from every core. An update is one uncontended <c>Interlocked</c> add on the cell of the
    /// current processor instead of a contended one on a line every core writes. <see cref="Value"/> sums the cells;
    /// it is exact once updates stop and never loses an update. <see cref="Drain"/> takes the total and zeroes the
    /// cells; an update that races it lands in the next drain. This type is thread-safe.
    /// </summary>
    public sealed class StripedCounter
    {
        #region Public-Members

        /// <summary>
        /// Default number of cells: the processor count rounded up to a power of two, at most 16.
        /// </summary>
        public static int DefaultStripes
        {
            get
            {
                return _DefaultStripes;
            }
        }

        /// <summary>
        /// Number of cells.
        /// </summary>
        public int Stripes
        {
            get
            {
                return _Mask + 1;
            }
        }

        /// <summary>
        /// Approximate bytes this counter occupies.
        /// </summary>
        public long EstimatedBytes
        {
            get
            {
                return 24 + 24 + 8L * _Cells.Length;
            }
        }

        /// <summary>
        /// The total of every cell.
        /// </summary>
        public long Value
        {
            get
            {
                long sum = 0;
                for (int i = _Stride; i < _Cells.Length; i += _Stride) sum += Volatile.Read(ref _Cells[i]);
                return sum;
            }
        }

        #endregion

        #region Private-Members

        // 16 longs: 128 bytes, the cache line of Apple silicon and two lines (the adjacent-line prefetch pair) on x64.
        // Cell i is at (i + 1) * _Stride, so no cell shares a line with the array header or a neighbouring object.
        private const int _Stride = 16;
        private const int _MaxStripes = 64;

        private static readonly int _DefaultStripes = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(Environment.ProcessorCount, 1, 16));

        private readonly long[] _Cells;
        private readonly int _Mask;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a counter at zero with <see cref="DefaultStripes"/> cells.
        /// </summary>
        public StripedCounter()
            : this(_DefaultStripes)
        {
        }

        /// <summary>
        /// Instantiate a counter at zero.
        /// </summary>
        /// <param name="stripes">Number of cells; rounded up to a power of two and clamped to 1 to 64.</param>
        public StripedCounter(int stripes)
        {
            int count = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(stripes, 1, _MaxStripes));
            _Mask = count - 1;
            _Cells = new long[(count + 1) * _Stride];
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add one.
        /// </summary>
        public void Increment()
        {
            Interlocked.Increment(ref _Cells[Cell()]);
        }

        /// <summary>
        /// Add a value (negative to subtract).
        /// </summary>
        /// <param name="value">Value.</param>
        public void Add(long value)
        {
            Interlocked.Add(ref _Cells[Cell()], value);
        }

        /// <summary>
        /// Take the total and zero every cell.
        /// </summary>
        /// <returns>The total taken.</returns>
        public long Drain()
        {
            long sum = 0;
            for (int i = _Stride; i < _Cells.Length; i += _Stride)
            {
                if (Volatile.Read(ref _Cells[i]) != 0) sum += Interlocked.Exchange(ref _Cells[i], 0);
            }

            return sum;
        }

        #endregion

        #region Private-Methods

        private int Cell()
        {
            return ((Thread.GetCurrentProcessorId() & _Mask) + 1) * _Stride;
        }

        #endregion
    }
}
