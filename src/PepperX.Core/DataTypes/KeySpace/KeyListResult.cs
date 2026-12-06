namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Every key matching a pattern (<c>KEYS</c>).
    /// </summary>
    public sealed class KeyListResult
    {
        #region Public-Members

        /// <summary>
        /// Matching keys, in no particular order.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        #endregion
    }
}
