namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A key's identity and change counter, for <c>WATCH</c> (D10) and the REST <c>Watch</c> list. Two reads are
    /// equal only when <see cref="Exists"/>, <see cref="ExtentId"/>, and <see cref="Version"/> are all equal, so
    /// a key deleted and recreated never matches its old version.
    /// </summary>
    public sealed class KeyVersionResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the key exists (and has not expired).
        /// </summary>
        public bool Exists { get; set; }

        /// <summary>
        /// Extent id of the current value, or null when missing.
        /// </summary>
        public string? ExtentId { get; set; }

        /// <summary>
        /// Change counter, bumped by every write on every protocol, by expiry, and by eviction. 0 when missing.
        /// </summary>
        public long Version { get; set; }

        /// <summary>
        /// The value's type (String when missing).
        /// </summary>
        public ValueTypeEnum ValueType { get; set; }

        #endregion
    }
}
