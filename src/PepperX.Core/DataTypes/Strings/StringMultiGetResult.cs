namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Values for several keys (<c>MGET</c>), null for a missing key or a key of another type.
    /// </summary>
    public sealed class StringMultiGetResult
    {
        #region Public-Members

        /// <summary>
        /// One value per requested key, in order.
        /// </summary>
        public List<byte[]?> Values { get; set; } = new List<byte[]?>();

        #endregion
    }
}
