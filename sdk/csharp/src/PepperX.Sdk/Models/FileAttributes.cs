namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An object's file attributes: identity, permission bits, owner, group, timestamps, change counter, and Windows
    /// attributes. Read from <see cref="ObjectMetadata.FileAttributes"/>, which is null for a structured value and a delete
    /// marker. To change them, set <see cref="UpdateMetadataRequest.FileAttributes"/> with any of <see cref="Mode"/>,
    /// <see cref="Uid"/>, <see cref="Gid"/>, <see cref="AccessedUtc"/>, <see cref="ModifiedUtc"/>, and
    /// <see cref="DosAttributes"/>; the other properties are read-only and the server refuses a request that sets one.
    /// A property left null is not sent and keeps its value. Attributes belong to the object, not to one version.
    /// </summary>
    public class FileAttributes
    {
        #region Public-Members

        /// <summary>Object ID. Read-only.</summary>
        public long? ObjectId { get; set; } = null;

        /// <summary>What the object is: <c>File</c> for every object today. Read-only.</summary>
        public string? Kind { get; set; } = null;

        /// <summary>Permission bits as four octal digits, for example <c>0644</c>.</summary>
        public string? Mode { get; set; } = null;

        /// <summary>Owner, 0 to 4294967294.</summary>
        public long? Uid { get; set; } = null;

        /// <summary>Group, 0 to 4294967294.</summary>
        public long? Gid { get; set; } = null;

        /// <summary>Hard link count. Read-only.</summary>
        public int? LinkCount { get; set; } = null;

        /// <summary>Last access time (UTC).</summary>
        public DateTime? AccessedUtc { get; set; } = null;

        /// <summary>Last content change time (UTC).</summary>
        public DateTime? ModifiedUtc { get; set; } = null;

        /// <summary>Last attribute or content change time (UTC). Read-only.</summary>
        public DateTime? ChangedUtc { get; set; } = null;

        /// <summary>Creation time of the object (UTC), kept across overwrites. Read-only.</summary>
        public DateTime? BirthUtc { get; set; } = null;

        /// <summary>The object's change counter, which every change raises. Read-only.</summary>
        public long? ChangeCounter { get; set; } = null;

        /// <summary>
        /// Windows attributes by name: <c>ReadOnly</c>, <c>Hidden</c>, <c>System</c>, <c>Archive</c>, <c>Temporary</c>,
        /// <c>Offline</c>, <c>NotContentIndexed</c>. Null leaves them unchanged; an empty list clears them.
        /// </summary>
        public List<string>? DosAttributes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty file attributes.
        /// </summary>
        public FileAttributes()
        {
        }

        #endregion
    }
}
