namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>FT._LIST [WITHCLUSTERSTATE]</c>.
    /// </summary>
    public sealed class SearchListRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// <c>WITHCLUSTERSTATE</c>: the cluster diagnostic payload instead of the names.
        /// </summary>
        public bool WithClusterState { get; set; } = false;

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override IReadOnlyList<string> GetKeys()
        {
            return Array.Empty<string>();
        }

        #endregion
    }
}
