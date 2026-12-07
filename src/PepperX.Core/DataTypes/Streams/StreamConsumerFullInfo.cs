namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A consumer in <c>XINFO STREAM FULL</c>.
    /// </summary>
    public sealed class StreamConsumerFullInfo
    {
        #region Public-Members

        /// <summary>
        /// Consumer name.
        /// </summary>
        public byte[] Name { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Last interaction (<c>seen-time</c>).
        /// </summary>
        public long SeenTimeUnixMs { get; set; }

        /// <summary>
        /// Last successful delivery (<c>active-time</c>), or -1.
        /// </summary>
        public long ActiveTimeUnixMs { get; set; }

        /// <summary>
        /// Pending entries.
        /// </summary>
        public long PelCount { get; set; }

        /// <summary>
        /// Pending entries (consumer omitted in the reply), up to the count.
        /// </summary>
        public List<StreamPendingEntry> Pending { get; set; } = new List<StreamPendingEntry>();

        #endregion
    }
}
