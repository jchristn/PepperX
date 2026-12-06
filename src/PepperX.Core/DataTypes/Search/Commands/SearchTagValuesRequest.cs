namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.TAGVALS index field</c>.
    /// </summary>
    public sealed class SearchTagValuesRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// The TAG field.
        /// </summary>
        public string FieldName { get; set; } = String.Empty;

        #endregion
    }
}
