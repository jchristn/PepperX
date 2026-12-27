namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// A tenant's encryption policy for SMB 3. SMB 2 sessions are signed and never encrypted. Values travel as camelCase strings.
    /// </summary>
    public enum WardenSmbEncryptionEnum
    {
        /// <summary>
        /// Sessions are signed, not encrypted.
        /// </summary>
        Off,

        /// <summary>
        /// SMB 3 sessions encrypt when the client can.
        /// </summary>
        Preferred,

        /// <summary>
        /// SMB 3 sessions encrypt; a client that cannot is refused.
        /// </summary>
        Required
    }
}
