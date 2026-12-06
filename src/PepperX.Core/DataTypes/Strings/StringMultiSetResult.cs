namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of a multi-key set.
    /// </summary>
    public sealed class StringMultiSetResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the values were written (false when the condition failed).
        /// </summary>
        public bool Written { get; set; }

        #endregion
    }
}
