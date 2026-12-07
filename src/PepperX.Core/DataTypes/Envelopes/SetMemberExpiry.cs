namespace PepperX.Core.DataTypes.Envelopes
{
    using System;

    /// <summary>
    /// The expiry of one set member (Redis 8.12 per-member TTL, <c>SEXPIRE</c> and related, D36).
    /// </summary>
    public sealed class SetMemberExpiry
    {
        #region Public-Members

        /// <summary>
        /// Member bytes.
        /// </summary>
        public byte[] Member { get; }

        /// <summary>
        /// Absolute expiry, UTC.
        /// </summary>
        public DateTime ExpiresUtc { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="member">Member bytes.</param>
        /// <param name="expiresUtc">Absolute expiry, UTC.</param>
        public SetMemberExpiry(byte[] member, DateTime expiresUtc)
        {
            Member = member ?? throw new ArgumentNullException(nameof(member));
            ExpiresUtc = DateTime.SpecifyKind(expiresUtc, DateTimeKind.Utc);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The expiry as Unix milliseconds.
        /// </summary>
        /// <returns>Unix milliseconds.</returns>
        public long ToUnixMs()
        {
            return new DateTimeOffset(ExpiresUtc).ToUnixTimeMilliseconds();
        }

        #endregion
    }
}
