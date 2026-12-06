namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Random elements (<c>VRANDMEMBER</c>). A count of 0 never reaches the engine: the parser answers an empty array before the key check, as Redis does.
    /// </summary>
    public sealed class VectorRandomMemberRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Count, or null when not given (one element or nil). Positive: distinct elements, at most the set size; negative: that many, possibly repeated.
        /// </summary>
        public long? Count { get; set; } = null;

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
