namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set a stream's last id and counters (<c>XSETID</c>).
    /// </summary>
    public sealed class StreamSetIdRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// New last id.
        /// </summary>
        public StreamId LastId { get; set; }

        /// <summary>
        /// <c>ENTRIESADDED</c>, or null.
        /// </summary>
        public long? EntriesAdded { get; set; }

        /// <summary>
        /// <c>MAXDELETEDID</c>, or null.
        /// </summary>
        public StreamId? MaxDeletedId { get; set; }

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
