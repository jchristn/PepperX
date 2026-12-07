namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The key popped from and its entries, or no key.
    /// </summary>
    public sealed class SortedSetMultiPopResult
    {
        #region Public-Members

        /// <summary>
        /// The key popped from, or null when every set was empty.
        /// </summary>
        public string? Key { get; set; }

        /// <summary>
        /// Popped entries.
        /// </summary>
        public List<SortedSetEntry> Entries { get; set; } = new List<SortedSetEntry>();

        #endregion
    }
}
