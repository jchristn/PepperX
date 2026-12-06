namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Per-item integer results, possibly with error items (<c>BF.MADD</c>, <c>CF.INSERT</c>, <c>CMS.INCRBY</c>,
    /// <c>TDIGEST.RANK</c>, and the rest). Booleans are 0 and 1; the reply mappers choose RESP3 booleans where Redis does.
    /// </summary>
    public sealed class SketchItemsResult
    {
        #region Public-Members

        /// <summary>
        /// Values, one per item.
        /// </summary>
        public List<long> Values { get; set; } = new List<long>();

        /// <summary>
        /// Per-item error text (null for a value), same length as <see cref="Values"/>.
        /// </summary>
        public List<string?> Errors { get; set; } = new List<string?>();

        #endregion
    }
}
