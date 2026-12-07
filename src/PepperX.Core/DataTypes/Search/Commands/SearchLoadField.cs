namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One <c>LOAD</c> entry: <c>path [AS name]</c>.
    /// </summary>
    public sealed class SearchLoadField
    {
        #region Public-Members

        /// <summary>
        /// Property, <c>@name</c>, or JSON path, as given.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// <c>AS</c>, or null.
        /// </summary>
        public string? Name { get; set; } = null;

        #endregion
    }
}
