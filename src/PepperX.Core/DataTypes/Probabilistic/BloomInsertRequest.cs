namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Add items to a Bloom filter, creating it with the given (or default) parameters when missing and allowed
    /// (<c>BF.ADD</c>, <c>BF.MADD</c>, <c>BF.INSERT</c>).
    /// </summary>
    public sealed class BloomInsertRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The command's lowercase Redis name (<c>bf.add</c>, <c>bf.madd</c>, or <c>bf.insert</c>), carried on the
        /// engine's <c>Modified</c> event.
        /// </summary>
        public string Command { get; set; } = "bf.add";

        /// <summary>
        /// Items, in argument order.
        /// </summary>
        public List<byte[]> Items { get; set; } = new List<byte[]>();

        /// <summary>
        /// Whether the reply is an array (<c>BF.MADD</c>, <c>BF.INSERT</c>) rather than one value (<c>BF.ADD</c>).
        /// </summary>
        public bool Multi { get; set; } = false;

        /// <summary>
        /// Capacity for a created filter.
        /// </summary>
        public long Capacity { get; set; } = 100;

        /// <summary>
        /// Error rate for a created filter.
        /// </summary>
        public double ErrorRate { get; set; } = 0.01;

        /// <summary>
        /// Expansion for a created filter.
        /// </summary>
        public long Expansion { get; set; } = 2;

        /// <summary>
        /// Whether a created filter is non-scaling.
        /// </summary>
        public bool NonScaling { get; set; } = false;

        /// <summary>
        /// <c>NOCREATE</c>: fail with <c>ERR not found</c> instead of creating.
        /// </summary>
        public bool NoCreate { get; set; } = false;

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
