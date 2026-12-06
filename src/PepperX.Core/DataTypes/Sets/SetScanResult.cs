namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One page of <c>SSCAN</c>.
    /// </summary>
    public sealed class SetScanResult
    {
        #region Public-Members

        /// <summary>
        /// Next cursor, or 0 when done.
        /// </summary>
        public ulong NextCursor { get; set; }

        /// <summary>
        /// Members in this page.
        /// </summary>
        public List<byte[]> Members { get; set; } = new List<byte[]>();

        #endregion
    }
}
