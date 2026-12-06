namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A member's rank (<c>ZRANK</c>, <c>ZREVRANK</c>).
    /// </summary>
    public sealed class SortedSetRankRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Member.
        /// </summary>
        public byte[] Member { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Rank from the highest score.
        /// </summary>
        public bool Reverse { get; set; }

        /// <summary>
        /// Return the score too (<c>WITHSCORE</c>).
        /// </summary>
        public bool WithScore { get; set; }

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
