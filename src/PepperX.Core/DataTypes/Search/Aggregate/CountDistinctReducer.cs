namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>COUNT_DISTINCT 1 @prop</c>: exact number of distinct values (by type and content; null is skipped).
    /// </summary>
    public sealed class CountDistinctReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "COUNT_DISTINCT";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        public CountDistinctReducer(string property)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            SearchValue? v = Read(row);
            if (v == null || v.Kind == SearchValueKindEnum.Null) return;
            string key = v.DistinctKey();
            if (((HashSet<string>)state).Add(key)) CommandBudget.Hold(64 + 2L * key.Length);
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            return SearchValue.FromNumber(((HashSet<string>)state).Count);
        }

        #endregion
    }
}
