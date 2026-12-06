namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One value per subcommand: the value read, the old value for <c>SET</c>, the new value for <c>INCRBY</c>,
    /// or null when <c>OVERFLOW FAIL</c> refused it.
    /// </summary>
    public sealed class BitFieldResult
    {
        #region Public-Members

        /// <summary>
        /// Values in subcommand order.
        /// </summary>
        public List<long?> Values { get; set; } = new List<long?>();

        #endregion
    }
}
