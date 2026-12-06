namespace PepperX.Core.DataTypes.Search.Aggregate
{
    /// <summary>
    /// <c>COUNT 0</c>: rows in the group.
    /// </summary>
    public sealed class CountReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "COUNT";

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new long[1];
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            ((long[])state)[0]++;
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            return SearchValue.FromNumber(((long[])state)[0]);
        }

        #endregion
    }
}
