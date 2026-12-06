namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;

    /// <summary>
    /// One item of a Top-K list with its counter (a <c>TOPK.LIST WITHCOUNT</c> pair).
    /// </summary>
    public sealed class TopKEntry
    {
        #region Public-Members

        /// <summary>The item bytes.</summary>
        public byte[] Item { get; }

        /// <summary>Its counter.</summary>
        public long Count { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="item">Item.</param>
        /// <param name="count">Count.</param>
        public TopKEntry(byte[] item, long count)
        {
            Item = item ?? throw new ArgumentNullException(nameof(item));
            Count = count;
        }

        #endregion
    }
}
