namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Claim idle pending entries by scanning from an id (<c>XAUTOCLAIM</c>).
    /// </summary>
    public sealed class StreamAutoClaimRequest : DataTypeRequest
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
        /// New owner.
        /// </summary>
        public byte[] Consumer { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Minimum idle time.
        /// </summary>
        public long MinIdleMs { get; set; }

        /// <summary>
        /// Scan start (exclusive bounds resolved by the parser).
        /// </summary>
        public StreamId Start { get; set; }

        /// <summary>
        /// Entries to claim at most.
        /// </summary>
        public long Count { get; set; } = 100;

        /// <summary>
        /// <c>JUSTID</c>.
        /// </summary>
        public bool JustId { get; set; }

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
