namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Read new entries from several streams, never blocking (<c>XREAD</c>; the try step of <c>XREAD BLOCK</c>).
    /// </summary>
    public sealed class StreamReadRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Streams and start positions.
        /// </summary>
        public List<StreamReadPosition> Positions { get; set; } = new List<StreamReadPosition>();

        /// <summary>
        /// Entries per stream at most (<c>COUNT</c>).
        /// </summary>
        public long? Count { get; set; }

        /// <summary>
        /// Entries in total at most (<c>MAXCOUNT</c>, Redis 8).
        /// </summary>
        public long? MaxCount { get; set; }

        /// <summary>
        /// Stop once the reply reaches this many bytes of fields and values (<c>MAXSIZE</c>, Redis 8; at least
        /// one entry is returned).
        /// </summary>
        public long? MaxSize { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            foreach (StreamReadPosition item in Positions) keys.Add(item.Key);
            return keys;
        }

        #endregion
    }
}
