namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One <c>FT.CONFIG GET|HELP</c> entry.
    /// </summary>
    public sealed class SearchConfigOption
    {
        #region Public-Members

        /// <summary>
        /// Option name as RediSearch spells it (upper case).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Current value text, or null.
        /// </summary>
        public string? Value { get; set; } = null;

        /// <summary>
        /// Help text (<c>HELP</c>).
        /// </summary>
        public string Description { get; set; } = String.Empty;

        #endregion
    }
}
