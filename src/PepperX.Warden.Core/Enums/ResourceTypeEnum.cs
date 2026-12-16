namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Resource types Warden authorizes: identity types from <c>AUTHENTICATION.md</c> and the PepperX types from <c>archive/WARDEN_PLAN.md</c> (Resource types and operations).
    /// </summary>
    public enum ResourceTypeEnum
    {
        /// <summary>
        /// Every resource type.
        /// </summary>
        All,

        /// <summary>
        /// Accounts.
        /// </summary>
        Account,

        /// <summary>
        /// Tenants.
        /// </summary>
        Tenant,

        /// <summary>
        /// Administrators.
        /// </summary>
        Admin,

        /// <summary>
        /// Users.
        /// </summary>
        User,

        /// <summary>
        /// Credentials.
        /// </summary>
        Credential,

        /// <summary>
        /// Sessions.
        /// </summary>
        Session,

        /// <summary>
        /// Roles.
        /// </summary>
        Role,

        /// <summary>
        /// Permissions.
        /// </summary>
        Permission,

        /// <summary>
        /// Role assignments and maps.
        /// </summary>
        Assignment,

        /// <summary>
        /// Audit records.
        /// </summary>
        Audit,

        /// <summary>
        /// PepperX containers.
        /// </summary>
        Container,

        /// <summary>
        /// Objects and keys in a container.
        /// </summary>
        Object,

        /// <summary>
        /// Search indexes.
        /// </summary>
        SearchIndex,

        /// <summary>
        /// Pub/sub channels.
        /// </summary>
        Channel,

        /// <summary>
        /// Backups and restores.
        /// </summary>
        Backup,

        /// <summary>
        /// Analytics.
        /// </summary>
        Analytics,

        /// <summary>
        /// Request history.
        /// </summary>
        RequestHistory,

        /// <summary>
        /// PepperX node administration.
        /// </summary>
        Node,

        /// <summary>
        /// Warden proxy status and drain.
        /// </summary>
        Proxy,

        /// <summary>
        /// Warden settings.
        /// </summary>
        Settings,

        /// <summary>
        /// Individual versions and delete markers of objects in a versioned container. <c>Delete</c> on this type is the
        /// permanent deletion of a version (D3 in <c>S3_VERSIONING_PLAN.md</c>); reading and listing versions need
        /// <c>Object:Read</c>, and an ordinary delete (which leaves a delete marker) needs <c>Object:Delete</c>.
        /// </summary>
        ObjectVersion
    }
}
