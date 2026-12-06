namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One page of <c>ZSCAN</c>.
    /// </summary>
    public sealed class SortedSetScanResult
    {
        #region Public-Members

        /// <summary>
        /// Next cursor, or 0 when done.
        /// </summary>
        public ulong NextCursor { get; set; }

        /// <summary>
        /// Entries in this page.
        /// </summary>
        public List<SortedSetEntry> Entries { get; set; } = new List<SortedSetEntry>();

        #endregion
    }
}
