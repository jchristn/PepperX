namespace PepperX.Warden.Core.Helpers
{
    /// <summary>
    /// Generates Warden's prefixed, K-sortable identifiers with PrettyId (<c>BACKEND_ARCHITECTURE.md</c>, Identifier
    /// Strategy). Every ID is 24 characters including its prefix. This type is thread-safe.
    /// </summary>
    public static class IdGenerator
    {
        /// <summary>
        /// Length of every generated ID, prefix included.
        /// </summary>
        public const int IdLength = 24;

        private static readonly PrettyId.IdGenerator _Generator = new PrettyId.IdGenerator();

        /// <summary>
        /// Generate an ID with a prefix.
        /// </summary>
        /// <param name="prefix">Prefix including its trailing underscore, for example <c>usr_</c>.</param>
        /// <returns>The ID.</returns>
        public static string Generate(string prefix)
        {
            return _Generator.GenerateKSortable(prefix, IdLength);
        }

        /// <summary>Account ID (<c>acc_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string AccountId() { return Generate("acc_"); }

        /// <summary>Tenant ID (<c>ten_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string TenantId() { return Generate("ten_"); }

        /// <summary>Administrator ID (<c>adm_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string AdministratorId() { return Generate("adm_"); }

        /// <summary>User ID (<c>usr_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string UserId() { return Generate("usr_"); }

        /// <summary>Credential ID (<c>crd_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string CredentialId() { return Generate("crd_"); }

        /// <summary>Session ID (<c>ses_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string SessionId() { return Generate("ses_"); }

        /// <summary>Role ID (<c>rol_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string RoleId() { return Generate("rol_"); }

        /// <summary>Permission ID (<c>prm_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string PermissionId() { return Generate("prm_"); }

        /// <summary>Role-permission map ID (<c>rpm_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string RolePermissionMapId() { return Generate("rpm_"); }

        /// <summary>User role assignment ID (<c>ura_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string UserRoleAssignmentId() { return Generate("ura_"); }

        /// <summary>User role map ID (<c>urm_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string UserRoleMapId() { return Generate("urm_"); }

        /// <summary>Credential scope assignment ID (<c>csa_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string CredentialScopeAssignmentId() { return Generate("csa_"); }

        /// <summary>Audit record ID (<c>aud_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string AuditId() { return Generate("aud_"); }

        /// <summary>Request history ID (<c>req_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string RequestHistoryId() { return Generate("req_"); }

        /// <summary>Warden container record ID (<c>wct_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string ContainerId() { return Generate("wct_"); }

        /// <summary>Per-tenant RESP database index mapping ID (<c>cri_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string ContainerRespIndexId() { return Generate("cri_"); }

        /// <summary>Protection policy publication ID (<c>ppp_</c>).</summary>
        /// <returns>The ID.</returns>
        public static string ProtectionPolicyPublicationId() { return Generate("ppp_"); }

        /// <summary>
        /// New snapshot or backup ownership record ID (<c>own_</c>).
        /// </summary>
        /// <returns>The ID.</returns>
        public static string OwnershipId() { return Generate("own_"); }

        /// <summary>
        /// New client certificate ID (<c>ccr_</c>).
        /// </summary>
        /// <returns>The ID.</returns>
        public static string ClientCertificateId() { return Generate("ccr_"); }

        /// <summary>
        /// New Kerberos realm ID (<c>krb_</c>).
        /// </summary>
        /// <returns>The ID.</returns>
        public static string KerberosRealmId() { return Generate("krb_"); }

        /// <summary>
        /// New Kerberos principal mapping ID (<c>kpm_</c>).
        /// </summary>
        /// <returns>The ID.</returns>
        public static string KerberosPrincipalMapId() { return Generate("kpm_"); }
    }
}
