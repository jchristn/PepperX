namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;

    /// <summary>
    /// Maps the Redis 8 types between their PepperX envelopes and the module values Redis 8.12.1 writes in a
    /// <c>DUMP</c> payload (module id, encoding version, annotated items, EOF). Each type has its own codec:
    /// <see cref="RdbJsonModuleCodec"/>, <see cref="RdbSketchModuleCodec"/> (Bloom, Cuckoo, Count-min, Top-K,
    /// t-digest), <see cref="RdbTimeSeriesModuleCodec"/>, and <see cref="RdbVectorSetModuleCodec"/>.
    /// </summary>
    public static class RdbModuleCodec
    {
        #region Public-Methods

        /// <summary>
        /// Whether a value type is stored as a module value.
        /// </summary>
        /// <param name="type">Value type.</param>
        /// <returns>True for JSON, the probabilistic types, time series, and vector sets.</returns>
        public static bool IsModuleType(ValueTypeEnum type)
        {
            switch (type)
            {
                case ValueTypeEnum.Json:
                case ValueTypeEnum.BloomFilter:
                case ValueTypeEnum.CuckooFilter:
                case ValueTypeEnum.CountMinSketch:
                case ValueTypeEnum.TopK:
                case ValueTypeEnum.TDigest:
                case ValueTypeEnum.TimeSeries:
                case ValueTypeEnum.VectorSet:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Encode a Redis 8 type's envelope as the module value Redis writes for the same value.
        /// </summary>
        /// <param name="envelope">Complete envelope.</param>
        /// <param name="keyName">The key being dumped (time series record it).</param>
        /// <returns>Module value.</returns>
        /// <exception cref="ArgumentException">The envelope is not a Redis 8 type.</exception>
        public static RdbModuleValue Encode(ValueEnvelope envelope, string keyName)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            switch (envelope)
            {
                case JsonEnvelope j:
                    return RdbJsonModuleCodec.Encode(j);
                case SketchEnvelope k:
                    return RdbSketchModuleCodec.Encode(k);
                case TimeSeriesEnvelope t:
                    return RdbTimeSeriesModuleCodec.Encode(t, keyName ?? String.Empty);
                case VectorSetEnvelope v:
                    return RdbVectorSetModuleCodec.Encode(v);
                default:
                    throw new ArgumentException("A " + envelope.ValueType + " envelope is not a module value.", nameof(envelope));
            }
        }

        /// <summary>
        /// Decode a module value into its type's envelope.
        /// </summary>
        /// <param name="module">Module value.</param>
        /// <returns>Envelope.</returns>
        /// <exception cref="RdbFormatException">The value does not load (Redis replies <c>ERR Bad data format</c>).</exception>
        public static ValueEnvelope Decode(RdbModuleValue module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            switch (module.TypeName)
            {
                case "ReJSON-RL":
                    return RdbJsonModuleCodec.Decode(module);
                case "MBbloom--":
                case "MBbloomCF":
                case "CMSk-TYPE":
                case "TopK-TYPE":
                case "TDIS-TYPE":
                    return RdbSketchModuleCodec.Decode(module);
                case "TSDB-TYPE":
                    return RdbTimeSeriesModuleCodec.Decode(module);
                case "vectorset":
                    return RdbVectorSetModuleCodec.Decode(module);
                default:
                    throw new RdbFormatException("Unknown module type '" + module.TypeName + "'.");
            }
        }

        #endregion
    }
}
