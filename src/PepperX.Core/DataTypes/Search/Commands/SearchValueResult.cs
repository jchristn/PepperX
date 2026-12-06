namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A result whose shape is open-ended: <c>FT.INFO</c>, <c>FT.HYBRID</c>, <c>FT._LIST WITHCLUSTERSTATE</c>.
    /// </summary>
    public sealed class SearchValueResult
    {
        #region Public-Members

        /// <summary>
        /// The reply.
        /// </summary>
        public SearchValue Value { get; set; } = new SearchValue();

        #endregion
    }
}
