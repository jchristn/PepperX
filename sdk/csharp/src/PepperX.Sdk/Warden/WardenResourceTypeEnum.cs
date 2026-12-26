namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// A resource type a permission or scope applies to. Values travel as camelCase strings.
    /// </summary>
    public enum WardenResourceTypeEnum
    {
        /// <summary>
        /// All.
        /// </summary>
        All,

        /// <summary>
        /// Account.
        /// </summary>
        Account,

        /// <summary>
        /// Tenant.
        /// </summary>
        Tenant,

        /// <summary>
        /// Admin.
        /// </summary>
        Admin,

        /// <summary>
        /// User.
        /// </summary>
        User,

        /// <summary>
        /// Credential.
        /// </summary>
        Credential,

        /// <summary>
        /// Session.
        /// </summary>
        Session,

        /// <summary>
        /// Role.
        /// </summary>
        Role,

        /// <summary>
        /// Permission.
        /// </summary>
        Permission,

        /// <summary>
        /// Assignment.
        /// </summary>
        Assignment,

        /// <summary>
        /// Audit.
        /// </summary>
        Audit,

        /// <summary>
        /// Container.
        /// </summary>
        Container,

        /// <summary>
        /// Object.
        /// </summary>
        Object,

        /// <summary>
        /// Search index.
        /// </summary>
        SearchIndex,

        /// <summary>
        /// Channel.
        /// </summary>
        Channel,

        /// <summary>
        /// Backup.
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
        /// Node.
        /// </summary>
        Node,

        /// <summary>
        /// Proxy.
        /// </summary>
        Proxy,

        /// <summary>
        /// Settings.
        /// </summary>
        Settings,

        /// <summary>
        /// Individual versions and delete markers of objects in a versioned container. <c>Delete</c> on this type is the
        /// permanent deletion of a version or delete marker; reading and listing versions need <c>Object:Read</c>, and an
        /// ordinary delete (which leaves a delete marker) needs <c>Object:Delete</c>.
        /// </summary>
        ObjectVersion,

        /// <summary>
        /// Lua scripts and functions over RESP. Tenant-wide: it cannot be limited to one container.
        /// </summary>
        Script,

        /// <summary>
        /// Snapshots of a container. <c>Read</c> shows which snapshots there are, but nothing inside them.
        /// </summary>
        Snapshot,

        /// <summary>
        /// What is inside a snapshot. <c>Read</c> lists and reads it, and makes a clone from it with <c>Container:Create</c>.
        /// </summary>
        SnapshotContent
    }
}
