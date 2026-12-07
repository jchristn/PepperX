namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set the expiry of hash fields (<c>HEXPIRE</c>, <c>HPEXPIRE</c>, <c>HEXPIREAT</c>, <c>HPEXPIREAT</c>).
    /// </summary>
    public sealed class HashFieldExpireRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Relative or absolute time.
        /// </summary>
        public ExpirationSpec Expiration { get; set; } = ExpirationSpec.None;

        /// <summary>
        /// <c>NX</c>, <c>XX</c>, <c>GT</c>, or <c>LT</c>.
        /// </summary>
        public ExpiryConditionEnum Condition { get; set; } = ExpiryConditionEnum.Always;

        /// <summary>
        /// Fields.
        /// </summary>
        public List<byte[]> Fields { get; set; } = new List<byte[]>();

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
