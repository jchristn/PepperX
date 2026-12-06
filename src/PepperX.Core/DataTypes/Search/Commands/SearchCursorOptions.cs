namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>WITHCURSOR [COUNT n] [MAXIDLE ms]</c>.
    /// </summary>
    public sealed class SearchCursorOptions
    {
        #region Public-Members

        /// <summary>
        /// <c>COUNT</c> (rows per read), or null for the configured default.
        /// </summary>
        public long? Count { get; set; } = null;

        /// <summary>
        /// <c>MAXIDLE</c>, or null; values above the configured maximum (300000 by default) are capped by the engine.
        /// </summary>
        public long? MaxIdleMs { get; set; } = null;

        #endregion
    }
}
