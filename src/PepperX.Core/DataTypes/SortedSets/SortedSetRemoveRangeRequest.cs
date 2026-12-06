namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Remove a range (<c>ZREMRANGEBYRANK</c>, <c>ZREMRANGEBYSCORE</c>, <c>ZREMRANGEBYLEX</c>).
    /// <see cref="SortedSetRangeQuery.Reverse"/>, <c>Offset</c>, and <c>Count</c> are unused.
    /// </summary>
    public sealed class SortedSetRemoveRangeRequest : DataTypeRequest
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
