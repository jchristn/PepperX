namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The field's new integer value.
    /// </summary>
    public sealed class HashIncrementResult
    {
        #region Public-Members

        /// <summary>
        /// Value after the increment.
        /// </summary>
        public long Value { get; set; }

        #endregion
    }
}
