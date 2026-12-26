namespace PepperX.Warden.Core.Responses
{
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// How a tenant's clients connect over NFS now.
    /// </summary>
    public class NfsConnect
    {
        /// <summary>
        /// Whether the tenant offers NFS with a method the system allows.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Whether Warden's NFS listener is on. While it is off nobody can connect.
        /// </summary>
        public bool Listening { get; set; } = false;

        /// <summary>
        /// Mutual TLS with a client certificate.
        /// </summary>
        public FileAuthModeEnum Tls { get; set; } = FileAuthModeEnum.Off;

        /// <summary>
        /// Kerberos.
        /// </summary>
        public FileAuthModeEnum Kerberos { get; set; } = FileAuthModeEnum.Off;

        /// <summary>
        /// The Kerberos flavors a client may mount with, weakest first; empty when Kerberos is off.
        /// </summary>
        public List<KerberosFlavorEnum> KerberosFlavors { get; set; } = new List<KerberosFlavorEnum>();

        /// <summary>
        /// Host names clients mount from. Empty when none are configured: use Warden's own.
        /// </summary>
        public List<string> Hostnames { get; set; } = new List<string>();

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; set; } = 0;
    }
}
