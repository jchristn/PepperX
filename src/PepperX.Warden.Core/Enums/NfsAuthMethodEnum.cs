namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// The ways an NFS client authenticates to Warden (F7). AUTH_SYS alone is never one of them.
    /// </summary>
    public enum NfsAuthMethodEnum
    {
        /// <summary>
        /// Mutual TLS (RPC-with-TLS, RFC 9289): the client certificate is registered on a credential.
        /// </summary>
        Tls,

        /// <summary>
        /// RPCSEC_GSS with Kerberos V5 (krb5, krb5i, krb5p): the principal is mapped to a user in the tenant's realm.
        /// </summary>
        Kerberos
    }
}
