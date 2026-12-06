namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Pending entries.
    /// </summary>
    public sealed class StreamPendingRangeResult
    {
        #region Public-Members

        /// <summary>
        /// Entries in id order.
        /// </summary>
        public List<StreamPendingItem> Entries { get; set; } = new List<StreamPendingItem>();

        #endregion
    }
}
