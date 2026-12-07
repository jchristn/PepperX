namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One field's expiry state.
    /// </summary>
    public sealed class HashFieldExpiry
    {
        #region Public-Members

        /// <summary>
        /// Whether the field exists.
        /// </summary>
        public bool Exists { get; set; }

        /// <summary>
        /// Field expiry in Unix milliseconds, or null for none.
        /// </summary>
        public long? ExpiresUnixMs { get; set; }

        #endregion
    }
}
