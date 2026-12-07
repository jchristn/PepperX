namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The <c>XPENDING</c> extended form.
    /// </summary>
    public sealed class StreamPendingRangeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Group name.
        /// </summary>
        public byte[] Group { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// <c>IDLE</c>, or null.
        /// </summary>
        public long? MinIdleMs { get; set; }

        /// <summary>
        /// Lowest id (exclusive bounds resolved by the parser).
        /// </summary>
        public StreamId Start { get; set; }

        /// <summary>
        /// Highest id.
        /// </summary>
        public StreamId End { get; set; }

        /// <summary>
        /// Entries at most.
        /// </summary>
        public long Count { get; set; }

        /// <summary>
        /// Only this consumer's entries, or null.
        /// </summary>
        public byte[]? Consumer { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
