namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Get fields and set or remove their field expiry (<c>HGETEX</c>). A time in the past deletes the fields.
    /// </summary>
    public sealed class HashGetExRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Fields.
        /// </summary>
        public List<byte[]> Fields { get; set; } = new List<byte[]>();

        /// <summary>
        /// Relative or absolute time, <see cref="ExpirationKindEnum.Persist"/>, or
        /// <see cref="ExpirationKindEnum.None"/>.
        /// </summary>
        public ExpirationSpec Expiration { get; set; } = ExpirationSpec.None;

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
