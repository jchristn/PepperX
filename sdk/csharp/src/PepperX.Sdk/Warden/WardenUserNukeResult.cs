namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// What a user nuke deleted.
    /// </summary>
    public class WardenUserNukeResult
    {
        #region Public-Members

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// User ID.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Email address.
        /// </summary>
        public string? Email { get; set; } = null;

        /// <summary>
        /// Number of credentials deleted.
        /// </summary>
        public long CredentialsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of credential scope assignments deleted.
        /// </summary>
        public long CredentialScopeAssignmentsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of sessions deleted.
        /// </summary>
        public long SessionsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of user role assignments deleted.
        /// </summary>
        public long UserRoleAssignmentsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of user role maps deleted.
        /// </summary>
        public long UserRoleMapsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of request history deleted.
        /// </summary>
        public long RequestHistoryDeleted { get; set; } = 0;

        /// <summary>
        /// The surviving audit record.
        /// </summary>
        public string? AuditRecordId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenUserNukeResult()
        {
        }

        #endregion
    }
}
