namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Who an NFS call is from, once Warden has authenticated it (FP9.1, F7): the credential of a registered TLS client
    /// certificate, or the user a Kerberos principal maps to; its tenant; and the POSIX ids it owns files as.
    /// </summary>
    public sealed class WardenNfsPrincipal
    {
        /// <summary>
        /// Cache key: the method and the presented identity.
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// Tenant.
        /// </summary>
        public string TenantId { get; }

        /// <summary>
        /// The authentication, as authorization reads it. Never null.
        /// </summary>
        public AuthenticationContext Authentication { get; }

        /// <summary>
        /// How the caller authenticated.
        /// </summary>
        public NfsAuthMethodEnum Method { get; }

        /// <summary>
        /// POSIX user id new files are owned by.
        /// </summary>
        public long Uid { get; }

        /// <summary>
        /// POSIX group id new files are owned by.
        /// </summary>
        public long Gid { get; }

        /// <summary>
        /// Who, for logs: <c>credential {id}</c> or <c>user {id}</c>.
        /// </summary>
        public string Display { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Cache key.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="authentication">Authentication.</param>
        /// <param name="method">Method.</param>
        /// <param name="uid">POSIX uid.</param>
        /// <param name="gid">POSIX gid.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public WardenNfsPrincipal(string key, string tenantId, AuthenticationContext authentication, NfsAuthMethodEnum method, long uid, long gid)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            TenantId = tenantId ?? throw new ArgumentNullException(nameof(tenantId));
            Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            Method = method;
            Uid = uid;
            Gid = gid;
            Display = (authentication.PrincipalType == PrincipalTypeEnum.Credential ? "credential " : "user ") + (authentication.PrincipalId ?? "unknown");
        }
    }
}
