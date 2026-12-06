namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Claimed entries (or ids with <c>JUSTID</c>).
    /// </summary>
    public sealed class StreamClaimResult
    {
        #region Public-Members

        /// <summary>
        /// Claimed entries (without <c>JUSTID</c>).
        /// </summary>
        public List<StreamEntry> Entries { get; set; } = new List<StreamEntry>();

        /// <summary>
        /// Claimed ids (with <c>JUSTID</c>).
        /// </summary>
        public List<StreamId> Ids { get; set; } = new List<StreamId>();

        #endregion
    }
}
