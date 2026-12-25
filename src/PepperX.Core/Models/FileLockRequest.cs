namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// Take a byte-range lock (<c>POST .../fs/state/locks</c>, internal).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileLockRequest
    {
        #region Public-Members

        /// <summary>
        /// The file.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Registered client.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// Lock owner within the client (for example a process).
        /// </summary>
        public string Owner { get; set; } = String.Empty;

        /// <summary>
        /// First byte.
        /// </summary>
        public long Offset { get; set; } = 0;

        /// <summary>
        /// Bytes; 0 locks to the end of the file and beyond.
        /// </summary>
        public long Length { get; set; } = 0;

        /// <summary>
        /// Read (shared) or Write (exclusive).
        /// </summary>
        public FileLockTypeEnum Type { get; set; } = FileLockTypeEnum.Write;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileLockRequest()
        {
        }

        #endregion
    }
}
