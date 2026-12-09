namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One geo search match.
    /// </summary>
    public sealed class GeoSearchItem
    {
        #region Public-Members

        /// <summary>
        /// True while <see cref="Distance"/> is the platform-math approximation, not yet the exact (glibc-rounded)
        /// distance; <c>GeoSearch.Run</c> makes every returned item exact.
        /// </summary>
        internal bool Approximate { get; set; } = false;

        /// <summary>
        /// Member.
        /// </summary>
        public byte[] Member { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Distance from the centre in the query unit.
        /// </summary>
        public double Distance { get; set; }

        /// <summary>
        /// 52-bit geohash score.
        /// </summary>
        public long Hash { get; set; }

        /// <summary>
        /// The member's sorted-set score as stored (what a store without <c>STOREDIST</c> writes).
        /// </summary>
        public double Score { get; set; }

        /// <summary>
        /// Decoded longitude.
        /// </summary>
        public double Longitude { get; set; }

        /// <summary>
        /// Decoded latitude.
        /// </summary>
        public double Latitude { get; set; }

        #endregion
    }
}
