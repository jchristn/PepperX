namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Kinds of audit record (W6.2, <c>AUTHENTICATION.md</c> Accounting And Audit). Stored by name in
    /// <c>auditrecords.eventtype</c>, so values may be added but never renamed.
    /// </summary>
    public enum AuditEventTypeEnum
    {
        /// <summary>
        /// Authentication succeeded (recorded where a scheme is privileged or rare, such as administrator logins).
        /// </summary>
        AuthSuccess,

        /// <summary>
        /// Authentication failed: unknown principal, inactive record, wrong secret or password, bad token, bad signature, replayed nonce, or clock skew.
        /// </summary>
        AuthFailure,

        /// <summary>
        /// An administrator API key (<c>x-api-key</c>) was used on the management port.
        /// </summary>
        AdminApiKeyUsed,

        /// <summary>
        /// A login or signature attempt was refused by a rate limit.
        /// </summary>
        RateLimited,

        /// <summary>
        /// Tenant hints (credential, token, header, host, route) disagreed.
        /// </summary>
        TenantConflict,

        /// <summary>
        /// A session and its token were issued.
        /// </summary>
        SessionIssued,

        /// <summary>
        /// A token was refreshed.
        /// </summary>
        SessionRefreshed,

        /// <summary>
        /// One or more sessions were revoked by an administrator, by a cascade, or by a disable, password change, or rotation.
        /// </summary>
        SessionRevoked,

        /// <summary>
        /// A session token was presented after it or its session expired (written in place of <c>AuthFailure</c>).
        /// </summary>
        SessionExpired,

        /// <summary>
        /// A caller ended its own session (<c>DELETE /v1.0/token</c>).
        /// </summary>
        Logout,

        /// <summary>
        /// A credential was created.
        /// </summary>
        CredentialCreated,

        /// <summary>
        /// A credential's secret was rotated.
        /// </summary>
        CredentialRotated,

        /// <summary>
        /// A credential was disabled.
        /// </summary>
        CredentialDisabled,

        /// <summary>
        /// A credential was enabled again.
        /// </summary>
        CredentialEnabled,

        /// <summary>
        /// A credential was deleted.
        /// </summary>
        CredentialDeleted,

        /// <summary>
        /// A credential authenticated. Written at most once per credential per <c>Audit.CredentialUsedIntervalSeconds</c>
        /// on each replica; every request is in request history.
        /// </summary>
        CredentialUsed,

        /// <summary>
        /// A user was created.
        /// </summary>
        UserCreated,

        /// <summary>
        /// A user was updated (including the IsAdmin and IsTenantAdmin flags).
        /// </summary>
        UserUpdated,

        /// <summary>
        /// A user was disabled.
        /// </summary>
        UserDisabled,

        /// <summary>
        /// A user was deleted.
        /// </summary>
        UserDeleted,

        /// <summary>
        /// A user's or administrator's password was changed.
        /// </summary>
        PasswordChanged,

        /// <summary>
        /// A system administrator was created.
        /// </summary>
        AdministratorCreated,

        /// <summary>
        /// A system administrator was updated or disabled.
        /// </summary>
        AdministratorUpdated,

        /// <summary>
        /// A system administrator was deleted.
        /// </summary>
        AdministratorDeleted,

        /// <summary>
        /// A tenant was created.
        /// </summary>
        TenantCreated,

        /// <summary>
        /// A tenant was updated or disabled.
        /// </summary>
        TenantUpdated,

        /// <summary>
        /// A tenant was deleted.
        /// </summary>
        TenantDeleted,

        /// <summary>
        /// A role was created or cloned from a built-in role.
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
        /// A permission was created.
        /// </summary>
        PermissionCreated,

        /// <summary>
        /// A permission was updated.
        /// </summary>
        PermissionUpdated,

        /// <summary>
        /// A permission was deleted.
        /// </summary>
        PermissionDeleted,

        /// <summary>
        /// A permission was mapped to a role.
        /// </summary>
        RolePermissionMapped,

        /// <summary>
        /// A permission was removed from a role.
        /// </summary>
        RolePermissionUnmapped,

        /// <summary>
        /// A role was assigned to a user (assignment or legacy role map).
        /// </summary>
        RoleAssigned,

        /// <summary>
        /// A role assignment or legacy role map was removed.
        /// </summary>
        RoleUnassigned,

        /// <summary>
        /// A credential scope assignment was created or changed.
        /// </summary>
        CredentialScopeGranted,

        /// <summary>
        /// A credential scope assignment was removed.
        /// </summary>
        CredentialScopeRevoked,

        /// <summary>
        /// Authorization denied a request (mandatory, <c>AUTHENTICATION.md</c>).
        /// </summary>
        AuthorizationDenied,

        /// <summary>
        /// An administrator, IsAdmin user, or IsTenantAdmin user skipped RBAC on a control-plane route.
        /// </summary>
        AuthorizationBypass,

        /// <summary>
        /// Runtime settings were changed through the settings API.
        /// </summary>
        SettingsChanged,

        /// <summary>
        /// A settings warning at startup (an insecure default, secrets accepted without TLS, ignored certificate
        /// settings), or a warning the embedded proxy returned when configuration was applied.
        /// </summary>
        ConfigurationWarning,

        /// <summary>
        /// A restart was requested through the API.
        /// </summary>
        RestartRequested,

        /// <summary>
        /// A frontend container and its backend container were created.
        /// </summary>
        ContainerProvisioned,

        /// <summary>
        /// Provisioning a container failed and was rolled back or left for reconciliation.
        /// </summary>
        ContainerProvisionFailed,

        /// <summary>
        /// A frontend container and its backend container were deleted.
        /// </summary>
        ContainerDeleted,

        /// <summary>
        /// An administrator adopted an orphaned backend container into a tenant.
        /// </summary>
        ContainerAdopted,

        /// <summary>
        /// An administrator released a frontend container record without deleting its backend container.
        /// </summary>
        ContainerReleased,

        /// <summary>
        /// The reconciler found a mismatch between the registry and the nodes (orphan, missing backend, stuck state).
        /// </summary>
        ReconcileFinding,

        /// <summary>
        /// Audit records were bulk deleted or pruned through the API (the purge itself is audited).
        /// </summary>
        AuditPurged,

        /// <summary>
        /// A system administrator created an account.
        /// </summary>
        AccountCreated,

        /// <summary>
        /// A system administrator changed an account.
        /// </summary>
        AccountUpdated,

        /// <summary>
        /// A system administrator deleted an account.
        /// </summary>
        AccountDeleted,

        /// <summary>
        /// A system administrator deleted a tenant and everything it owned, backend containers included (the tenant
        /// nuke). Recorded at system level, so it outlives the tenant.
        /// </summary>
        TenantNuked,

        /// <summary>
        /// A tenant nuke stopped partway because a backend container could not be deleted; the tenant stays disabled
        /// until a retry finishes it. Recorded at system level.
        /// </summary>
        TenantNukeIncomplete,

        /// <summary>
        /// A user and everything the user owned were deleted (the user nuke).
        /// </summary>
        UserNuked,

        /// <summary>
        /// A system administrator drained a PepperX node (W14.5): every replica stops sending it new work.
        /// </summary>
        NodeDrained,

        /// <summary>
        /// A system administrator ended a PepperX node's drain (W14.5).
        /// </summary>
        NodeUndrained,

        /// <summary>
        /// A permanent delete of object versions or delete markers (<c>ObjectVersion:Delete</c>) succeeded on the data
        /// plane. The record's status description names the version IDs.
        /// </summary>
        ObjectVersionDeleted,

        /// <summary>
        /// A script or function command that loads, removes, restores, or kills (<c>SCRIPT LOAD</c>,
        /// <c>FUNCTION DELETE</c>). <c>RequestType</c> names the command; the description has the script's SHA1 or the
        /// library's name, and the size, never the arguments of a call.
        /// </summary>
        ScriptManaged,

        /// <summary>
        /// The protection policy of a container was changed. The record's resource is the container.
        /// </summary>
        ContainerPolicyChanged,

        /// <summary>
        /// A system administrator changed which tenants may choose a protection policy. The record's resource is the policy.
        /// </summary>
        ProtectionPolicyPublished,

        /// <summary>
        /// A system administrator drained, undrained, or retired a storage node or one of its volumes. The record's
        /// resource is the storage node or the volume.
        /// </summary>
        StorageNodeStateChanged,

        /// <summary>
        /// A snapshot of a container was taken through Warden. The record's resource is the container; the description
        /// names the snapshot.
        /// </summary>
        SnapshotCreated,

        /// <summary>
        /// A snapshot was deleted through Warden. The record's resource is the container it was taken of.
        /// </summary>
        SnapshotDeleted,

        /// <summary>
        /// A container was rolled back to one of its snapshots. The record's resource is the container.
        /// </summary>
        SnapshotRolledBack,

        /// <summary>
        /// Objects were restored from a snapshot into its container or another one. The record's resource is the
        /// container the snapshot was taken of; the description names the target.
        /// </summary>
        SnapshotRestored,

        /// <summary>
        /// A container was created as a clone of a snapshot, or of another container as it was then. The record's resource
        /// is the new container; the description names the source.
        /// </summary>
        ContainerCloned,

        /// <summary>
        /// A tenant's file-protocol settings changed (whether it offers NFS, and its methods). The record's resource is the
        /// tenant; the description lists the new settings.
        /// </summary>
        FileProtocolsUpdated,

        /// <summary>
        /// An administrator took open files or locks away from an NFS or SMB client. The record's resource is the tenant, or the node
        /// when a system administrator did it for any tenant; the description names the client and the files.
        /// </summary>
        FileHoldsReleased,

        /// <summary>
        /// A TLS client certificate was registered on a credential. The record's resource is the credential; the description
        /// names the certificate's thumbprint and subject.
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
        /// A tenant registered a Kerberos realm. The record's resource is the tenant; the description names the realm.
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
        /// The POSIX uid or gid of a user or credential was set (FP9.3). The record's resource is the user or credential.
        /// </summary>
        PosixIdsChanged,

        /// <summary>
        /// A user's SMB password was set or replaced.
        /// </summary>
        SmbPasswordSet,

        /// <summary>
        /// A user's SMB password was removed.
        /// </summary>
        SmbPasswordRemoved,

        /// <summary>
        /// Whether NFS or SMB clients may use a container, or only read it, changed (FP29.2). The record's resource is the
        /// container; the description has the settings after the change.
        /// </summary>
        ContainerFileAccessUpdated
    }
}
