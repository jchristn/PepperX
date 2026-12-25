namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What to change on a filesystem object (<c>PATCH /v1.0/containers/{container}/fs/objects/{id}</c>). A property left
    /// null is not sent and keeps its value.
    /// </summary>
    public class FileAttributesUpdate
    {
        #region Public-Members

        /// <summary>
        /// Permission bits as three or four octal digits in a string, for example <c>"0644"</c>.
        /// </summary>
        public string? Mode { get; set; } = null;

        /// <summary>
        /// Owner, 0 to 4294967294.
        /// </summary>
        public long? Uid { get; set; } = null;

        /// <summary>
        /// Group, 0 to 4294967294.
        /// </summary>
        public long? Gid { get; set; } = null;

        /// <summary>
        /// New size in bytes: a smaller size truncates, a larger one extends with a hole that reads as zeros. A folder
        /// refuses it (<see cref="IsADirectoryException"/>), a structured value too (<see cref="NotAFileException"/>).
        /// </summary>
        public long? SizeBytes { get; set; } = null;

        /// <summary>
        /// Last access time (UTC).
        /// </summary>
        public DateTime? AccessedUtc { get; set; } = null;

        /// <summary>
        /// Last content change time (UTC).
        /// </summary>
        public DateTime? ModifiedUtc { get; set; } = null;

        /// <summary>
        /// True sets the modified time to the server's clock (NFS <c>SET_TO_SERVER_TIME</c>).
        /// </summary>
        public bool ModifiedToServerTime { get; set; } = false;

        /// <summary>
        /// Windows attributes by name (<c>ReadOnly</c>, <c>Hidden</c>, <c>System</c>, <c>Archive</c>, ...). Null leaves
        /// them unchanged; an empty list clears them.
        /// </summary>
        public List<string>? DosAttributes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileAttributesUpdate()
        {
        }

        #endregion
    }
}
