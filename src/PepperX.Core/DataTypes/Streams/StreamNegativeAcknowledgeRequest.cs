namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Release claimed entries back to the group without acknowledging them (<c>XNACK</c>, Redis 8.8): they stay
    /// pending with no owner and are delivered again by <c>XREADGROUP CLAIM</c> or <c>XAUTOCLAIM</c>.
    /// </summary>
    public sealed class StreamNegativeAcknowledgeRequest : DataTypeRequest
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
        /// Mode.
        /// </summary>
        public StreamNackModeEnum Mode { get; set; } = StreamNackModeEnum.Silent;

        /// <summary>
        /// Ids.
        /// </summary>
        public List<StreamId> Ids { get; set; } = new List<StreamId>();

        /// <summary>
        /// <c>RETRYCOUNT</c>: set the delivery count, or null.
        /// </summary>
        public long? RetryCount { get; set; }

        /// <summary>
        /// <c>FORCE</c>: create pending entries for ids not pending.
        /// </summary>
        public bool Force { get; set; }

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
