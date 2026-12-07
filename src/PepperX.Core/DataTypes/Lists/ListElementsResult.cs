namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// List elements, and whether the key existed (a missing key replies nil, or a null array for counted forms).
    /// </summary>
    public sealed class ListElementsResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the key existed.
        /// </summary>
        public bool Exists { get; set; }

        /// <summary>
        /// Elements in order.
        /// </summary>
        public List<byte[]> Elements { get; set; } = new List<byte[]>();

        #endregion
    }
}
