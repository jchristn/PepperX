namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// Add members with a condition and a member expiry (<c>SADDEX</c>).
    /// </summary>
    public sealed class SetAddExRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// <c>MNX</c> or <c>MXX</c>.
        /// </summary>
        public SetMemberAddConditionEnum Condition { get; set; } = SetMemberAddConditionEnum.Always;

        /// <summary>
        /// Relative or absolute time, <see cref="ExpirationKindEnum.KeepTtl"/>, or
        /// <see cref="ExpirationKindEnum.None"/> (clears the expiry of members that exist).
        /// </summary>
        public ExpirationSpec Expiration { get; set; } = ExpirationSpec.None;

        /// <summary>
        /// Members; duplicates allowed.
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
