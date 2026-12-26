namespace PepperX.Warden.Core.Models
{
    using System;

    /// <summary>
    /// A name under which a Warden's NFS server keeps its opens and locks on the nodes (<c>fileinstances</c>, FP9.8), with the
    /// secret that proves a restarted Warden may take it over. The lease <c>file-instance/&lt;id&gt;</c> says which replica uses it.
    /// </summary>
    public class FileInstance
    {
        /// <summary>
        /// Instance ID, as the nodes know it.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Host and port that used it last, so a restarted Warden finds its own; empty when it lost the name to another.
        /// </summary>
        public string HostKey { get; set; } = String.Empty;

        /// <summary>
        /// The secret, encrypted under <c>Auth.SecretEncryptionKey</c>.
        /// </summary>
        public string SecretEncrypted { get; set; } = String.Empty;

        /// <summary>
        /// When it was made (UTC).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When a replica last started with it (UTC).
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileInstance()
        {
        }
    }
}
