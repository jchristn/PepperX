namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A port of RediSearch's <c>QuantStream</c> (<c>util/quantile.c</c>, the CKMS biased-quantile stream with
    /// epsilon 0.01 and no target quantiles), so QUANTILE returns the same approximate values as Redis.
    /// </summary>
    public sealed class QuantileStream
    {
        #region Public-Members

        /// <summary>
        /// Values inserted (including buffered ones after a flush).
        /// </summary>
        public long Count => _N + _Buffer.Count;

        #endregion

        #region Private-Members

        private const double _Epsilon = 0.01;
        private readonly int _BufferCap;
        private readonly List<double> _Buffer = new List<double>();
        private readonly LinkedList<QuantileSample> _Samples = new LinkedList<QuantileSample>();
        private long _N = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="bufferCapacity">Buffer capacity (the QUANTILE resolution).</param>
        public QuantileStream(int bufferCapacity)
        {
            if (bufferCapacity < 1) throw new ArgumentOutOfRangeException(nameof(bufferCapacity));
            _BufferCap = bufferCapacity;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Insert a value.
        /// </summary>
        /// <param name="value">Value.</param>
        public void Insert(double value)
        {
            _Buffer.Add(value);
            if (_Buffer.Count == _BufferCap)
            {
                Flush();
                Compress();
            }
        }

        /// <summary>
        /// Query a quantile.
        /// </summary>
        /// <param name="q">Quantile (0 to 1).</param>
        /// <returns>Value, or NaN when empty.</returns>
        public double Query(double q)
        {
            if (_Buffer.Count > 0) Flush();
            double t = Math.Ceiling(q * _N);
            t += Math.Floor(MaxVal(t) / 2.0);
            LinkedListNode<QuantileSample>? prev = _Samples.First;
            if (prev == null) return ApplyExpression.PositiveNaN;
            double r = 0;
            for (LinkedListNode<QuantileSample>? cur = prev.Next; cur != null; cur = cur.Next)
            {
                if (r + cur.Value.G + cur.Value.D >= t) break;
                r += cur.Value.G;
                prev = cur;
            }
            return prev.Value.V;
        }

        #endregion

        #region Private-Methods

        private static double MaxVal(double r)
        {
            return _Epsilon * 2.0 * r;
        }

        private void Flush()
        {
            _Buffer.Sort((a, b) => a < b ? -1 : a > b ? 1 : 0);
            double r = 0;
            LinkedListNode<QuantileSample>? pos = _Samples.First;
            foreach (double cur in _Buffer)
            {
                QuantileSample s = new QuantileSample();
                s.V = cur;
                s.G = 1;
                bool inserted = false;
                while (pos != null)
                {
                    if (pos.Value.V > cur)
                    {
                        s.D = (float)(Math.Floor(MaxVal(r)) - 1);
                        _Samples.AddBefore(pos, s);
                        inserted = true;
                        break;
                    }
                    r += pos.Value.G;
                    pos = pos.Next;
                }
                if (!inserted)
                {
                    s.D = 0;
                    _Samples.AddLast(s);
                }
                _N++;
            }
            _Buffer.Clear();
        }

        private void Compress()
        {
            if (_Samples.Count < 2) return;
            LinkedListNode<QuantileSample>? cur = _Samples.Last!.Previous;
            double r = _N - 1 - _Samples.Last.Value.G;
            while (cur != null)
            {
                LinkedListNode<QuantileSample>? nextCur = cur.Previous;
                QuantileSample parent = cur.Next!.Value;
                float gCur = cur.Value.G;
                if (cur.Value.G + parent.G + parent.D <= MaxVal(r))
                {
                    parent.G += gCur;
                    _Samples.Remove(cur);
                }
                r -= gCur;
                cur = nextCur;
            }
        }

        #endregion

        #region Private-Classes

        private sealed class QuantileSample
        {
            internal double V { get; set; } = 0;

            internal float G { get; set; } = 0;

            internal float D { get; set; } = 0;
        }

        #endregion
    }
}
