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
