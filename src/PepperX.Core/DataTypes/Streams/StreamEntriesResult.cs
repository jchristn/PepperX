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

        /// <summary>
        /// Whether the key held a stream. Redis replies to <c>XRANGE ... COUNT 0</c> (or a negative count) with a
        /// null array for an existing stream but with an empty array for a missing key, so the engine sets this.
        /// </summary>
        public bool KeyExists { get; set; }

        #endregion
    }
}
