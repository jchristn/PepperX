namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A group in <c>XINFO GROUPS</c>.
    /// </summary>
    public sealed class StreamGroupInfo
    {
        #region Public-Members

        /// <summary>
        /// <c>name</c>.
        /// </summary>
        public byte[] Name { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// <c>consumers</c>.
        /// </summary>
        public long Consumers { get; set; }

        /// <summary>
        /// <c>pending</c>.
        /// </summary>
        public long Pending { get; set; }

        /// <summary>
        /// <c>last-delivered-id</c>.
        /// </summary>
        public StreamId LastDeliveredId { get; set; }

        /// <summary>
        /// <c>entries-read</c>, or null.
        /// </summary>
        public long? EntriesRead { get; set; }

        /// <summary>
        /// <c>lag</c>, or null.
        /// </summary>
        public long? Lag { get; set; }

        #endregion
    }
}
