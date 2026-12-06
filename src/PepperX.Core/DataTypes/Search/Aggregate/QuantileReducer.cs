namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;

    /// <summary>
    /// <c>QUANTILE 2|3 @prop pct [resolution]</c>: an approximate quantile from <see cref="QuantileStream"/>
    /// (array elements are inserted one by one; NaN when there are no numeric values).
    /// </summary>
    public sealed class QuantileReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "QUANTILE";

        /// <summary>
        /// Quantile (0 to 1).
        /// </summary>
        public double Percentile { get; }

        /// <summary>
        /// Stream buffer size (default 500, at most 1000).
        /// </summary>
        public int Resolution { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        /// <param name="percentile">Quantile.</param>
        /// <param name="resolution">Resolution.</param>
        public QuantileReducer(string property, double percentile, int resolution)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
            if (!(percentile >= 0 && percentile <= 1)) throw new ArgumentOutOfRangeException(nameof(percentile));
            if (resolution < 1) throw new ArgumentOutOfRangeException(nameof(resolution));
            Percentile = percentile;
            Resolution = resolution;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new QuantileStream(Resolution);
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            QuantileStream qs = (QuantileStream)state;
            SearchValue? v = Read(row);
            if (v == null) return;
            double d;
            if (v.Kind == SearchValueKindEnum.Array)
            {
                foreach (SearchValue item in v.Items!) if (item.TryToNumber(out d)) qs.Insert(d);
            }
            else if (v.TryToNumber(out d))
            {
                qs.Insert(d);
            }
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            return SearchValue.FromNumber(((QuantileStream)state).Query(Percentile));
        }

        #endregion
    }
}
