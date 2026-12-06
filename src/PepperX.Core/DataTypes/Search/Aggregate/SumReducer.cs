namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;

    /// <summary>
    /// <c>SUM 1 @prop</c>: the sum of the values that convert to numbers; NaN (<c>nan</c>) when none do.
    /// </summary>
    public sealed class SumReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "SUM";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        public SumReducer(string property)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new double[2];
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            double[] s = (double[])state;
            SearchValue? v = Read(row);
            double d;
            if (v != null && v.TryToNumber(out d))
            {
                s[0] += d;
                s[1] += 1;
            }
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            double[] s = (double[])state;
            return SearchValue.FromNumber(s[1] == 0 ? ApplyExpression.PositiveNaN : s[0]);
        }

        #endregion
    }
}
