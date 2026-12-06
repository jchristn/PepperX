namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set members.
    /// </summary>
    public sealed class SetMembersResult
    {
        #region Public-Members

        /// <summary>
        /// Members, in no contractual order.
        /// </summary>
        public List<byte[]> Members { get; set; } = new List<byte[]>();

        #endregion
    }
}
