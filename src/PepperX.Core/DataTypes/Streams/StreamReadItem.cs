namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One entry in a read reply: its id, its fields (null for a deleted entry in a group history read), and, for
    /// <c>XREADGROUP CLAIM</c>, its claim information.
    /// </summary>
    public sealed class StreamReadItem
    {
        #region Public-Members

        /// <summary>
        /// Id.
        /// </summary>
        public StreamId Id { get; set; }

        /// <summary>
        /// Flat field, value pairs, or null when the entry was deleted.
        /// </summary>
        public List<byte[]>? Fields { get; set; }

        /// <summary>
        /// Whether <see cref="IdleMs"/> and <see cref="DeliveryCount"/> are part of the reply (<c>XREADGROUP
        /// CLAIM</c>).
        /// </summary>
        public bool HasClaimInfo { get; set; }

        /// <summary>
        /// Milliseconds since the entry was last delivered (0 for a new entry).
        /// </summary>
        public long IdleMs { get; set; }

        /// <summary>
        /// Delivery count before this read (0 for a new entry).
        /// </summary>
        public long DeliveryCount { get; set; }

        #endregion
    }
}
