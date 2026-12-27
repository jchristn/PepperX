namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// An NFS authentication method. Values travel as camelCase strings.
    /// </summary>
    public enum WardenNfsAuthMethodEnum
    {
        /// <summary>
        /// Mutual TLS with a client certificate registered on a credential.
        /// </summary>
        Tls,

        /// <summary>
        /// Kerberos (RPCSEC_GSS) with a principal of a tenant realm.
        /// </summary>
        Kerberos
    }
}
