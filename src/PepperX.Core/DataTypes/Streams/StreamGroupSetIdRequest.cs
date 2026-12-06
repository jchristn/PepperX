namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set a group's last delivered id (<c>XGROUP SETID</c>).
    /// </summary>
    public sealed class StreamGroupSetIdRequest : DataTypeRequest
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
        /// Id or <c>$</c>.
        /// </summary>
        public StreamReadStartKindEnum StartKind { get; set; } = StreamReadStartKindEnum.Id;

        /// <summary>
        /// Id for an explicit start.
        /// </summary>
        public StreamId StartId { get; set; }

        /// <summary>
        /// <c>ENTRIESREAD</c>, or null.
        /// </summary>
        public long? EntriesRead { get; set; }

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
