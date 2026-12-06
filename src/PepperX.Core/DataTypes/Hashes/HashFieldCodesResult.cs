namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Per-field result codes of a field expiry change (<c>HEXPIRE</c>: -2 no field, 0 condition failed, 1 set, 2
    /// deleted because the time is past; <c>HPERSIST</c>: -2 no field, -1 no expiry, 1 removed).
    /// </summary>
    public sealed class HashFieldCodesResult
    {
        #region Public-Members

        /// <summary>
        /// One code per requested field.
        /// </summary>
        public List<long> Codes { get; set; } = new List<long>();

        #endregion
    }
}
