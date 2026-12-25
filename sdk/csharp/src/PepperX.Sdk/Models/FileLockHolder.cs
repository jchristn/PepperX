namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The client that holds a byte-range lock, from the <c>Context.Holder</c> of a <c>LockConflict</c> error
    /// (<see cref="LockConflictException.Holder"/>).
    /// </summary>
    public class FileLockHolder
    {
        #region Public-Members

        /// <summary>
        /// The file protocol client that holds the lock.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// The lock owner within that client.
        /// </summary>
        public string Owner { get; set; } = String.Empty;

        /// <summary>
        /// The first byte locked.
        /// </summary>
        public long Offset { get; set; } = 0;

        /// <summary>
        /// The number of bytes locked; 0 means to the end of the file.
        /// </summary>
        public long Length { get; set; } = 0;

        /// <summary>
        /// The node or Warden instance that holds the lock for the client, or null.
        /// </summary>
        public string? InstanceId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileLockHolder()
        {
        }

        #endregion
    }
}
