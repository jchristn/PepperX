namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Union, intersection, or difference of sorted sets and plain sets (score 1) (<c>ZUNION</c>, <c>ZINTER</c>,
    /// <c>ZDIFF</c>).
    /// </summary>
    public sealed class SortedSetCombineRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Operation.
        /// </summary>
        public SetOperationEnum Operation { get; set; } = SetOperationEnum.Union;

        /// <summary>
        /// Input keys.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        /// <summary>
        /// One weight per key (<c>WEIGHTS</c>), or empty for all 1.
        /// </summary>
        public List<double> Weights { get; set; } = new List<double>();

        /// <summary>
        /// Aggregate (<c>AGGREGATE</c>).
        /// </summary>
        public SortedSetAggregateEnum Aggregate { get; set; } = SortedSetAggregateEnum.Sum;

        /// <summary>
        /// Return scores.
        /// </summary>
        public bool WithScores { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.AddRange(Keys);
            return keys;
        }

        #endregion
    }
}
