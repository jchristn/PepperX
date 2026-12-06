namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One <c>RETURN</c> entry: <c>path [AS name]</c>.
    /// </summary>
    public sealed class SearchReturnField
    {
        #region Public-Members

        /// <summary>
        /// Attribute name or JSON path.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Reply name (the path unless <c>AS</c> was given).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        #endregion
    }
}
