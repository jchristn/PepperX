namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set the expiry of set members (<c>SEXPIRE</c>, <c>SPEXPIRE</c>, <c>SEXPIREAT</c>, <c>SPEXPIREAT</c>).
    /// </summary>
    public sealed class SetMemberExpireRequest : DataTypeRequest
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
        /// Members.
        /// </summary>
        public List<byte[]> Members { get; set; } = new List<byte[]>();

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
