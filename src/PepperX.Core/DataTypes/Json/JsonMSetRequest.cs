namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.MSET key path value [key path value ...]</c>: validated as a whole, then applied in order (D33).
    /// </summary>
    public sealed class JsonMSetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Triplets in argument order.
        /// </summary>
        public List<JsonMSetEntry> Entries { get; set; } = new List<JsonMSetEntry>();

        /// <summary>
        /// The key of a trailing incomplete triplet, or null. RedisJSON validates the complete triplets, opens this
        /// key (a key of another type fails first) and then fails with the wrong-arity error.
        /// </summary>
        public string? TailKey { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            foreach (JsonMSetEntry e in Entries) keys.Add(e.Key);
            if (TailKey != null) keys.Add(TailKey);
            return keys;
        }

        #endregion
    }
}
