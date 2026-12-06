namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Add or update members (<c>ZADD</c> with every flag, <c>ZINCRBY</c>). The parser rejects illegal flag
    /// combinations.
    /// </summary>
    public sealed class SortedSetAddRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Members and scores (exactly one with <see cref="Increment"/>).
        /// </summary>
        public List<SortedSetEntry> Entries { get; set; } = new List<SortedSetEntry>();

        /// <summary>
        /// <c>NX</c>.
        /// </summary>
        public bool OnlyIfNew { get; set; }

        /// <summary>
        /// <c>XX</c>.
        /// </summary>
        public bool OnlyIfExists { get; set; }

        /// <summary>
        /// <c>GT</c>.
        /// </summary>
        public bool OnlyIfGreater { get; set; }

        /// <summary>
        /// <c>LT</c>.
        /// </summary>
        public bool OnlyIfLess { get; set; }

        /// <summary>
        /// <c>CH</c>: count changed members, not only added ones.
        /// </summary>
        public bool ReturnChanged { get; set; }

        /// <summary>
        /// <c>INCR</c> (and <c>ZINCRBY</c>): add the score to the current one.
        /// </summary>
        public bool Increment { get; set; }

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
