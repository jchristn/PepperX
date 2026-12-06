namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Elements (<c>VRANDMEMBER</c>, <c>VRANGE</c>).
    /// </summary>
    public sealed class VectorElementsResult
    {
        #region Public-Members

        /// <summary>
        /// Elements in reply order.
        /// </summary>
        public List<byte[]> Elements { get; set; } = new List<byte[]>();

        #endregion
    }
}
