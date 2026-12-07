namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A yes or no result (replied as integer 1 or 0), as the operation documents.
    /// </summary>
    public sealed class BooleanResult
    {
        #region Public-Members

        /// <summary>
        /// The value.
        /// </summary>
        public bool Value { get; set; }

        #endregion
    }
}
