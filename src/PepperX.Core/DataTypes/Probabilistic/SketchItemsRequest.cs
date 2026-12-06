namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A key and a list of items (<c>BF.EXISTS</c>, <c>BF.MEXISTS</c>, <c>CF.EXISTS</c>, <c>CF.MEXISTS</c>,
    /// <c>CF.COUNT</c>, <c>CF.DEL</c>, <c>CMS.QUERY</c>, <c>TOPK.QUERY</c>, <c>TOPK.COUNT</c>).
    /// </summary>
    public sealed class SketchItemsRequest : DataTypeRequest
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
        /// Whether the reply is an array rather than one value.
        /// </summary>
        public bool Multi { get; set; } = false;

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
