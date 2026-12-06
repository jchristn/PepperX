namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The answer to an <c>OBJECT</c> subcommand.
    /// </summary>
    public sealed class KeyObjectResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the key exists (the reply is nil when not).
        /// </summary>
        public bool Exists { get; set; }

        /// <summary>
        /// Redis encoding name for <c>ENCODING</c> (<c>embstr</c>, <c>int</c>, <c>raw</c>, <c>listpack</c>,
        /// <c>hashtable</c>, <c>quicklist</c>, <c>intset</c>, <c>btree</c> (Redis 8.12 sorted sets), <c>stream</c>), by Redis's
        /// thresholds.
        /// </summary>
        public string? Encoding { get; set; }

        /// <summary>
        /// Value for <c>FREQ</c> (LFU counter), <c>IDLETIME</c> (seconds), or <c>REFCOUNT</c>.
        /// </summary>
        public long Value { get; set; }

        #endregion
    }
}
