namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;

    /// <summary>
    /// <c>STDDEV 1 @prop</c>: sample standard deviation (Welford), over array elements too; 0 for fewer than two
    /// values.
    /// </summary>
    public sealed class StdDevReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "STDDEV";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        public StdDevReducer(string property)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new double[3];
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            double[] s = (double[])state;
            SearchValue? v = Read(row);
            if (v == null) return;
            if (v.Kind == SearchValueKindEnum.Array)
            {
                foreach (SearchValue item in v.Items!) AddOne(s, item);
            }
            else
            {
                AddOne(s, v);
            }
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            double[] s = (double[])state;
            double variance = s[0] > 1 ? s[2] / (s[0] - 1) : 0.0;
            return SearchValue.FromNumber(Math.Sqrt(variance));
        }

        #endregion

        #region Private-Methods

        private static void AddOne(double[] s, SearchValue v)
        {
            double num;
            if (!v.TryToNumber(out num)) return;
            s[0] += 1;
            if (s[0] == 1)
            {
                s[1] = num;
                s[2] = 0;
            }
            else
            {
                double mean = s[1] + (num - s[1]) / s[0];
                s[2] += (num - s[1]) * (num - mean);
                s[1] = mean;
            }
        }

        #endregion
    }
}
