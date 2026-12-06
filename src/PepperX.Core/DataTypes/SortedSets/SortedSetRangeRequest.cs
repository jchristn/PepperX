namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Read a range (<c>ZRANGE</c>, <c>ZREVRANGE</c>, <c>ZRANGEBYSCORE</c>, <c>ZREVRANGEBYSCORE</c>,
    /// <c>ZRANGEBYLEX</c>, <c>ZREVRANGEBYLEX</c>).
    /// </summary>
    public sealed class SortedSetRangeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The range.
        /// </summary>
        public SortedSetRangeQuery Query { get; set; } = new SortedSetRangeQuery();

        /// <summary>
        /// Return scores (<c>WITHSCORES</c>).
        /// </summary>
        public bool WithScores { get; set; }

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
