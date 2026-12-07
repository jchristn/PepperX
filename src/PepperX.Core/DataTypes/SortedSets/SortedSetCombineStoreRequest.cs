namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Combine sorted sets into a destination, replacing any type; an empty result deletes it
    /// (<c>ZUNIONSTORE</c>, <c>ZINTERSTORE</c>, <c>ZDIFFSTORE</c>).
    /// </summary>
    public sealed class SortedSetCombineStoreRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Operation.
        /// </summary>
        public SetOperationEnum Operation { get; set; } = SetOperationEnum.Union;

        /// <summary>
        /// Destination key.
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// Input keys.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        /// <summary>
        /// Weights, or empty.
        /// </summary>
        public List<double> Weights { get; set; } = new List<double>();

        /// <summary>
        /// Aggregate.
        /// </summary>
        public SortedSetAggregateEnum Aggregate { get; set; } = SortedSetAggregateEnum.Sum;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(Destination);
            keys.AddRange(Keys);
            return keys;
        }

        #endregion
    }
}
