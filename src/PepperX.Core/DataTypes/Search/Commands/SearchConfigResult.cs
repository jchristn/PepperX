namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of <c>FT.CONFIG</c>.
    /// </summary>
    public sealed class SearchConfigResult
    {
        #region Public-Members

        /// <summary>
        /// <c>GET</c> and <c>HELP</c> entries (empty for an unknown name).
        /// </summary>
        public List<SearchConfigOption> Options { get; set; } = new List<SearchConfigOption>();

        /// <summary>
        /// <c>SET</c>: values were left over, so Redis replies <c>EXCESSARGS</c> rather than <c>OK</c>.
        /// </summary>
        public bool ExcessArguments { get; set; } = false;

        #endregion
    }
}
