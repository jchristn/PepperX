namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A member and its coordinates, for <c>GEOADD</c>.
    /// </summary>
    public sealed class GeoPoint
    {
        #region Public-Members

        /// <summary>
        /// Member.
        /// </summary>
        public byte[] Member { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Longitude (validated by the parser per <see cref="GeoHash.IsValid"/>).
        /// </summary>
        public double Longitude { get; set; }

        /// <summary>
        /// Latitude.
        /// </summary>
        public double Latitude { get; set; }

        #endregion
    }
}
