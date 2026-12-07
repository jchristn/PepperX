namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Change the owner of pending entries (<c>XCLAIM</c> with every option).
    /// </summary>
    public sealed class StreamClaimRequest : DataTypeRequest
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
        /// Claim only entries idle at least this long.
        /// </summary>
        public long MinIdleMs { get; set; }

        /// <summary>
        /// Ids.
        /// </summary>
        public List<StreamId> Ids { get; set; } = new List<StreamId>();

        /// <summary>
        /// <c>IDLE</c>: set the idle time, or null.
        /// </summary>
        public long? IdleMs { get; set; }

        /// <summary>
        /// <c>TIME</c>: set the delivery time, or null.
        /// </summary>
        public long? TimeUnixMs { get; set; }

        /// <summary>
        /// <c>RETRYCOUNT</c>, or null.
        /// </summary>
        public long? RetryCount { get; set; }

        /// <summary>
        /// <c>FORCE</c>: create pending entries for ids that exist but are not pending.
        /// </summary>
        public bool Force { get; set; }

        /// <summary>
        /// <c>JUSTID</c>: return ids only and do not increment delivery counts.
        /// </summary>
        public bool JustId { get; set; }

        /// <summary>
        /// <c>LASTID</c>: raise the group's last delivered id, or null.
        /// </summary>
        public StreamId? LastId { get; set; }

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
