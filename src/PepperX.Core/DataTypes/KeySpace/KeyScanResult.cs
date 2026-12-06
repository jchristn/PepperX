namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One page of a key scan.
    /// </summary>
    public sealed class KeyScanResult
    {
        #region Public-Members

        /// <summary>
        /// Cursor for the next page, or 0 when the scan is complete.
        /// </summary>
        public ulong NextCursor { get; set; }

        /// <summary>
        /// Keys in this page.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        #endregion
    }
}
