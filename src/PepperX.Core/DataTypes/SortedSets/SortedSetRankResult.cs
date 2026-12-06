namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A rank and score.
    /// </summary>
    public sealed class SortedSetRankResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the member exists.
        /// </summary>
        public bool Found { get; set; }

        /// <summary>
        /// 0-based rank.
        /// </summary>
        public long Rank { get; set; }

        /// <summary>
        /// Score.
        /// </summary>
        public double Score { get; set; }

        #endregion
    }
}
