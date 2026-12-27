namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// How a tenant offers one file-protocol authentication method (archive/FILE_PROTOCOLS_PLAN.md F7, F8): not at all, as one of the
    /// methods a client may use, or as the method every client must use.
    /// </summary>
    public enum FileAuthModeEnum
    {
        /// <summary>
        /// The method is refused. The default for a new tenant.
        /// </summary>
        Off,

        /// <summary>
        /// A client may authenticate with the method.
        /// </summary>
        Allowed,

        /// <summary>
        /// Every client must use the method. For NFS, a tenant that requires both mutual TLS and Kerberos takes Kerberos calls
        /// only inside a TLS connection whose certificate is registered in the tenant.
        /// </summary>
        Required
    }
}
