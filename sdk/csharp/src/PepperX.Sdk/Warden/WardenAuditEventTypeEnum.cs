namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The kind of event an audit record describes. Values travel as camelCase strings.
    /// </summary>
    public enum WardenAuditEventTypeEnum
    {
        /// <summary>
        /// Auth success.
        /// </summary>
        AuthSuccess,

        /// <summary>
        /// Auth failure.
        /// </summary>
        AuthFailure,

        /// <summary>
        /// Admin api key used.
        /// </summary>
        AdminApiKeyUsed,

        /// <summary>
        /// Rate limited.
        /// </summary>
        RateLimited,

        /// <summary>
        /// Tenant conflict.
        /// </summary>
        TenantConflict,

        /// <summary>
        /// Session issued.
        /// </summary>
        SessionIssued,

        /// <summary>
        /// Session refreshed.
        /// </summary>
        SessionRefreshed,

        /// <summary>
        /// Session revoked.
        /// </summary>
        SessionRevoked,

        /// <summary>
        /// Session expired.
        /// </summary>
        SessionExpired,

        /// <summary>
        /// Logout.
        /// </summary>
        Logout,

        /// <summary>
        /// Credential created.
        /// </summary>
        CredentialCreated,

        /// <summary>
        /// Credential rotated.
        /// </summary>
        CredentialRotated,

        /// <summary>
        /// Credential disabled.
        /// </summary>
        CredentialDisabled,

        /// <summary>
        /// Credential enabled.
        /// </summary>
        CredentialEnabled,

        /// <summary>
        /// Credential deleted.
        /// </summary>
        CredentialDeleted,

        /// <summary>
        /// Credential used.
        /// </summary>
        CredentialUsed,

        /// <summary>
        /// User created.
        /// </summary>
        UserCreated,

        /// <summary>
        /// User updated.
        /// </summary>
        UserUpdated,

        /// <summary>
        /// User disabled.
        /// </summary>
        UserDisabled,

        /// <summary>
        /// User deleted.
        /// </summary>
        UserDeleted,

        /// <summary>
        /// Password changed.
        /// </summary>
        PasswordChanged,

        /// <summary>
        /// Administrator created.
        /// </summary>
        AdministratorCreated,

        /// <summary>
        /// Administrator updated.
        /// </summary>
        AdministratorUpdated,

        /// <summary>
        /// Administrator deleted.
        /// </summary>
        AdministratorDeleted,

        /// <summary>
        /// Tenant created.
        /// </summary>
        TenantCreated,

        /// <summary>
        /// Tenant updated.
        /// </summary>
        TenantUpdated,

        /// <summary>
        /// Tenant deleted.
        /// </summary>
        TenantDeleted,

        /// <summary>
        /// Role created.
        /// </summary>
        RoleCreated,

        /// <summary>
        /// Role updated.
        /// </summary>
        RoleUpdated,

        /// <summary>
        /// Role deleted.
        /// </summary>
        RoleDeleted,

        /// <summary>
        /// Permission created.
        /// </summary>
        PermissionCreated,

        /// <summary>
        /// Permission updated.
        /// </summary>
        PermissionUpdated,

        /// <summary>
        /// Permission deleted.
        /// </summary>
        PermissionDeleted,

        /// <summary>
        /// Role permission mapped.
        /// </summary>
        RolePermissionMapped,

        /// <summary>
        /// Role permission unmapped.
        /// </summary>
        RolePermissionUnmapped,

        /// <summary>
        /// Role assigned.
        /// </summary>
        RoleAssigned,

        /// <summary>
        /// Role unassigned.
        /// </summary>
        RoleUnassigned,

        /// <summary>
        /// Credential scope granted.
        /// </summary>
        CredentialScopeGranted,

        /// <summary>
        /// Credential scope revoked.
        /// </summary>
        CredentialScopeRevoked,

        /// <summary>
        /// Authorization denied.
        /// </summary>
        AuthorizationDenied,

        /// <summary>
        /// Authorization bypass.
        /// </summary>
        AuthorizationBypass,

        /// <summary>
        /// Settings changed.
        /// </summary>
        SettingsChanged,

        /// <summary>
        /// Configuration warning.
        /// </summary>
        ConfigurationWarning,

        /// <summary>
        /// Restart requested.
        /// </summary>
        RestartRequested,

        /// <summary>
        /// Container provisioned.
        /// </summary>
        ContainerProvisioned,

        /// <summary>
        /// Container provision failed.
        /// </summary>
        ContainerProvisionFailed,

        /// <summary>
        /// Container deleted.
        /// </summary>
        ContainerDeleted,

        /// <summary>
        /// Container adopted.
        /// </summary>
        ContainerAdopted,

        /// <summary>
        /// Container released.
        /// </summary>
        ContainerReleased,

        /// <summary>
        /// Reconcile finding.
        /// </summary>
        ReconcileFinding,

        /// <summary>
        /// Audit purged.
        /// </summary>
        AuditPurged,

        /// <summary>
        /// Account created.
        /// </summary>
        AccountCreated,

        /// <summary>
        /// Account updated.
        /// </summary>
        AccountUpdated,

        /// <summary>
        /// Account deleted.
        /// </summary>
        AccountDeleted,

        /// <summary>
        /// Tenant nuked.
        /// </summary>
        TenantNuked,

        /// <summary>
        /// Tenant nuke incomplete.
        /// </summary>
        TenantNukeIncomplete,

        /// <summary>
        /// User nuked.
        /// </summary>
        UserNuked,

        /// <summary>
        /// A permanent delete of object versions or delete markers (<c>ObjectVersion:Delete</c>) succeeded on the data
        /// plane. The record's status description names the version IDs.
        /// </summary>
        ObjectVersionDeleted,

        /// <summary>
        /// A script or function library was loaded, removed, restored, or killed. The record's status description names it.
        /// </summary>
        ScriptManaged,

        /// <summary>
        /// The protection policy of a container was changed.
        /// </summary>
        ContainerPolicyChanged,

        /// <summary>
        /// A system administrator changed which tenants may choose a protection policy.
        /// </summary>
        ProtectionPolicyPublished,

        /// <summary>
        /// A system administrator drained, undrained, or retired a storage node or a volume.
        /// </summary>
        StorageNodeStateChanged,

        /// <summary>
        /// A tenant's file-protocol settings changed (whether it offers NFS, and its methods). The record's resource is the
        /// tenant.
        /// </summary>
        FileProtocolsUpdated,

        /// <summary>
        /// An administrator released open files or locks of NFS or SMB clients in the tenant's containers. The record's
        /// resource is the tenant.
        /// </summary>
        FileHoldsReleased,

        /// <summary>
        /// A TLS client certificate was registered on a credential. The record's resource is the credential.
        /// </summary>
        ClientCertificateRegistered,

        /// <summary>
        /// A client certificate was changed (renamed, enabled, or disabled). The record's resource is the credential.
        /// </summary>
        ClientCertificateUpdated,

        /// <summary>
        /// A client certificate was removed from its credential. The record's resource is the credential.
        /// </summary>
        ClientCertificateRemoved,

        /// <summary>
        /// A tenant registered a Kerberos realm. The record's resource is the tenant.
        /// </summary>
        KerberosRealmCreated,

        /// <summary>
        /// A Kerberos realm's KDCs, mapping rule, or state changed.
        /// </summary>
        KerberosRealmUpdated,

        /// <summary>
        /// A Kerberos realm was removed with its keytab and principal mappings.
        /// </summary>
        KerberosRealmDeleted,

        /// <summary>
        /// A service keytab was uploaded for a realm; the description lists its principals, never its keys.
        /// </summary>
        KerberosKeytabUploaded,

        /// <summary>
        /// A realm's service keytab was removed.
        /// </summary>
        KerberosKeytabRemoved,

        /// <summary>
        /// A Kerberos principal was mapped to a user. The record's resource is the user.
        /// </summary>
        KerberosPrincipalMapped,

        /// <summary>
        /// A principal mapping was removed. The record's resource is the user it named.
        /// </summary>
        KerberosPrincipalUnmapped,

        /// <summary>
        /// The POSIX uid or gid of a user or credential was set. The record's resource is the user or credential.
        /// </summary>
        PosixIdsChanged,

        /// <summary>
        /// A user's SMB password was set or replaced. The record's resource is the user.
        /// </summary>
        SmbPasswordSet,

        /// <summary>
        /// A user's SMB password was removed. The record's resource is the user.
        /// </summary>
        SmbPasswordRemoved,

        /// <summary>
        /// Whether NFS or SMB clients may use a container, or only read it, changed. The record's resource is the container.
        /// </summary>
        ContainerFileAccessUpdated
    }
}
