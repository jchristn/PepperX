namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A group in <c>XINFO STREAM FULL</c>.
    /// </summary>
    public sealed class StreamGroupFullInfo
    {
        #region Public-Members

        /// <summary>
        /// Group name.
        /// </summary>
        public byte[] Name { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Last delivered id.
        /// </summary>
        public StreamId LastDeliveredId { get; set; }

        /// <summary>
        /// Entries read, or null when unknown.
        /// </summary>
        public long? EntriesRead { get; set; }

        /// <summary>
        /// Lag, or null when it cannot be computed.
        /// </summary>
        public long? Lag { get; set; }

        /// <summary>
        /// Pending entries.
        /// </summary>
        public long PelCount { get; set; }

        /// <summary>
        /// Pending entries released by <c>XNACK</c> (<c>nacked-count</c>).
        /// </summary>
        public long NackedCount { get; set; }

        /// <summary>
        /// Pending entries, up to the count.
        /// </summary>
        public List<StreamPendingEntry> Pending { get; set; } = new List<StreamPendingEntry>();

        /// <summary>
        /// Consumers.
        /// </summary>
        public List<StreamConsumerFullInfo> Consumers { get; set; } = new List<StreamConsumerFullInfo>();

        #endregion
    }
}
