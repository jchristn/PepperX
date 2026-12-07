namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One value per requested field, null when missing (or expired).
    /// </summary>
    public sealed class HashValuesResult
    {
        #region Public-Members

        /// <summary>
        /// Values in field order.
        /// </summary>
        public List<byte[]?> Values { get; set; } = new List<byte[]?>();

        #endregion
    }
}
