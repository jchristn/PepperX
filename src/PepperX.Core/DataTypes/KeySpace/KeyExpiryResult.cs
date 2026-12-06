namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A key's expiry, from which the reply mappers compute <c>TTL</c> (rounded seconds), <c>PTTL</c>,
    /// <c>EXPIRETIME</c>, and <c>PEXPIRETIME</c>, including -2 (missing) and -1 (no expiry).
    /// </summary>
    public sealed class KeyExpiryResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the key exists.
        /// </summary>
        public bool Exists { get; set; }

        /// <summary>
        /// Expiry as Unix milliseconds, or null for none.
        /// </summary>
        public long? ExpiresUnixMs { get; set; }

        /// <summary>
        /// The engine's now (Unix milliseconds) used for the answer.
        /// </summary>
        public long NowUnixMs { get; set; }

        #endregion
    }
}
