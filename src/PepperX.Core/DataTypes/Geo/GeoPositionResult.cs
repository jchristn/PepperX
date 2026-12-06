namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Positions, null for a missing member.
    /// </summary>
    public sealed class GeoPositionResult
    {
        #region Public-Members

        /// <summary>
        /// Positions in member order.
        /// </summary>
        public List<GeoCoordinate?> Positions { get; set; } = new List<GeoCoordinate?>();

        #endregion
    }
}
