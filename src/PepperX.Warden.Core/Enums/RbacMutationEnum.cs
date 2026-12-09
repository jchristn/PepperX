namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// RBAC and credential control-plane changes for the <c>rbac_mutations_total</c> counter (<c>AUTHENTICATION.md</c>,
    /// Observability). The label value is the snake_case name, for example <c>role_created</c>.
    /// </summary>
    public enum RbacMutationEnum
    {
        /// <summary>
        /// A role was created or cloned.
        /// </summary>
        RoleCreated,

        /// <summary>
        /// A role was updated.
        /// </summary>
        RoleUpdated,

        /// <summary>
        /// A role was deleted.
        /// </summary>
        RoleDeleted,

        /// <summary>
        /// A role was assigned to a user.
        /// </summary>
        RoleAssigned,

        /// <summary>
        /// A role assignment was removed.
        /// </summary>
        RoleUnassigned,

        /// <summary>
        /// A permission was created, updated, deleted, mapped, or unmapped.
        /// </summary>
        PermissionChanged,

        /// <summary>
        /// A credential scope assignment was created, changed, or removed.
        /// </summary>
        ScopeChanged,

        /// <summary>
        /// A credential was created.
        /// </summary>
        CredentialCreated,

        /// <summary>
        /// A credential's secret was rotated.
        /// </summary>
        CredentialRotated,

        /// <summary>
        /// A credential was disabled or deleted.
        /// </summary>
        CredentialDisabled
    }
}
