namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Matching positions (indexes from the head).
    /// </summary>
    public sealed class ListPositionResult
    {
        #region Public-Members

        /// <summary>
        /// Positions in match order.
        /// </summary>
        public List<long> Positions { get; set; } = new List<long>();

        #endregion
    }
}
