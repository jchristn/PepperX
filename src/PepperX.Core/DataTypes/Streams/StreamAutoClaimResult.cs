namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of <c>XAUTOCLAIM</c>.
    /// </summary>
    public sealed class StreamAutoClaimResult
    {
        #region Public-Members

        /// <summary>
        /// Where the next call should start (0-0 when the scan is complete).
        /// </summary>
        public StreamId NextStart { get; set; }

        /// <summary>
        /// Claimed entries (without <c>JUSTID</c>).
        /// </summary>
        public List<StreamEntry> Entries { get; set; } = new List<StreamEntry>();

        /// <summary>
        /// Claimed ids (with <c>JUSTID</c>).
        /// </summary>
        public List<StreamId> Ids { get; set; } = new List<StreamId>();

        /// <summary>
        /// Pending ids whose entries no longer exist (removed from the pending list).
        /// </summary>
        public List<StreamId> DeletedIds { get; set; } = new List<StreamId>();

        #endregion
    }
}
