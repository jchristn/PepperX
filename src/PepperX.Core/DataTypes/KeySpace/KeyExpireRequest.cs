namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set a key's expiry (<c>EXPIRE</c>, <c>PEXPIRE</c>, <c>EXPIREAT</c>, <c>PEXPIREAT</c>). A time at or before
    /// now deletes the key (and still counts as applied).
    /// </summary>
    public sealed class KeyExpireRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The new expiry (a relative or absolute kind).
        /// </summary>
        public ExpirationSpec Expiration { get; set; } = ExpirationSpec.None;

        /// <summary>
        /// <c>NX</c>, <c>XX</c>, <c>GT</c>, or <c>LT</c>; a key with no expiry counts as an infinite TTL.
        /// </summary>
        public ExpiryConditionEnum Condition { get; set; } = ExpiryConditionEnum.Always;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
