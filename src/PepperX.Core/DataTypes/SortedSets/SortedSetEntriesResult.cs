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
        public List<SortedSetEntry> Entries
        {
            get
            {
                if (_Entries == null) _Entries = Draws == null ? new List<SortedSetEntry>() : Draws.ToList();
                return _Entries;
            }
            set
            {
                _Entries = value;
            }
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// For a negative count, what was drawn. <see cref="Entries"/> then takes its items from here.
        /// </summary>
        internal RandomDraws<SortedSetEntry>? Draws { get; set; } = null;

        #endregion

        #region Private-Members

        private List<SortedSetEntry>? _Entries = null;

        #endregion
    }
}
