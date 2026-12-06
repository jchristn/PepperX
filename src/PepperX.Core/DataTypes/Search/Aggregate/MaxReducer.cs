namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;

    /// <summary>
    /// <c>MAX 1 @prop</c>: the largest numeric value (<c>-inf</c> when there is none).
    /// </summary>
    public sealed class MaxReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "MAX";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        public MaxReducer(string property)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new double[] { Double.NegativeInfinity };
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            double[] s = (double[])state;
            SearchValue? v = Read(row);
            double d;
            if (v == null || !v.TryToNumber(out d)) return;
            if (!(s[0] > d)) s[0] = d;
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            return SearchValue.FromNumber(((double[])state)[0]);
        }

        #endregion
    }
}
