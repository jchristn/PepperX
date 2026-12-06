namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A key's type (<c>TYPE</c>).
    /// </summary>
    public sealed class KeyTypeResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the key exists.
        /// </summary>
        public bool Exists { get; set; }

        /// <summary>
        /// The type (String when missing).
        /// </summary>
        public ValueTypeEnum ValueType { get; set; }

        /// <summary>
        /// Redis's name: <c>none</c>, <c>string</c>, <c>hash</c>, <c>list</c>, <c>set</c>, <c>zset</c>,
        /// <c>stream</c>, or a Redis 8 module type name (D3).
        /// </summary>
        public string TypeName { get; set; } = "none";

        #endregion
    }
}
