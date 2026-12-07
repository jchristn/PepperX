namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of an add.
    /// </summary>
    public sealed class SortedSetAddResult
    {
        #region Public-Members

        /// <summary>
        /// Members added (or added and changed with <c>CH</c>).
        /// </summary>
        public long Count { get; set; }

        /// <summary>
        /// With <c>INCR</c>: the new score, or null when a condition prevented the update (replied as nil).
        /// </summary>
        public double? Score { get; set; }

        #endregion
    }
}
