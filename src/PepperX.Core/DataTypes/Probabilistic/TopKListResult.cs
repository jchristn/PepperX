namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>TOPK.LIST</c>.
    /// </summary>
    public sealed class TopKListResult
    {
        #region Public-Members

        /// <summary>
        /// Entries, highest count first.
        /// </summary>
        public List<TopKEntry> Entries { get; set; } = new List<TopKEntry>();

        #endregion
    }
}
