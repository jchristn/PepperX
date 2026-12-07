namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One page of <c>HSCAN</c>.
    /// </summary>
    public sealed class HashScanResult
    {
        #region Public-Members

        /// <summary>
        /// Next cursor, or 0 when done.
        /// </summary>
        public ulong NextCursor { get; set; }

        /// <summary>
        /// Entries in this page (values empty with <c>NOVALUES</c>).
        /// </summary>
        public List<HashFieldEntry> Entries { get; set; } = new List<HashFieldEntry>();

        #endregion
    }
}
