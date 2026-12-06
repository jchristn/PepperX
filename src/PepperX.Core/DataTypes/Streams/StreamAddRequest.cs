namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Append an entry (<c>XADD</c>), creating the stream unless <see cref="NoMakeStream"/>.
    /// </summary>
    public sealed class StreamAddRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// <c>NOMKSTREAM</c>.
        /// </summary>
        public bool NoMakeStream { get; set; }

        /// <summary>
        /// Reference policy for trimmed entries.
        /// </summary>
        public StreamReferencePolicyEnum Policy { get; set; } = StreamReferencePolicyEnum.KeepRef;

        /// <summary>
        /// Trimming after the add, or null.
        /// </summary>
        public StreamTrimSpec? Trim { get; set; }

        /// <summary>
        /// How the id is chosen.
        /// </summary>
        public StreamIdModeEnum IdMode { get; set; } = StreamIdModeEnum.Auto;

        /// <summary>
        /// The explicit id, or for <see cref="StreamIdModeEnum.AutoSequence"/> the milliseconds part in
        /// <see cref="StreamId.Ms"/>.
        /// </summary>
        public StreamId Id { get; set; }

        /// <summary>
        /// Field, value pairs flattened (an even count, at least 2).
        /// </summary>
        public List<byte[]> Fields { get; set; } = new List<byte[]>();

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
