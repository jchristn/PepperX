namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Where an effective grant came from (<c>AUTHENTICATION.md</c>, Effective Permissions Resolution).
    /// </summary>
    public enum GrantSourceEnum
    {
        /// <summary>
        /// A user role assignment (<c>userroleassignments</c>).
        /// </summary>
        UserRoleAssignment,

        /// <summary>
        /// A legacy tenant-wide user role map (<c>userrolemaps</c>).
        /// </summary>
        UserRoleMap,

        /// <summary>
        /// A credential scope assignment that names a role.
        /// </summary>
        CredentialRole,

        /// <summary>
        /// A credential scope assignment with direct resource types and operations.
        /// </summary>
        CredentialDirect,

        /// <summary>
        /// The unassigned-principal compatibility fallback (<c>AUTHENTICATION.md</c>, Backward Compatibility), never
        /// used for admin-class operations (W5.7).
        /// </summary>
        Fallback
    }
}
