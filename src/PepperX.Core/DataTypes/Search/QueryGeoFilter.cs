namespace PepperX.Core.DataTypes.Search
{
    using System;

    /// <summary>
    /// A geo radius on one field (<c>GeoFilter</c>): from a query (<c>@f:[lon lat radius unit]</c>) or from
    /// <c>FT.SEARCH ... GEOFILTER</c>.
    /// </summary>
    public sealed class QueryGeoFilter
    {
        #region Public-Members

        /// <summary>
        /// Field name.
        /// </summary>
        public string FieldName { get; set; } = String.Empty;

        /// <summary>
        /// The field's schema position, or -1 when unknown.
        /// </summary>
        public int FieldIndex { get; set; } = -1;

        /// <summary>
        /// Longitude.
        /// </summary>
        public double Longitude { get; set; } = 0;

        /// <summary>
        /// Latitude.
        /// </summary>
        public double Latitude { get; set; } = 0;

        /// <summary>
        /// Radius in <see cref="Unit"/>.
        /// </summary>
        public double Radius { get; set; } = 0;

        /// <summary>
        /// Unit as RediSearch prints it (<c>m</c>, <c>km</c>, <c>mi</c>, <c>ft</c>).
        /// </summary>
        public string Unit { get; set; } = "km";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The radius in meters.
        /// </summary>
        /// <returns>Meters.</returns>
        public double RadiusMeters()
        {
            switch (Unit)
            {
                case "km": return Radius * 1000.0;
                case "mi": return Radius * 1609.34;
                case "ft": return Radius * 0.3048;
                default: return Radius;
            }
        }

        #endregion
    }
}
