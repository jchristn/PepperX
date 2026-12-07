namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Geo search matches in reply order.
    /// </summary>
    public sealed class GeoSearchResult
    {
        #region Public-Members

        /// <summary>
        /// Matches.
        /// </summary>
        public List<GeoSearchItem> Items { get; set; } = new List<GeoSearchItem>();

        #endregion
    }
}
