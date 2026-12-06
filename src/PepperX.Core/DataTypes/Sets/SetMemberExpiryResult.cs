namespace PepperX.Core.DataTypes.Sets
{
    using System.Collections.Generic;

    /// <summary>
    /// Member expiries, from which the mappers compute <c>STTL</c>, <c>SPTTL</c>, <c>SEXPIRETIME</c>, and
    /// <c>SPEXPIRETIME</c> (-2 missing, -1 no expiry).
    /// </summary>
    public sealed class SetMemberExpiryResult
    {
        #region Public-Members

        /// <summary>
        /// One state per requested member (all missing when the key is).
        /// </summary>
        public List<SetMemberExpiry> Members { get; set; } = new List<SetMemberExpiry>();

        /// <summary>
        /// The engine's now.
        /// </summary>
        public long NowUnixMs { get; set; }

        #endregion
    }
}
