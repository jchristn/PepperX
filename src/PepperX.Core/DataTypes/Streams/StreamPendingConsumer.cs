namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A consumer's pending count in an <c>XPENDING</c> summary.
    /// </summary>
    public sealed class StreamPendingConsumer
    {
        #region Public-Members

        /// <summary>
        /// Consumer name.
        /// </summary>
        public byte[] Consumer { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Pending entries.
        /// </summary>
        public long Count { get; set; }

        #endregion
    }
}
