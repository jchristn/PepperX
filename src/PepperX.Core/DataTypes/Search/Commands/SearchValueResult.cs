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

        /// <summary>
        /// The RESP3 reply when its layout differs from <see cref="Value"/> (<c>FT.INFO</c> attributes carry their
        /// flags under a <c>flags</c> key in RESP3 and inline in RESP2), or null to use <see cref="Value"/>.
        /// </summary>
        public SearchValue? Resp3Value { get; set; } = null;

        #endregion
    }
}
