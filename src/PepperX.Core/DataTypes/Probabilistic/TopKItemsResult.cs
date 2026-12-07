namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>TOPK.ADD</c> and <c>TOPK.INCRBY</c>: per item the expelled item or null, and an optional final error item.
    /// </summary>
    public sealed class TopKItemsResult
    {
        #region Public-Members

        /// <summary>
        /// Expelled items (null for none).
        /// </summary>
        public List<byte[]?> Expelled { get; set; } = new List<byte[]?>();

        /// <summary>
        /// The error item <c>INCRBY</c> ends with at its first invalid increment, or null.
        /// </summary>
        public string? Error { get; set; } = null;

        #endregion
    }
}
