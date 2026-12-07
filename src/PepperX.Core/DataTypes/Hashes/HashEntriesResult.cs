namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Hash entries. An omitted part (field or value, per the request) is an empty array.
    /// </summary>
    public sealed class HashEntriesResult
    {
        #region Public-Members

        /// <summary>
        /// Entries in the hash's iteration order (Memory: insertion order of the dictionary; Durable: field
        /// bytes). Order is not part of the contract.
        /// </summary>
        public List<HashFieldEntry> Entries { get; set; } = new List<HashFieldEntry>();

        #endregion
    }
}
