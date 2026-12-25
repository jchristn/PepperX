namespace PepperX.Warden.Core.Requests
{
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The NFS part of <see cref="TenantFileProtocolsRequest"/>. A null field keeps its value.
    /// </summary>
    public class NfsTenantSettingsRequest
    {
        /// <summary>
        /// Whether the tenant offers NFS. Turning it on needs a method that is not off.
        /// </summary>
        public bool? Enabled { get; set; } = null;

        /// <summary>
        /// Mutual TLS with a registered client certificate: off, allowed, or required.
        /// </summary>
        public FileAuthModeEnum? Tls { get; set; } = null;

        /// <summary>
        /// Kerberos: off, allowed, or required.
        /// </summary>
        public FileAuthModeEnum? Kerberos { get; set; } = null;

        /// <summary>
        /// Weakest Kerberos flavor accepted.
        /// </summary>
        public KerberosFlavorEnum? KerberosMinimumFlavor { get; set; } = null;
    }
}
