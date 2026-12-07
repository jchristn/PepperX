namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Field expiries, from which the mappers compute <c>HTTL</c>, <c>HPTTL</c>, <c>HEXPIRETIME</c>, and
    /// <c>HPEXPIRETIME</c> (-2 missing, -1 no expiry).
    /// </summary>
    public sealed class HashFieldExpiryResult
    {
        #region Public-Members

        /// <summary>
        /// One state per requested field (all missing when the key is).
        /// </summary>
        public List<HashFieldExpiry> Fields { get; set; } = new List<HashFieldExpiry>();

        /// <summary>
        /// The engine's now.
        /// </summary>
        public long NowUnixMs { get; set; }

        #endregion
    }
}
