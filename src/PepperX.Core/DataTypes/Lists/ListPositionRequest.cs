namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Positions of an element (<c>LPOS</c>).
    /// </summary>
    public sealed class ListPositionRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Element.
        /// </summary>
        public byte[] Element { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Which match to start from (<c>RANK</c>; negative searches from the tail; never 0).
        /// </summary>
        public long Rank { get; set; } = 1;

        /// <summary>
        /// Matches to return (<c>COUNT</c>; 0 means all), or null for one position replied as an integer or nil.
        /// </summary>
        public long? Count { get; set; }

        /// <summary>
        /// Elements to compare at most (<c>MAXLEN</c>; 0 means all).
        /// </summary>
        public long MaxLength { get; set; }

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
