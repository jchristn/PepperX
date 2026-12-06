namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The XXH3 digest of a string (<c>DIGEST</c>, Redis 8.4).
    /// </summary>
    public sealed class StringDigestResult
    {
        #region Public-Members

        /// <summary>
        /// 16 lowercase hex characters, or null when the key is missing.
        /// </summary>
        public string? Digest { get; set; }

        #endregion
    }
}
