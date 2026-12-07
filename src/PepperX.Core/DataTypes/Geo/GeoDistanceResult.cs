namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A distance in the requested unit, or null when a member is missing.
    /// </summary>
    public sealed class GeoDistanceResult
    {
        #region Public-Members

        /// <summary>
        /// Distance (the mapper formats it with four decimals).
        /// </summary>
        public double? Distance { get; set; }

        #endregion
    }
}
