namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Memory used by a key.
    /// </summary>
    public sealed class KeyMemoryUsageResult
    {
        #region Public-Members

        /// <summary>
        /// Accounted bytes (Memory mode, §3.3) or a documented estimate (Durable mode), or null when the key is
        /// missing.
        /// </summary>
        public long? Bytes { get; set; }

        #endregion
    }
}
