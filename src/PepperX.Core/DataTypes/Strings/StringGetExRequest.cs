namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Get a string and change its expiry (<c>GETEX</c>).
    /// </summary>
    public sealed class StringGetExRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// New expiry: a relative or absolute time, <see cref="ExpirationKindEnum.Persist"/>, or
        /// <see cref="ExpirationKindEnum.None"/> to leave it.
        /// </summary>
        public ExpirationSpec Expiration { get; set; } = ExpirationSpec.None;

        /// <summary>
        /// An invalid expiry value's error (not an integer, or an invalid expire time), or null. Redis validates the
        /// value only after finding the key as a string, so a missing key still replies null; the engine raises this
        /// exact text then, and <see cref="Expiration"/> is <see cref="ExpirationSpec.None"/>.
        /// </summary>
        public string? ExpirationError { get; set; }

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
