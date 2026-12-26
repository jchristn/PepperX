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
        ObjectVersion,

        /// <summary>
        /// Lua scripts and function libraries of the whole tenant, not of one container, so only tenant-wide grants cover
        /// it. <c>Read</c> runs scripts and functions (with <c>Container:Read</c> on the selected container) and lists
        /// them, <c>Create</c> loads them, <c>Delete</c> removes them, and <c>Admin</c> kills a running one or restores
        /// libraries from a dump. The commands inside a script need their own permissions.
        /// </summary>
        Script,

        /// <summary>
        /// Snapshots of a container, and clones made from them (<c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c> SN13). Scopable to
        /// the container the snapshot was taken of. <c>Read</c> shows which snapshots there are: lists, details, space, and
        /// schedules, but nothing inside a snapshot (<see cref="SnapshotContent"/>). <c>Create</c> takes one (and clones a container as it is now),
        /// <c>Delete</c> removes one, and <c>Admin</c> rolls a container back, restores from a snapshot, and changes
        /// snapshot schedules.
        /// </summary>
        Snapshot,

        /// <summary>
        /// What is inside a snapshot. Scopable to the container the snapshot was taken of. <c>Read</c> lists and reads its
        /// objects, folders, and files on every protocol (<c>.snapshot</c> over NFS and previous versions over SMB too), and
        /// makes a clone from it, with <c>Container:Create</c>. The other operations have no meaning here.
        /// </summary>
        SnapshotContent
    }
}
