namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Add items to a Cuckoo filter, creating it when missing and allowed (<c>CF.ADD</c>, <c>CF.ADDNX</c>, <c>CF.INSERT</c>,
    /// <c>CF.INSERTNX</c>).
    /// </summary>
    public sealed class CuckooInsertRequest : DataTypeRequest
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
        /// Whether the reply is an array (<c>INSERT</c>, <c>INSERTNX</c>).
        /// </summary>
        public bool Multi { get; set; } = false;

        /// <summary>
        /// Whether items possibly present are skipped (<c>ADDNX</c>, <c>INSERTNX</c>).
        /// </summary>
        public bool NotExisting { get; set; } = false;

        /// <summary>
        /// Capacity for a created filter.
        /// </summary>
        public long Capacity { get; set; } = 1024;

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
