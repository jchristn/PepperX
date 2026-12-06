namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The key popped from and its elements, or no key when every list was empty.
    /// </summary>
    public sealed class ListMultiPopResult
    {
        #region Public-Members

        /// <summary>
        /// The key popped from, or null.
        /// </summary>
        public string? Key { get; set; }

        /// <summary>
        /// Popped elements in pop order.
        /// </summary>
        public List<byte[]> Elements { get; set; } = new List<byte[]>();

        #endregion
    }
}
