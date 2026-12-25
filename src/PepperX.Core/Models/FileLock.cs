namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A byte-range lock held through the filesystem state routes, or the holder of a conflicting one.
    /// </summary>
    public class FileLock
    {
        #region Public-Members

        /// <summary>
        /// Lock identifier, for <c>DELETE .../fs/state/locks/{lockId}</c>.
        /// </summary>
        public string LockId { get; set; } = String.Empty;

        /// <summary>
        /// The file.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Client holding the lock.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// Lock owner within the client.
        /// </summary>
        public string Owner { get; set; } = String.Empty;

        /// <summary>
        /// First byte.
        /// </summary>
        public long Offset { get; set; } = 0;

        /// <summary>
        /// Bytes; 0 to the end.
        /// </summary>
        public long Length { get; set; } = 0;

        /// <summary>
        /// Read or Write.
        /// </summary>
        public FileLockTypeEnum Type { get; set; } = FileLockTypeEnum.Write;

        /// <summary>
        /// Server instance holding the lock.
        /// </summary>
        public string? InstanceId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileLock()
        {
        }

        #endregion
    }
}
