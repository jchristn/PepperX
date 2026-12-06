namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A geo search returning members (<c>GEOSEARCH</c>, <c>GEORADIUS</c>, <c>GEORADIUSBYMEMBER</c>, and their
    /// <c>_RO</c> forms).
    /// </summary>
    public sealed class GeoSearchRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The search.
        /// </summary>
        public GeoSearchQuery Query { get; set; } = new GeoSearchQuery();

        /// <summary>
        /// <c>WITHCOORD</c>.
        /// </summary>
        public bool WithCoordinates { get; set; }

        /// <summary>
        /// <c>WITHDIST</c>.
        /// </summary>
        public bool WithDistance { get; set; }

        /// <summary>
        /// <c>WITHHASH</c>.
        /// </summary>
        public bool WithHash { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
