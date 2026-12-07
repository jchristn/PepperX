namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Cardinality of an intersection (<c>ZINTERCARD</c>).
    /// </summary>
    public sealed class SortedSetIntersectCardinalityRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Keys.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        /// <summary>
        /// Stop at this value (0 means no limit).
        /// </summary>
        public long Limit { get; set; }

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
