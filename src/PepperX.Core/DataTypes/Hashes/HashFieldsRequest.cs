namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Hash fields in argument order (<c>HGET</c>, <c>HMGET</c>, <c>HDEL</c>, <c>HGETDEL</c>, <c>HPERSIST</c>,
    /// <c>HTTL</c>, and the rest).
    /// </summary>
    public sealed class HashFieldsRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Fields, in order; duplicates allowed.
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
