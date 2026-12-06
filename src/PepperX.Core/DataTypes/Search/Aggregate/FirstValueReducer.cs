namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;

    /// <summary>
    /// <c>FIRST_VALUE {nargs} @ret [BY @sort [ASC|DESC]]</c>: the return property of the first row, or of the row
    /// with the smallest (ASC) or largest (DESC) sort value. Rows with a missing or null sort value are skipped once a
    /// sort property is given.
    /// </summary>
    public sealed class FirstValueReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "FIRST_VALUE";

        /// <summary>
        /// Sort property, or null.
        /// </summary>
        public string? SortProperty { get; }

        /// <summary>
        /// True for ascending.
        /// </summary>
        public bool Ascending { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="property">Return property.</param>
        /// <param name="sortProperty">Sort property, or null.</param>
        /// <param name="ascending">Ascending.</param>
        public FirstValueReducer(string property, string? sortProperty, bool ascending)
        {
            Property = property ?? throw new ArgumentNullException(nameof(property));
            SortProperty = sortProperty;
            Ascending = ascending;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new SearchValue?[2];
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            SearchValue?[] s = (SearchValue?[])state;
            if (SortProperty == null)
            {
                if (s[0] == null) s[0] = Read(row) ?? SearchValue.NullValue;
                return;
            }
            SearchValue? sortVal = row.Get(SortProperty);
            if (sortVal == null || sortVal.Kind == SearchValueKindEnum.Null) return;
            SearchValue val = Read(row) ?? SearchValue.NullValue;
            if (s[1] == null)
            {
                s[0] = val;
                s[1] = sortVal;
                return;
            }
            int rc = (Ascending ? -1 : 1) * SearchValue.CompareLenient(sortVal, s[1]!);
            if (rc > 0)
            {
                s[0] = val;
                s[1] = sortVal;
            }
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            return ((SearchValue?[])state)[0] ?? SearchValue.NullValue;
        }

        #endregion
    }
}
