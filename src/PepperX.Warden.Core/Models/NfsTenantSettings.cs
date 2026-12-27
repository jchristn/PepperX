namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Whether a tenant offers NFS through Warden and how its clients authenticate (archive/FILE_PROTOCOLS_PLAN.md F7, FP9.2b). Every
    /// field starts off: a new tenant offers no NFS until its administrator turns it on. AUTH_SYS alone is never accepted.
    /// </summary>
    public class NfsTenantSettings
    {
        /// <summary>
        /// Whether the tenant's containers can be mounted over NFS at all. Needs at least one method that is not off.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Mutual TLS (RPC-with-TLS, RFC 9289) with a client certificate registered on one of the tenant's credentials.
        /// </summary>
        public FileAuthModeEnum Tls { get; set; } = FileAuthModeEnum.Off;

        /// <summary>
        /// RPCSEC_GSS Kerberos V5 with a principal of a realm the tenant registered.
        /// </summary>
        public FileAuthModeEnum Kerberos { get; set; } = FileAuthModeEnum.Off;

        /// <summary>
        /// The weakest Kerberos flavor accepted: <c>Krb5</c> accepts every flavor, <c>Krb5p</c> only privacy.
        /// </summary>
        public KerberosFlavorEnum KerberosMinimumFlavor { get; set; } = KerberosFlavorEnum.Krb5;

        /// <summary>
        /// The Kerberos flavors a client may mount with, from the minimum up; empty when Kerberos is off. Read-only.
        /// </summary>
        public List<KerberosFlavorEnum> KerberosFlavors
        {
            get
            {
                List<KerberosFlavorEnum> flavors = new List<KerberosFlavorEnum>();
                if (Kerberos == FileAuthModeEnum.Off) return flavors;
                foreach (KerberosFlavorEnum flavor in Enum.GetValues<KerberosFlavorEnum>())
                {
                    if (flavor >= KerberosMinimumFlavor) flavors.Add(flavor);
                }

                return flavors;
            }
        }

        /// <summary>
        /// Whether the tenant accepts a method.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <returns>True when NFS is enabled and the method is allowed or required.</returns>
        public bool Accepts(NfsAuthMethodEnum method)
        {
            if (!Enabled) return false;
            return method == NfsAuthMethodEnum.Tls ? Tls != FileAuthModeEnum.Off : Kerberos != FileAuthModeEnum.Off;
        }

        /// <summary>
        /// A copy.
        /// </summary>
        /// <returns>The copy.</returns>
        public NfsTenantSettings Clone()
        {
            return new NfsTenantSettings { Enabled = Enabled, Tls = Tls, Kerberos = Kerberos, KerberosMinimumFlavor = KerberosMinimumFlavor };
        }

        /// <summary>
        /// One line for audit records and logs.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            if (!Enabled) return "NFS off";
            return "NFS on (TLS " + Tls + ", Kerberos " + Kerberos + (Kerberos != FileAuthModeEnum.Off ? ", minimum " + KerberosMinimumFlavor : String.Empty) + ")";
        }
    }
}
