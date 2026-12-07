namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A request that names one or more keys in order, duplicates allowed (<c>DEL</c>, <c>EXISTS</c>,
    /// <c>MGET</c>, <c>PFCOUNT</c>, and the rest).
    /// </summary>
    public sealed class KeysRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The keys, in argument order.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.AddRange(Keys);
            return keys;
        }

        #endregion
    }
}
