namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Read as a consumer of a group (<c>XREADGROUP</c>; the try step of <c>XREADGROUP BLOCK</c>). Creates the
    /// consumer when new.
    /// </summary>
    public sealed class StreamReadGroupRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Group name.
        /// </summary>
        public byte[] Group { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Consumer name.
        /// </summary>
        public byte[] Consumer { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// <c>COUNT</c>.
        /// </summary>
        public long? Count { get; set; }

        /// <summary>
        /// <c>MAXCOUNT</c>.
        /// </summary>
        public long? MaxCount { get; set; }

        /// <summary>
        /// <c>MAXSIZE</c>.
        /// </summary>
        public long? MaxSize { get; set; }

        /// <summary>
        /// <c>CLAIM min-idle-time</c> (Redis 8.4): with <c>&gt;</c>, first claim pending entries idle at least
        /// this long, then read new ones.
        /// </summary>
        public long? ClaimMinIdleMs { get; set; }

        /// <summary>
        /// <c>NOACK</c>: do not add delivered entries to the pending list.
        /// </summary>
        public bool NoAck { get; set; }

        /// <summary>
        /// Streams with <see cref="StreamReadStartKindEnum.Undelivered"/> or an id (history).
        /// </summary>
        public List<StreamReadPosition> Positions { get; set; } = new List<StreamReadPosition>();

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
