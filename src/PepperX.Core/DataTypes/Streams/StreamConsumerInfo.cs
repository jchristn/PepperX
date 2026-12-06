namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A consumer in <c>XINFO CONSUMERS</c>.
    /// </summary>
    public sealed class StreamConsumerInfo
    {
        #region Public-Members

        /// <summary>
        /// <c>name</c>.
        /// </summary>
        public byte[] Name { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// <c>pending</c>.
        /// </summary>
        public long Pending { get; set; }

        /// <summary>
        /// <c>idle</c>: since last interaction.
        /// </summary>
        public long IdleMs { get; set; }

        /// <summary>
        /// <c>inactive</c>: since last successful delivery, or -1.
        /// </summary>
        public long InactiveMs { get; set; }

        #endregion
    }
}
