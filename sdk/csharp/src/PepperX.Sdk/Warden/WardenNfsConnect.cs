namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// How a tenant's clients connect over NFS.
    /// </summary>
    public class WardenNfsConnect
    {
        #region Public-Members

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
        public WardenFileAuthModeEnum Tls { get; set; } = WardenFileAuthModeEnum.Off;

        /// <summary>
        /// Kerberos.
        /// </summary>
        public WardenFileAuthModeEnum Kerberos { get; set; } = WardenFileAuthModeEnum.Off;

        /// <summary>
        /// The Kerberos flavors a client may mount with, weakest first; empty when Kerberos is off.
        /// </summary>
        public List<WardenKerberosFlavorEnum> KerberosFlavors { get; set; } = new List<WardenKerberosFlavorEnum>();

        /// <summary>
        /// Host names clients mount from. Empty when none are configured: use Warden's own.
        /// </summary>
        public List<string> Hostnames { get; set; } = new List<string>();

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenNfsConnect()
        {
        }

        #endregion
    }
}
