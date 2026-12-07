namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Text;

    /// <summary>
    /// <c>COUNT_DISTINCTISH 1 @prop</c> (estimated distinct count) and <c>HLL 1 @prop</c> (the serialized sketch),
    /// both over <see cref="SearchHyperLogLog"/>. Null values are skipped.
    /// </summary>
    public sealed class CountDistinctishReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => Raw ? "HLL" : "COUNT_DISTINCTISH";

        /// <summary>
        /// True for HLL (return the serialized sketch).
        /// </summary>
        public bool Raw { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        /// <param name="raw">True for HLL.</param>
        public CountDistinctishReducer(string property, bool raw)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
            Raw = raw;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new SearchHyperLogLog();
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            SearchValue? v = Read(row);
            if (v == null || v.Kind == SearchValueKindEnum.Null) return;
            ((SearchHyperLogLog)state).Add(v);
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            SearchHyperLogLog hll = (SearchHyperLogLog)state;
            if (!Raw) return SearchValue.FromNumber(hll.Count());
            return SearchValue.FromString(Encoding.Latin1.GetString(hll.Serialize()));
        }

        #endregion
    }
}
