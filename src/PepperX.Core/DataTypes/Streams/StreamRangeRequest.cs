namespace PepperX.Core.DataTypes.Streams
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Entries between two inclusive ids (<c>XRANGE</c>, <c>XREVRANGE</c>). Exclusive <c>(</c> bounds are turned
    /// into inclusive ones by the parser.
    /// </summary>
    public sealed class StreamRangeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Lowest id.
        /// </summary>
        public StreamId Start { get; set; }

        /// <summary>
        /// Highest id.
        /// </summary>
        public StreamId End { get; set; }

        /// <summary>
        /// Entries at most, or null for all.
        /// </summary>
        public long? Count { get; set; }

        /// <summary>
        /// Highest first (<c>XREVRANGE</c>).
        /// </summary>
        public bool Reverse { get; set; }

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
