namespace PepperX.Core.DataTypes.Sets
{
    using System.Collections.Generic;

    /// <summary>
    /// Per-member result codes of a member expiry change (<c>SEXPIRE</c>: -2 no member, 0 condition not met, 1 set,
    /// 2 deleted because the time is past; <c>SPERSIST</c>: -2 no member, -1 no expiry, 1 removed).
    /// </summary>
    public sealed class SetMemberCodesResult
    {
        #region Public-Members

        /// <summary>
        /// One code per requested member.
        /// </summary>
        public List<long> Codes { get; set; } = new List<long>();

        #endregion
    }
}
