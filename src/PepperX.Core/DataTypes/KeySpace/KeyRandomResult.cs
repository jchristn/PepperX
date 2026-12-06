namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A random key (<c>RANDOMKEY</c>).
    /// </summary>
    public sealed class KeyRandomResult
    {
        #region Public-Members

        /// <summary>
        /// A random existing, unexpired key, or null when the container is empty.
        /// </summary>
        public string? Key { get; set; }

        #endregion
    }
}
