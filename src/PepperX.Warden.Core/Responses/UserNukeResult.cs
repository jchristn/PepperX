namespace PepperX.Warden.Core.Responses
{
    using System;

    /// <summary>
    /// What a user nuke removed.
    /// </summary>
    public class UserNukeResult
    {
        /// <summary>
        /// Tenant ID. Never null.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// User ID. Never null.
        /// </summary>
        public string UserId { get; set; } = String.Empty;

        /// <summary>
        /// The user's email, as it was. Never null.
        /// </summary>
        public string Email { get; set; } = String.Empty;

        /// <summary>
        /// Credentials the user owned, removed.
        /// </summary>
        public long CredentialsDeleted { get; set; } = 0;

        /// <summary>
        /// Credential scope assignments (direct grants) on those credentials, removed.
        /// </summary>
        public long CredentialScopeAssignmentsDeleted { get; set; } = 0;

        /// <summary>
        /// Sessions of the user and of its credentials that were still live, revoked and then removed.
        /// </summary>
        public long SessionsDeleted { get; set; } = 0;

        /// <summary>
        /// User role assignments removed.
        /// </summary>
        public long UserRoleAssignmentsDeleted { get; set; } = 0;

        /// <summary>
        /// Legacy user role maps removed.
        /// </summary>
        public long UserRoleMapsDeleted { get; set; } = 0;

        /// <summary>
        /// Request history entries recorded for the user, removed.
        /// </summary>
        public long RequestHistoryDeleted { get; set; } = 0;

        /// <summary>
        /// The audit record of this nuke, or null when it could not be stored.
        /// </summary>
        public string? AuditRecordId { get; set; } = null;
    }
}
