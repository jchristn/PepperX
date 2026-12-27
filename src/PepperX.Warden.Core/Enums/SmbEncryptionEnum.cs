namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// A tenant's SMB encryption policy (archive/FILE_PROTOCOLS_PLAN.md F8). It applies to SMB 3.0 and later: SMB 2.0.2 and 2.1 cannot
    /// encrypt, so their sessions are signed only, whatever the policy.
    /// </summary>
    public enum SmbEncryptionEnum
    {
        /// <summary>
        /// Warden does not ask for encryption. Sessions are signed.
        /// </summary>
        Off,

        /// <summary>
        /// SMB 3 sessions are encrypted when the client can; a client that cannot is served signed.
        /// </summary>
        Preferred,

        /// <summary>
        /// SMB 3 sessions are encrypted, and an SMB 3 client that cannot encrypt is refused.
        /// </summary>
        Required
    }
}
