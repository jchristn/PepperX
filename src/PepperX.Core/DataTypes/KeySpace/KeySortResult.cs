namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of a sort.
    /// </summary>
    public sealed class KeySortResult
    {
        #region Public-Members

        /// <summary>
        /// Sorted values (null for a <c>GET</c> pattern that matched nothing); empty when stored.
        /// </summary>
        public List<byte[]?> Values { get; set; } = new List<byte[]?>();

        /// <summary>
        /// Elements stored with <c>STORE</c>.
        /// </summary>
        public long StoredCount { get; set; }

        #endregion
    }
}
