namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A value as a <c>DUMP</c> payload carries it, in PepperX's neutral form so both engines can store and produce it:
    /// a string's bytes, a structured value's <see cref="ValueEnvelope"/> (the same envelope the snapshot codec and the
    /// JSON envelope use, with members in the order the payload held them), and what the RDB keeps beyond the
    /// envelope (set-member expiries, stream consumer times, <c>XNACK</c> state, and idempotent-producer state).
    /// Module values (the Redis 8 types) are kept in their annotated item form until their libraries map them.
    /// </summary>
    public sealed class RdbValue
    {
        #region Public-Members

        /// <summary>
        /// The value's type.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// The RDB type byte the value was decoded from (informational; encoding chooses Redis's encoding for the
        /// value's size).
        /// </summary>
        public RdbObjectTypeEnum RdbType { get; set; } = RdbObjectTypeEnum.String;

        /// <summary>
        /// A string's bytes (strings, bitmaps, and HyperLogLogs).
        /// </summary>
        public byte[]? StringValue { get; set; } = null;

        /// <summary>
        /// A hash, list, set, sorted set, or stream.
        /// </summary>
        public ValueEnvelope? Envelope { get; set; } = null;

        /// <summary>
        /// Expiries of set members that have one.
        /// </summary>
        public List<RdbSetMemberExpiry> SetMemberExpiries { get; set; } = new List<RdbSetMemberExpiry>();

        /// <summary>
        /// Stream state beyond the envelope, or null for Redis's defaults.
        /// </summary>
        public RdbStreamMetadata? Stream { get; set; } = null;

        /// <summary>
        /// A module value (JSON, Bloom, Cuckoo, count-min sketch, Top-K, t-digest, time series, vector set).
        /// </summary>
        public RdbModuleValue? Module { get; set; } = null;

        /// <summary>
        /// The key the value is dumped from. Only the time series module value records it (RedisTimeSeries writes the
        /// series key name first); it is ignored on load, where the value takes the key <c>RESTORE</c> names.
        /// </summary>
        public string KeyName { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A string value.
        /// </summary>
        /// <param name="value">Bytes.</param>
        /// <returns>Value.</returns>
        public static RdbValue FromString(byte[] value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            return new RdbValue { ValueType = ValueTypeEnum.String, RdbType = RdbObjectTypeEnum.String, StringValue = value };
        }

        /// <summary>
        /// A structured value from its envelope.
        /// </summary>
        /// <param name="envelope">Complete value (all members).</param>
        /// <param name="stream">Stream state beyond the envelope, or null.</param>
        /// <param name="setMemberExpiries">Set member expiries, or null.</param>
        /// <returns>Value.</returns>
        public static RdbValue FromEnvelope(ValueEnvelope envelope, RdbStreamMetadata? stream = null, List<RdbSetMemberExpiry>? setMemberExpiries = null)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            RdbValue v = new RdbValue { ValueType = envelope.ValueType, Envelope = envelope, Stream = stream };
            if (setMemberExpiries != null) v.SetMemberExpiries = setMemberExpiries;
            return v;
        }

        /// <summary>
        /// A module value.
        /// </summary>
        /// <param name="module">Module value.</param>
        /// <returns>Value.</returns>
        /// <exception cref="ArgumentException">An unknown module type name.</exception>
        public static RdbValue FromModule(RdbModuleValue module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            ValueTypeEnum type;
            if (!TryGetModuleValueType(module.TypeName, out type)) throw new ArgumentException("Unknown module type '" + module.TypeName + "'.", nameof(module));
            return new RdbValue { ValueType = type, RdbType = RdbObjectTypeEnum.Module2, Module = module };
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The PepperX value type of a Redis module type name (<c>ReJSON-RL</c> and the rest, D3).
        /// </summary>
        /// <param name="typeName">Module type name.</param>
        /// <param name="type">Value type.</param>
        /// <returns>True when the module type is one of the Redis 8 types.</returns>
        public static bool TryGetModuleValueType(string typeName, out ValueTypeEnum type)
        {
            switch (typeName)
            {
                case "ReJSON-RL": type = ValueTypeEnum.Json; return true;
                case "MBbloom--": type = ValueTypeEnum.BloomFilter; return true;
                case "MBbloomCF": type = ValueTypeEnum.CuckooFilter; return true;
                case "CMSk-TYPE": type = ValueTypeEnum.CountMinSketch; return true;
                case "TopK-TYPE": type = ValueTypeEnum.TopK; return true;
                case "TDIS-TYPE": type = ValueTypeEnum.TDigest; return true;
                case "TSDB-TYPE": type = ValueTypeEnum.TimeSeries; return true;
                case "vectorset": type = ValueTypeEnum.VectorSet; return true;
                default: type = ValueTypeEnum.String; return false;
            }
        }

        /// <summary>
        /// The expiry of a set member, or null.
        /// </summary>
        /// <param name="member">Member bytes.</param>
        /// <returns>Unix milliseconds, or null.</returns>
        public long? GetSetMemberExpiry(byte[] member)
        {
            if (member == null) throw new ArgumentNullException(nameof(member));
            foreach (RdbSetMemberExpiry e in SetMemberExpiries)
            {
                if (e.Member.AsSpan().SequenceEqual(member)) return e.ExpiresUnixMs;
            }
            return null;
        }

        #endregion
    }
}
