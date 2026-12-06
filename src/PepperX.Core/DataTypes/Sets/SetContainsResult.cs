namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Membership flags, one per requested member.
    /// </summary>
    public sealed class SetContainsResult
    {
        #region Public-Members

        /// <summary>
        /// Flags in member order.
        /// </summary>
        public List<bool> Flags { get; set; } = new List<bool>();

        #endregion
    }
}
