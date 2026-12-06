namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// An integer result: a count, a length, or a position, as the operation documents.
    /// </summary>
    public sealed class CountResult
    {
        #region Public-Members

        /// <summary>
        /// The value.
        /// </summary>
        public long Count { get; set; }

        #endregion
    }
}
