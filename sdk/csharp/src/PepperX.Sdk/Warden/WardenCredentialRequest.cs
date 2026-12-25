namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// Create or update a credential. Properties left null are not sent, so an update keeps their values.
    /// </summary>
    public class WardenCredentialRequest
    {
        #region Public-Members

        /// <summary>
        /// User ID.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// How the credential may authenticate.
        /// </summary>
        public WardenCredentialAuthModeEnum? AuthMode { get; set; } = null;

        /// <summary>
        /// Expiry, UTC, or null for none.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        /// <summary>
        /// POSIX uid NFS clients see as the owner of what this credential creates: 1000 to 2147483646, not 65534, and unique in
        /// the tenant (409 on a clash). Null keeps it (allocated by Warden on create).
        /// </summary>
        public long? PosixUid { get; set; } = null;

        /// <summary>
        /// POSIX gid, 1000 to 2147483646 and not 65534. Null keeps it (its owner's gid on create).
        /// </summary>
        public long? PosixGid { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenCredentialRequest()
        {
        }

        #endregion
    }
}
