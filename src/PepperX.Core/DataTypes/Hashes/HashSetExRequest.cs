namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set fields with a condition and a field expiry (<c>HSETEX</c>).
    /// </summary>
    public sealed class HashSetExRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// <c>FNX</c> or <c>FXX</c>.
        /// </summary>
        public HashFieldSetConditionEnum Condition { get; set; } = HashFieldSetConditionEnum.Always;

        /// <summary>
        /// Relative or absolute time, <see cref="ExpirationKindEnum.KeepTtl"/>, or
        /// <see cref="ExpirationKindEnum.None"/> (clears the fields' expiry).
        /// </summary>
        public ExpirationSpec Expiration { get; set; } = ExpirationSpec.None;

        /// <summary>
        /// Fields and values.
        /// </summary>
        public List<HashFieldEntry> Fields { get; set; } = new List<HashFieldEntry>();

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
