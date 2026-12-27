namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// The RPCSEC_GSS Kerberos V5 security flavors (RFC 2623, RFC 7530 3.2.1), weakest first, so a minimum compares by order.
    /// </summary>
    public enum KerberosFlavorEnum
    {
        /// <summary>
        /// Authentication only (<c>sec=krb5</c>, RPCSEC_GSS service none).
        /// </summary>
        Krb5,

        /// <summary>
        /// Authentication and integrity of every call and reply (<c>sec=krb5i</c>, service integrity).
        /// </summary>
        Krb5i,

        /// <summary>
        /// Authentication, integrity, and privacy: calls and replies are encrypted (<c>sec=krb5p</c>, service privacy).
        /// </summary>
        Krb5p
    }
}
