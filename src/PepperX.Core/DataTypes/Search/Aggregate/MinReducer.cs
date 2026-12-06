namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;

    /// <summary>
    /// <c>MIN 1 @prop</c>: the smallest numeric value (<c>inf</c> when there is none).
    /// </summary>
    public sealed class MinReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "MIN";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        public MinReducer(string property)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new double[] { Double.PositiveInfinity };
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            double[] s = (double[])state;
            SearchValue? v = Read(row);
            double d;
            if (v == null || !v.TryToNumber(out d)) return;
            if (!(s[0] < d)) s[0] = d;
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            return SearchValue.FromNumber(((double[])state)[0]);
        }

        #endregion
    }
}
