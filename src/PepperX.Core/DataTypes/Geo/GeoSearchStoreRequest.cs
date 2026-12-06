namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A geo search stored as a sorted set (<c>GEOSEARCHSTORE</c>, <c>GEORADIUS* STORE|STOREDIST</c>). An empty
    /// result deletes the destination.
    /// </summary>
    public sealed class GeoSearchStoreRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Destination key.
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// Source key.
        /// </summary>
        public string Source { get; set; } = String.Empty;

        /// <summary>
        /// The search.
        /// </summary>
        public GeoSearchQuery Query { get; set; } = new GeoSearchQuery();

        /// <summary>
        /// Store distances as scores (<c>STOREDIST</c>) instead of geohashes.
        /// </summary>
        public bool StoreDistance { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(Destination);
            keys.Add(Source);
            return keys;
        }

        #endregion
    }
}
