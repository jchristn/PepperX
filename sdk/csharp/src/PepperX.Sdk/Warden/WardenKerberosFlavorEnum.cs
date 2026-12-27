namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// A Kerberos (RPCSEC_GSS) protection level, weakest first. Values travel as camelCase strings.
    /// </summary>
    public enum WardenKerberosFlavorEnum
    {
        /// <summary>
        /// Authentication only.
        /// </summary>
        Krb5,

        /// <summary>
        /// Authentication and integrity.
        /// </summary>
        Krb5i,

        /// <summary>
        /// Authentication, integrity, and privacy (encryption).
        /// </summary>
        Krb5p
    }
}
