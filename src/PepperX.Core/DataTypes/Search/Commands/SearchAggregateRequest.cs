namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.AGGREGATE index query [options] [steps]</c>.
    /// </summary>
    public sealed class SearchAggregateRequest : SearchQueryRequestBase
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool IsSearch => false;

        #endregion
    }
}
