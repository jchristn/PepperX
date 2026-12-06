namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One pending entry in an extended <c>XPENDING</c> reply.
    /// </summary>
    public sealed class StreamPendingItem
    {
        #region Public-Members

        /// <summary>
        /// Id.
        /// </summary>
        public StreamId Id { get; set; }

        /// <summary>
        /// Owning consumer (empty for an entry released by <c>XNACK</c>).
        /// </summary>
        public byte[] Consumer { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Milliseconds since last delivery (-1 for never).
        /// </summary>
        public long IdleMs { get; set; }

        /// <summary>
        /// Delivery count.
        /// </summary>
        public long DeliveryCount { get; set; }

        #endregion
    }
}
