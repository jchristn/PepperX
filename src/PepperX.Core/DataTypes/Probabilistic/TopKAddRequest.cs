namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TOPK.ADD key item [item ...]</c> and <c>TOPK.INCRBY key item increment [item increment ...]</c>.
    /// </summary>
    public sealed class TopKAddRequest : DataTypeRequest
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
        /// Increments for <c>INCRBY</c> (valid ones up to <see cref="IncrementErrorIndex"/>), or null for <c>ADD</c>.
        /// </summary>
        public List<uint>? Increments { get; set; } = null;

        /// <summary>
        /// Index of the first invalid increment, where <c>INCRBY</c> stops with an error item, or -1.
        /// </summary>
        public int IncrementErrorIndex { get; set; } = -1;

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
