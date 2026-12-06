namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One element, or null.
    /// </summary>
    public sealed class ListElementResult
    {
        #region Public-Members

        /// <summary>
        /// The element, or null when there is none.
        /// </summary>
        public byte[]? Element { get; set; }

        #endregion
    }
}
