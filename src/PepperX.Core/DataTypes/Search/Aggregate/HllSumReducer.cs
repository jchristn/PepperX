namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Text;

    /// <summary>
    /// <c>HLL_SUM 1 @prop</c>: merges sketches produced by HLL and returns the estimated count. Values that are not
    /// valid sketches are ignored. Sketch bytes travel as Latin-1 strings (one char per byte).
    /// </summary>
    public sealed class HllSumReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "HLL_SUM";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        public HllSumReducer(string property)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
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
            if (v == null || v.Kind != SearchValueKindEnum.String) return;
            byte[] registers;
            if (!SearchHyperLogLog.TryDeserialize(Encoding.Latin1.GetBytes(v.Text!), out registers)) return;
            ((SearchHyperLogLog)state).Merge(registers);
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            return SearchValue.FromNumber(((SearchHyperLogLog)state).Count());
        }

        #endregion
    }
}
