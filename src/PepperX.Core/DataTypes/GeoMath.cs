namespace PepperX.Core.DataTypes
{
    using System;

    /// <summary>
    /// Redis's geospatial distance math: haversine on a sphere with Redis's earth radius, and its unit
    /// conversions.
    /// </summary>
    public static class GeoMath
    {
        #region Public-Members

        /// <summary>
        /// The earth radius Redis uses, in meters.
        /// </summary>
        public static double EarthRadiusMeters
        {
            get
            {
                return 6372797.560856;
            }
        }

        #endregion

        #region Private-Members

        private static readonly double _DegToRad = Math.PI / 180.0;

        // glibc's libm is what Redis computes with; elsewhere (Apple's libm, musl) the platform functions can differ
        // from it in the last place, and the correctly rounded functions agree with glibc far more often.
        private static readonly bool _PlatformIsGlibc = System.OperatingSystem.IsLinux()
            && System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier.IndexOf("musl", StringComparison.OrdinalIgnoreCase) < 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Distance in meters between two points (Redis <c>geohashGetDistance</c>).
        /// </summary>
        /// <param name="lon1">First longitude.</param>
        /// <param name="lat1">First latitude.</param>
        /// <param name="lon2">Second longitude.</param>
        /// <param name="lat2">Second latitude.</param>
        /// <returns>Meters.</returns>
        public static double Distance(double lon1, double lat1, double lon2, double lat2)
        {
            return Distance(lon1, lat1, Double.NaN, lon2, lat2);
        }

        /// <summary>
        /// <see cref="Distance(double, double, double, double)"/> with the first point's <c>cos(latitude)</c> already
        /// computed (<see cref="CosLatitude"/>), for many distances from one centre. The result is bit-identical.
        /// </summary>
        /// <param name="lon1">First longitude.</param>
        /// <param name="lat1">First latitude.</param>
        /// <param name="cosLat1"><see cref="CosLatitude"/> of <paramref name="lat1"/>, or NaN to compute it.</param>
        /// <param name="lon2">Second longitude.</param>
        /// <param name="lat2">Second latitude.</param>
        /// <returns>Meters.</returns>
        internal static double Distance(double lon1, double lat1, double cosLat1, double lon2, double lat2)
        {
            double lon1r = lon1 * _DegToRad;
            double lon2r = lon2 * _DegToRad;
            double v = Sin((lon2r - lon1r) / 2);
            if (v == 0.0) return LatitudeDistance(lat1, lat2);
            double lat1r = lat1 * _DegToRad;
            double lat2r = lat2 * _DegToRad;
            double u = Sin((lat2r - lat1r) / 2);
            double c1 = Double.IsNaN(cosLat1) ? Cos(lat1r) : cosLat1;
            double a = u * u + c1 * Cos(lat2r) * v * v;
            return 2.0 * EarthRadiusMeters * Asin(Math.Sqrt(a));
        }

        /// <summary>
        /// The <c>cos(latitude)</c> term <see cref="Distance(double, double, double, double, double)"/> uses.
        /// </summary>
        /// <param name="latitude">Latitude in degrees.</param>
        /// <returns>Cosine.</returns>
        internal static double CosLatitude(double latitude)
        {
            return Cos(latitude * _DegToRad);
        }

        /// <summary>
        /// True when <see cref="Distance(double, double, double, double)"/> uses the platform's math functions, which already round as glibc does.
        /// </summary>
        internal static bool UsesPlatformMath
        {
            get
            {
                return _PlatformIsGlibc;
            }
        }

        /// <summary>
        /// <see cref="Distance(double, double, double, double)"/> with the platform's math functions: within a few units in the last place of the
        /// glibc-rounded result, and much faster than the rounded series where the platform is not glibc.
        /// </summary>
        /// <param name="lon1">First longitude.</param>
        /// <param name="lat1">First latitude.</param>
        /// <param name="lon2">Second longitude.</param>
        /// <param name="lat2">Second latitude.</param>
        /// <returns>Meters.</returns>
        internal static double ApproximateDistance(double lon1, double lat1, double lon2, double lat2)
        {
            double v = Math.Sin((lon2 * _DegToRad - lon1 * _DegToRad) / 2);
            double u = Math.Sin((lat2 * _DegToRad - lat1 * _DegToRad) / 2);
            double a = u * u + Math.Cos(lat1 * _DegToRad) * Math.Cos(lat2 * _DegToRad) * v * v;
            return 2.0 * EarthRadiusMeters * Math.Asin(Math.Sqrt(a));
        }

        internal static double Sin(double x)
        {
            return _PlatformIsGlibc ? Math.Sin(x) : RoundedMath.Sin(x);
        }

        internal static double Cos(double x)
        {
            return _PlatformIsGlibc ? Math.Cos(x) : RoundedMath.Cos(x);
        }

        internal static double Asin(double x)
        {
            return _PlatformIsGlibc ? Math.Asin(x) : RoundedMath.Asin(x);
        }

        /// <summary>
        /// Distance along a meridian (Redis <c>geohashGetLatDistance</c>).
        /// </summary>
        /// <param name="lat1">First latitude.</param>
        /// <param name="lat2">Second latitude.</param>
        /// <returns>Meters.</returns>
        public static double LatitudeDistance(double lat1, double lat2)
        {
            return EarthRadiusMeters * Math.Abs(lat2 * _DegToRad - lat1 * _DegToRad);
        }

        /// <summary>
        /// Meters per unit for Redis's unit names (<c>m</c>, <c>km</c>, <c>ft</c>, <c>mi</c>), case-insensitive.
        /// </summary>
        /// <param name="unit">Unit name.</param>
        /// <param name="metersPerUnit">Conversion factor.</param>
        /// <returns>False for an unknown unit (Redis replies <c>ERR unsupported unit provided. please use M, KM, FT, MI</c>).</returns>
        public static bool TryGetUnit(string unit, out double metersPerUnit)
        {
            metersPerUnit = 0;
            if (unit == null) return false;
            switch (unit.ToLowerInvariant())
            {
                case "m": metersPerUnit = 1; return true;
                case "km": metersPerUnit = 1000; return true;
                case "ft": metersPerUnit = 0.3048; return true;
                case "mi": metersPerUnit = 1609.34; return true;
                default: return false;
            }
        }

        /// <summary>
        /// Format a distance the way GEODIST and WITHDIST do (four decimals).
        /// </summary>
        /// <param name="distance">Distance in the requested unit.</param>
        /// <returns>Text.</returns>
        public static string FormatDistance(double distance)
        {
            return distance.ToString("F4", System.Globalization.CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
