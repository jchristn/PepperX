namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Stream entries in reply order.
    /// </summary>
    public sealed class StreamEntriesResult
    {
        #region Public-Members

        /// <summary>
        /// Entries.
        /// </summary>
        public List<StreamEntry> Entries { get; set; } = new List<StreamEntry>();

        #endregion
    }
}
