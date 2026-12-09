namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The indexed values of one numeric field in a sorted array, so the number of values in a range is two binary
    /// searches (PF8). A <see cref="SortedSet{T}"/> view walks every element of its range when it is created, which
    /// made counting a 200,000-document price range the largest cost of a hybrid query. A snapshot is immutable; the
    /// index drops it when the field changes.
    /// </summary>
    internal sealed class SearchNumericSnapshot
    {
        #region Internal-Members

        /// <summary>
        /// Number of values.
        /// </summary>
        internal int Count => _Values.Length;

        #endregion

        #region Private-Members

        private readonly double[] _Values;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Snapshot a field's values (value, document id) in their sorted order.
        /// </summary>
        /// <param name="numbers">The field's values.</param>
        internal SearchNumericSnapshot(SortedSet<KeyValuePair<double, long>> numbers)
        {
            if (numbers == null) throw new ArgumentNullException(nameof(numbers));
            _Values = new double[numbers.Count];
            int i = 0;
            foreach (KeyValuePair<double, long> kv in numbers) _Values[i++] = kv.Key;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Number of values <see cref="QueryNumericFilter.Matches(double)"/> accepts.
        /// </summary>
        /// <param name="filter">Filter.</param>
        /// <returns>Count.</returns>
        internal long CountMatching(QueryNumericFilter filter)
        {
            if (filter == null) throw new ArgumentNullException(nameof(filter));
            // A NaN bound matches nothing, as Matches does.
            if (Double.IsNaN(filter.Min) || Double.IsNaN(filter.Max)) return 0;
            int lower = filter.MinInclusive ? FirstNotBelow(filter.Min) : FirstAbove(filter.Min);
            int upper = filter.MaxInclusive ? FirstAbove(filter.Max) : FirstNotBelow(filter.Max);
            return upper > lower ? upper - lower : 0;
        }

        #endregion

        #region Private-Methods

        private int FirstNotBelow(double value)
        {
            int lo = 0;
            int hi = _Values.Length;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_Values[mid] < value) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        private int FirstAbove(double value)
        {
            int lo = 0;
            int hi = _Values.Length;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_Values[mid] <= value) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        #endregion
    }
}
