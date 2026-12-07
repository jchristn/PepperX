namespace PepperX.Core.DataTypes.Sets
{
    /// <summary>
    /// One set member's expiry state.
    /// </summary>
    public sealed class SetMemberExpiry
    {
        #region Public-Members

        /// <summary>
        /// Whether the member exists.
        /// </summary>
        public bool Exists { get; set; }

        /// <summary>
        /// Member expiry in Unix milliseconds, or null for none.
        /// </summary>
        public long? ExpiresUnixMs { get; set; }

        #endregion
    }
}
