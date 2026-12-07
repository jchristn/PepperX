namespace PepperX.Core.DataTypes
{
    using System;

    /// <summary>
    /// Redis's 52-bit geohash (26 steps per axis, latitude limited to ±85.05112878 as in Web Mercator), the
    /// score a geo member is stored with, plus the standard 11-character base-32 string <c>GEOHASH</c>
    /// returns.
    /// </summary>
    public static class GeoHash
    {
        #region Public-Members

        /// <summary>
        /// Steps per axis (52 bits total).
        /// </summary>
        public static int Step
        {
            get
            {
                return 26;
            }
        }

        /// <summary>
        /// Smallest accepted latitude.
        /// </summary>
        public static double LatMin
        {
            get
            {
                return -85.05112878;
            }
        }

        /// <summary>
        /// Largest accepted latitude.
        /// </summary>
        public static double LatMax
        {
            get
            {
                return 85.05112878;
            }
        }

        /// <summary>
        /// Smallest accepted longitude.
        /// </summary>
        public static double LongMin
        {
            get
            {
                return -180;
            }
        }

        /// <summary>
        /// Largest accepted longitude.
        /// </summary>
        public static double LongMax
        {
            get
            {
                return 180;
            }
        }

        #endregion

        #region Private-Members

        private static readonly string _Alphabet = "0123456789bcdefghjkmnpqrstuvwxyz";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether coordinates are within Redis's accepted range.
        /// </summary>
        /// <param name="longitude">Longitude.</param>
        /// <param name="latitude">Latitude.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValid(double longitude, double latitude)
        {
            return !(longitude > LongMax || longitude < LongMin || latitude > LatMax || latitude < LatMin);
        }

        /// <summary>
        /// Encode coordinates to the 52-bit score (Redis <c>geohashEncodeWGS84</c>).
        /// </summary>
        /// <param name="longitude">Longitude.</param>
        /// <param name="latitude">Latitude.</param>
        /// <param name="bits">Encoded bits.</param>
        /// <returns>False when out of range.</returns>
        public static bool TryEncode(double longitude, double latitude, out ulong bits)
        {
            return TryEncode(LongMin, LongMax, LatMin, LatMax, longitude, latitude, Step, out bits);
        }

        /// <summary>
        /// Encode with explicit ranges (Redis <c>geohashEncode</c>).
        /// </summary>
        /// <param name="longMin">Longitude range minimum.</param>
        /// <param name="longMax">Longitude range maximum.</param>
        /// <param name="latMin">Latitude range minimum.</param>
        /// <param name="latMax">Latitude range maximum.</param>
        /// <param name="longitude">Longitude.</param>
        /// <param name="latitude">Latitude.</param>
        /// <param name="step">Steps per axis.</param>
        /// <param name="bits">Encoded bits.</param>
        /// <returns>False when out of range.</returns>
        public static bool TryEncode(double longMin, double longMax, double latMin, double latMax, double longitude, double latitude, int step, out ulong bits)
        {
            bits = 0;
            if (!IsValid(longitude, latitude)) return false;
            if (latitude < latMin || latitude > latMax || longitude < longMin || longitude > longMax) return false;

            double latOffset = (latitude - latMin) / (latMax - latMin);
            double longOffset = (longitude - longMin) / (longMax - longMin);
            latOffset *= (double)(1UL << step);
            longOffset *= (double)(1UL << step);
            bits = Interleave64((uint)latOffset, (uint)longOffset);
            return true;
        }

        /// <summary>
        /// Decode a score to the center of its cell (Redis <c>geohashDecodeToLongLatWGS84</c>).
        /// </summary>
        /// <param name="bits">Encoded bits.</param>
        /// <param name="longitude">Longitude.</param>
        /// <param name="latitude">Latitude.</param>
        public static void Decode(ulong bits, out double longitude, out double latitude)
        {
            double latMinCell;
            double latMaxCell;
            double longMinCell;
            double longMaxCell;
            DecodeArea(bits, Step, LongMin, LongMax, LatMin, LatMax, out longMinCell, out longMaxCell, out latMinCell, out latMaxCell);

            longitude = (longMinCell + longMaxCell) / 2;
            if (longitude > LongMax) longitude = LongMax;
            if (longitude < LongMin) longitude = LongMin;
            latitude = (latMinCell + latMaxCell) / 2;
            if (latitude > LatMax) latitude = LatMax;
            if (latitude < LatMin) latitude = LatMin;
        }

        /// <summary>
        /// Decode bits to a cell's bounds (Redis <c>geohashDecode</c>).
        /// </summary>
        /// <param name="bits">Encoded bits.</param>
        /// <param name="step">Steps per axis.</param>
        /// <param name="longMin">Longitude range minimum.</param>
        /// <param name="longMax">Longitude range maximum.</param>
        /// <param name="latMin">Latitude range minimum.</param>
        /// <param name="latMax">Latitude range maximum.</param>
        /// <param name="cellLongMin">Cell longitude minimum.</param>
        /// <param name="cellLongMax">Cell longitude maximum.</param>
        /// <param name="cellLatMin">Cell latitude minimum.</param>
        /// <param name="cellLatMax">Cell latitude maximum.</param>
        public static void DecodeArea(ulong bits, int step, double longMin, double longMax, double latMin, double latMax,
            out double cellLongMin, out double cellLongMax, out double cellLatMin, out double cellLatMax)
        {
            ulong sep = Deinterleave64(bits);
            double latScale = latMax - latMin;
            double longScale = longMax - longMin;
            uint ilato = (uint)sep;
            uint ilono = (uint)(sep >> 32);
            double divisor = (double)(1UL << step);
            cellLatMin = latMin + (ilato * 1.0 / divisor) * latScale;
            cellLatMax = latMin + ((ilato + 1.0) * 1.0 / divisor) * latScale;
            cellLongMin = longMin + (ilono * 1.0 / divisor) * longScale;
            cellLongMax = longMin + ((ilono + 1.0) * 1.0 / divisor) * longScale;
        }

        /// <summary>
        /// The 11-character standard geohash string <c>GEOHASH</c> returns for a stored score.
        /// </summary>
        /// <param name="bits">Stored score bits.</param>
        /// <returns>Geohash string.</returns>
        public static string ToStandardString(ulong bits)
        {
            double longitude;
            double latitude;
            Decode(bits, out longitude, out latitude);
            ulong standard;
            TryEncode(-180, 180, -90, 90, longitude, latitude, Step, out standard);

            char[] buf = new char[11];
            for (int i = 0; i < 11; i++)
            {
                int idx = i == 10 ? 0 : (int)((standard >> (52 - ((i + 1) * 5))) & 0x1f);
                buf[i] = _Alphabet[idx];
            }
            return new string(buf);
        }

        /// <summary>
        /// Interleave two 32-bit values (x in even bits, y in odd bits).
        /// </summary>
        /// <param name="xlo">Latitude part.</param>
        /// <param name="ylo">Longitude part.</param>
        /// <returns>Interleaved bits.</returns>
        public static ulong Interleave64(uint xlo, uint ylo)
        {
            ulong x = xlo;
            ulong y = ylo;
            x = (x | (x << 16)) & 0x0000FFFF0000FFFFUL;
            y = (y | (y << 16)) & 0x0000FFFF0000FFFFUL;
            x = (x | (x << 8)) & 0x00FF00FF00FF00FFUL;
            y = (y | (y << 8)) & 0x00FF00FF00FF00FFUL;
            x = (x | (x << 4)) & 0x0F0F0F0F0F0F0F0FUL;
            y = (y | (y << 4)) & 0x0F0F0F0F0F0F0F0FUL;
            x = (x | (x << 2)) & 0x3333333333333333UL;
            y = (y | (y << 2)) & 0x3333333333333333UL;
            x = (x | (x << 1)) & 0x5555555555555555UL;
            y = (y | (y << 1)) & 0x5555555555555555UL;
            return x | (y << 1);
        }

        /// <summary>
        /// Reverse <see cref="Interleave64"/>: latitude part in the low 32 bits, longitude in the high 32.
        /// </summary>
        /// <param name="interleaved">Interleaved bits.</param>
        /// <returns>Separated bits.</returns>
        public static ulong Deinterleave64(ulong interleaved)
        {
            ulong x = interleaved;
            ulong y = interleaved >> 1;
            x = x & 0x5555555555555555UL;
            y = y & 0x5555555555555555UL;
            x = (x | (x >> 1)) & 0x3333333333333333UL;
            y = (y | (y >> 1)) & 0x3333333333333333UL;
            x = (x | (x >> 2)) & 0x0F0F0F0F0F0F0F0FUL;
            y = (y | (y >> 2)) & 0x0F0F0F0F0F0F0F0FUL;
            x = (x | (x >> 4)) & 0x00FF00FF00FF00FFUL;
            y = (y | (y >> 4)) & 0x00FF00FF00FF00FFUL;
            x = (x | (x >> 8)) & 0x0000FFFF0000FFFFUL;
            y = (y | (y >> 8)) & 0x0000FFFF0000FFFFUL;
            x = (x | (x >> 16)) & 0x00000000FFFFFFFFUL;
            y = (y | (y >> 16)) & 0x00000000FFFFFFFFUL;
            return x | (y << 32);
        }

        #endregion
    }
}
