namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One stream's entries in a read reply.
    /// </summary>
    public sealed class StreamReadStream
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Entries, in id order.
        /// </summary>
        public List<StreamReadItem> Items { get; set; } = new List<StreamReadItem>();

        #endregion
    }
}
