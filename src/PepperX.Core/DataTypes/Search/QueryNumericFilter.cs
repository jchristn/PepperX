namespace PepperX.Core.DataTypes.Search
{
    using System;

    /// <summary>
    /// A numeric range on one field (<c>NumericFilter</c>): from a query (<c>@f:[min max]</c>, <c>@f&gt;=x</c>, ...) or
    /// from <c>FT.SEARCH ... FILTER</c>.
    /// </summary>
    public sealed class QueryNumericFilter
    {
        #region Public-Members

        /// <summary>
        /// Field name as written in the query.
        /// </summary>
        public string FieldName { get; set; } = String.Empty;

        /// <summary>
        /// The field's schema position, or -1 when unknown.
        /// </summary>
        public int FieldIndex { get; set; } = -1;

        /// <summary>
        /// Lower bound (may be negative infinity).
        /// </summary>
        public double Min { get; set; } = Double.NegativeInfinity;

        /// <summary>
        /// Upper bound (may be positive infinity).
        /// </summary>
        public double Max { get; set; } = Double.PositiveInfinity;

        /// <summary>
        /// Whether <see cref="Min"/> is included.
        /// </summary>
        public bool MinInclusive { get; set; } = true;

        /// <summary>
        /// Whether <see cref="Max"/> is included.
        /// </summary>
        public bool MaxInclusive { get; set; } = true;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a value is in range.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>True when in range.</returns>
        public bool Matches(double value)
        {
            bool lower = MinInclusive ? value >= Min : value > Min;
            bool upper = MaxInclusive ? value <= Max : value < Max;
            return lower && upper;
        }

        #endregion
    }
}
