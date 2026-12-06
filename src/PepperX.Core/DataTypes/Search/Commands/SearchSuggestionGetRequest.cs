namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>FT.SUGGET key prefix [FUZZY] [WITHSCORES] [WITHPAYLOADS] [MAX n] [TRIM] [OPTIMIZE]</c>.
    /// </summary>
    public sealed class SearchSuggestionGetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Suggestion dictionary key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Prefix to complete.
        /// </summary>
        public byte[] Prefix { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// <c>FUZZY</c>: Levenshtein distance 1.
        /// </summary>
        public bool Fuzzy { get; set; } = false;

        /// <summary>
        /// <c>WITHSCORES</c>.
        /// </summary>
        public bool WithScores { get; set; } = false;

        /// <summary>
        /// <c>WITHPAYLOADS</c>.
        /// </summary>
        public bool WithPayloads { get; set; } = false;

        /// <summary>
        /// <c>TRIM</c> (undocumented).
        /// </summary>
        public bool Trim { get; set; } = false;

        /// <summary>
        /// <c>OPTIMIZE</c> (undocumented).
        /// </summary>
        public bool Optimize { get; set; } = false;

        /// <summary>
        /// <c>MAX</c>, default 5.
        /// </summary>
        public long Max { get; set; } = 5;

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
