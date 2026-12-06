namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Sorted-set entries in reply order.
    /// </summary>
    public sealed class SortedSetEntriesResult
    {
        #region Public-Members

        /// <summary>
        /// Entries.
        /// </summary>
        public List<SortedSetEntry> Entries { get; set; } = new List<SortedSetEntry>();

        #endregion
    }
}
