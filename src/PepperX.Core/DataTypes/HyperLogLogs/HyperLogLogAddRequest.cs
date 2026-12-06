namespace PepperX.Core.DataTypes.HyperLogLogs
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Add elements to a HyperLogLog, creating it when missing (<c>PFADD</c>), using
    /// <see cref="PepperX.Core.DataTypes.HyperLogLog"/>.
    /// </summary>
    public sealed class HyperLogLogAddRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Elements (possibly none, which only creates the key).
        /// </summary>
        public List<byte[]> Elements { get; set; } = new List<byte[]>();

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
