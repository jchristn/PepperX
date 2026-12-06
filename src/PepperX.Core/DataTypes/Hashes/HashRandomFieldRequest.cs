namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Random fields (<c>HRANDFIELD</c>). A negative count allows repeats.
    /// </summary>
    public sealed class HashRandomFieldRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Count, or null for a single field (replied as a bulk string or nil).
        /// </summary>
        public long? Count { get; set; }

        /// <summary>
        /// Return values too (<c>WITHVALUES</c>).
        /// </summary>
        public bool WithValues { get; set; }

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
