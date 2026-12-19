namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TOLIST 1 @prop</c>: the distinct non-null values (array elements added one by one). Redis returns them in
    /// hash-table order; this keeps first-seen order (a recorded deviation).
    /// </summary>
    public sealed class ToListReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "TOLIST";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Property.</param>
        public ToListReducer(string property)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new ToListState();
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            ToListState s = (ToListState)state;
            SearchValue? v = Read(row);
            if (v == null || v.Kind == SearchValueKindEnum.Null) return;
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
            return SearchValue.FromArray(((ToListState)state).Values);
        }

        #endregion

        #region Private-Methods

        private static void AddOne(ToListState s, SearchValue v)
        {
            if (v.Kind == SearchValueKindEnum.Null) return;
            string key = v.DistinctKey();
            CommandBudget.Work(key.Length + 16L);
            if (!s.Seen.Add(key)) return;
            CommandBudget.Hold(64 + 2L * key.Length);
            s.Values.Add(v);
        }

        #endregion

        #region Private-Classes

        private sealed class ToListState
        {
            internal HashSet<string> Seen { get; } = new HashSet<string>(StringComparer.Ordinal);

            internal List<SearchValue> Values { get; } = new List<SearchValue>();
        }

        #endregion
    }
}
