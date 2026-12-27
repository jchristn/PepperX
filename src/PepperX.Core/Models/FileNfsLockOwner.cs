namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The owner of an NFS or NLM lock.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileNfsLockOwner
    {
        #region Public-Members

        /// <summary>
        /// The client as the protocol names it.
        /// </summary>
        public string Caller { get; set; } = String.Empty;

        /// <summary>
        /// Process, for NLM.
        /// </summary>
        public int ProcessId { get; set; } = 0;

        /// <summary>
        /// Opaque owner bytes, in hexadecimal.
        /// </summary>
        public string Handle { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileNfsLockOwner()
        {
        }

        #endregion
    }
}
