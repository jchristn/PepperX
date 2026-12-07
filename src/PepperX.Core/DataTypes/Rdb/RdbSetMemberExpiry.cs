namespace PepperX.Core.DataTypes.Rdb
{
    using System;

    /// <summary>
    /// The expiry of one set member (Redis 8.12 per-member TTL, <c>SEXPIRE</c> and related). Kept beside the
    /// <see cref="PepperX.Core.DataTypes.Envelopes.SetEnvelope"/>, which has no per-member expiry yet (M10A).
    /// </summary>
    public sealed class RdbSetMemberExpiry
    {
        #region Public-Members

        /// <summary>
        /// Member bytes.
        /// </summary>
        public byte[] Member { get; }

        /// <summary>
        /// Absolute expiry, Unix milliseconds.
        /// </summary>
        public long ExpiresUnixMs { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="member">Member bytes.</param>
        /// <param name="expiresUnixMs">Absolute expiry, Unix milliseconds (positive).</param>
        public RdbSetMemberExpiry(byte[] member, long expiresUnixMs)
        {
            Member = member ?? throw new ArgumentNullException(nameof(member));
            if (expiresUnixMs <= 0) throw new ArgumentOutOfRangeException(nameof(expiresUnixMs));
            ExpiresUnixMs = expiresUnixMs;
        }

        #endregion
    }
}
