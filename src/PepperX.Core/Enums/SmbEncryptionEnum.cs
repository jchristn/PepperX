namespace PepperX.Core.Enums
{
    /// <summary>
    /// Encryption on an SMB share. Persisted by name.
    /// </summary>
    public enum SmbEncryptionEnum
    {
        /// <summary>
        /// Sessions are encrypted when the client can encrypt (SMB 3 with an account); SMB 2 and guest sessions are not (default).
        /// </summary>
        Preferred,

        /// <summary>
        /// Only encrypted sessions can connect, which refuses SMB 2 dialects and guests.
        /// </summary>
        Required,

        /// <summary>
        /// The share asks for nothing more. OpenCIFS 0.3.1 encrypts per session, not per share, so a session the controller
        /// encrypts for another reason stays encrypted on this share too.
        /// </summary>
        Off
    }
}
