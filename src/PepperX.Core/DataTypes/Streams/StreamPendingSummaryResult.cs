namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The <c>XPENDING</c> summary form.
    /// </summary>
    public sealed class StreamPendingSummaryResult
    {
        #region Public-Members

        /// <summary>
        /// Pending entries.
        /// </summary>
        public long Count { get; set; }

        /// <summary>
        /// Lowest pending id, or null when none.
        /// </summary>
        public StreamId? MinId { get; set; }

        /// <summary>
        /// Highest pending id, or null.
        /// </summary>
        public StreamId? MaxId { get; set; }

        /// <summary>
        /// Consumers with pending entries.
        /// </summary>
        public List<StreamPendingConsumer> Consumers { get; set; } = new List<StreamPendingConsumer>();

        #endregion
    }
}
