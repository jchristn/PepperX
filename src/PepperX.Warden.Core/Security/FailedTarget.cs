namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// The existing key, user, session, or administrator that a failed authentication was about. From stored data, never from
    /// a hint that the client chose. The audit record of the failure is stored with it.
    /// </summary>
    public sealed class FailedTarget
    {
        /// <summary>
        /// Its tenant. Null for an administrator.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Credential, or null.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// User, or the owner of the credential. Null when there is none.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Administrator, or null.
        /// </summary>
        public string? AdministratorId { get; set; } = null;

        /// <summary>
        /// When its tenant was last known to exist.
        /// </summary>
        internal DateTime CheckedUtc { get; set; } = DateTime.MinValue;
    }
}
