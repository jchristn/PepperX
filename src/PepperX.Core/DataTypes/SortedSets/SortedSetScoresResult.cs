namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One score per requested member, null when missing.
    /// </summary>
    public sealed class SortedSetScoresResult
    {
        #region Public-Members

        /// <summary>
        /// Scores in member order.
        /// </summary>
        public List<double?> Scores { get; set; } = new List<double?>();

        #endregion
    }
}
