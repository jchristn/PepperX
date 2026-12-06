namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Every field of a hash (<c>HGETALL</c>, <c>HKEYS</c>, <c>HVALS</c>).
    /// </summary>
    public sealed class HashGetAllRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Return field names.
        /// </summary>
        public bool IncludeFields { get; set; } = true;

        /// <summary>
        /// Return values.
        /// </summary>
        public bool IncludeValues { get; set; } = true;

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
