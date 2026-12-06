namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>CMS.INCRBY key item increment [item increment ...]</c>.
    /// </summary>
    public sealed class CountMinIncrementRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Items, in argument order.
        /// </summary>
        public List<byte[]> Items { get; set; } = new List<byte[]>();

        /// <summary>
        /// Increments, one per item.
        /// </summary>
        public List<long> Increments { get; set; } = new List<long>();

        /// <summary>
        /// An argument error Redis reports only after its key checks (so the operation raises it after them), or null.
        /// </summary>
        public string? ArgumentError { get; set; } = null;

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
