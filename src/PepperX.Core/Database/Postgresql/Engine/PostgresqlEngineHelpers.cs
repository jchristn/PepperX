namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Small conversions shared by the Durable engine's families: Unix milliseconds to and from UTC times (clamped to
    /// the range .NET and the extents table can hold), Redis type names, and key bytes.
    /// </summary>
    internal static class PostgresqlEngineHelpers
    {
        #region Internal-Members

        /// <summary>
        /// The latest Unix millisecond a <see cref="DateTime"/> can hold (9999-12-31T23:59:59.999Z).
        /// </summary>
        internal const long MaxUnixMs = 253402300799999;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A UTC time from Unix milliseconds, clamped to [1970, 9999]. Redis accepts later expiries; PepperX stores
        /// them as the last representable millisecond (a documented deviation; such keys never expire in practice).
        /// </summary>
        /// <param name="unixMs">Unix milliseconds.</param>
        /// <returns>UTC time.</returns>
        internal static DateTime FromUnixMs(long unixMs)
        {
            if (unixMs < 0) unixMs = 0;
            if (unixMs > MaxUnixMs) unixMs = MaxUnixMs;
            return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime;
        }

        /// <summary>
        /// Unix milliseconds of a UTC time.
        /// </summary>
        /// <param name="utc">Time.</param>
        /// <returns>Unix milliseconds.</returns>
        internal static long ToUnixMs(DateTime utc)
        {
            return new DateTimeOffset(Converters.AsUtc(utc)).ToUnixTimeMilliseconds();
        }

        /// <summary>
        /// The name Redis <c>TYPE</c> reports for a value type.
        /// </summary>
        /// <param name="type">Type.</param>
        /// <returns>Name.</returns>
        internal static string RedisTypeName(ValueTypeEnum type)
        {
            switch (type)
            {
                case ValueTypeEnum.String: return "string";
                case ValueTypeEnum.Hash: return "hash";
                case ValueTypeEnum.List: return "list";
                case ValueTypeEnum.Set: return "set";
                case ValueTypeEnum.SortedSet: return "zset";
                case ValueTypeEnum.Stream: return "stream";
                case ValueTypeEnum.Json: return "ReJSON-RL";
                case ValueTypeEnum.BloomFilter: return "MBbloom--";
                case ValueTypeEnum.CuckooFilter: return "MBbloomCF";
                case ValueTypeEnum.CountMinSketch: return "CMSk-TYPE";
                case ValueTypeEnum.TopK: return "TopK-TYPE";
                case ValueTypeEnum.TDigest: return "TDIS-TYPE";
                case ValueTypeEnum.TimeSeries: return "TSDB-TYPE";
                case ValueTypeEnum.VectorSet: return "vectorset";
                default: return "none";
            }
        }

        /// <summary>
        /// The bytes of a key string (<see cref="RedisKeyCodec"/>; patterns match these bytes).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Bytes.</returns>
        internal static byte[] KeyBytes(string key)
        {
            return RedisKeyCodec.Encode(key);
        }

        /// <summary>
        /// A key from bytes produced by a pattern substitution (SORT BY and GET).
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Key.</returns>
        internal static string KeyFromBytes(byte[] bytes)
        {
            return RedisKeyCodec.Decode(bytes);
        }

        #endregion
    }
}
