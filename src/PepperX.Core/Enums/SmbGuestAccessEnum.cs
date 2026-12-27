namespace PepperX.Core.Enums
{
    /// <summary>
    /// What guest sessions may do on an SMB share (archive/FILE_PROTOCOLS_PLAN.md F9). Guests are accepted only while
    /// <c>Smb.AllowGuest</c> is true. Persisted by name.
    /// </summary>
    public enum SmbGuestAccessEnum
    {
        /// <summary>
        /// Guests cannot connect to the share (default).
        /// </summary>
        None,

        /// <summary>
        /// Guests can read.
        /// </summary>
        ReadOnly,

        /// <summary>
        /// Guests can read and write.
        /// </summary>
        ReadWrite
    }
}
