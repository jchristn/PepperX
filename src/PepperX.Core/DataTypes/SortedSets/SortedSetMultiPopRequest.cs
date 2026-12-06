namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Pop from the first non-empty sorted set (<c>ZMPOP</c>; the try step of <c>BZPOPMIN</c>, <c>BZPOPMAX</c>,
    /// and <c>BZMPOP</c>).
    /// </summary>
    public sealed class SortedSetMultiPopRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Keys in order.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        /// <summary>
        /// Which end.
        /// </summary>
        public SortedSetEndEnum End { get; set; } = SortedSetEndEnum.Min;

        /// <summary>
        /// Count, at least 1.
        /// </summary>
        public long Count { get; set; } = 1;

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
