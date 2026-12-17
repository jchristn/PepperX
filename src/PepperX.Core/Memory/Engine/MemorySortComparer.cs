namespace PepperX.Core.Memory.Engine
{
    using System;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Redis's <c>sortCompare</c> for <c>SORT</c>: numeric sorts compare scores and break ties by the element bytes
    /// so the order is deterministic; <c>ALPHA</c> sorts use <see cref="SortText"/> (on the <c>BY</c> value, where a missing one
    /// sorts first); <c>DESC</c> reverses the result.
    /// </summary>
    internal sealed class MemorySortComparer
    {
        #region Private-Members

        private readonly bool _Alpha;
        private readonly bool _ByPattern;
        private readonly bool _Descending;
        private readonly bool _Store;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="alpha">Byte-wise comparison.</param>
        /// <param name="byPattern">Compare the <c>BY</c> values rather than the elements.</param>
        /// <param name="descending">Reverse the order.</param>
        /// <param name="store">Whether the result is stored.</param>
        internal MemorySortComparer(bool alpha, bool byPattern, bool descending, bool store)
        {
            _Alpha = alpha;
            _ByPattern = byPattern;
            _Descending = descending;
            _Store = store;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compare two items.
        /// </summary>
        /// <param name="a">First.</param>
        /// <param name="b">Second.</param>
        /// <returns>Comparison.</returns>
        internal int Compare(MemorySortItem a, MemorySortItem b)
        {
            int cmp;
            if (!_Alpha)
            {
                if (a.Score > b.Score) cmp = 1;
                else if (a.Score < b.Score) cmp = -1;
                else cmp = Bytes(a.Element, b.Element);
            }
            else if (_ByPattern)
            {
                if (a.CompareBytes == null || b.CompareBytes == null)
                {
                    if (a.CompareBytes == b.CompareBytes) cmp = 0;
                    else if (a.CompareBytes == null) cmp = -1;
                    else cmp = 1;
                }
                else
                {
                    cmp = SortText.Compare(a.CompareBytes, b.CompareBytes, _Store);
                }
            }
            else
            {
                cmp = SortText.Compare(a.Element, b.Element, _Store);
            }

            return _Descending ? -cmp : cmp;
        }

        #endregion

        #region Private-Methods

        private static int Bytes(byte[] a, byte[] b)
        {
            int c = a.AsSpan().SequenceCompareTo(b);
            return c < 0 ? -1 : (c > 0 ? 1 : 0);
        }

        #endregion
    }
}
