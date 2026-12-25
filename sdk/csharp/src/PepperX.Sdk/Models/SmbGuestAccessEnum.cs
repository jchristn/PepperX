namespace PepperX.Sdk.Models
{
    /// <summary>
    /// What guest sessions may do on an SMB share. Guests are accepted only while <c>Smb.AllowGuest</c> is true.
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
