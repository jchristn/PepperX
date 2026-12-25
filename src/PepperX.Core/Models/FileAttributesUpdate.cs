namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Attributes to change (<c>PATCH .../fs/objects/{id}</c>); a property left out keeps its value. <see cref="SizeBytes"/> truncates
    /// or extends a file (extending leaves a hole).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileAttributesUpdate
    {
        #region Public-Members

        /// <summary>
        /// Permission bits as three or four octal digits in a string, such as "0640".
        /// </summary>
        public string? Mode { get; set; } = null;

        /// <summary>
        /// Owner.
        /// </summary>
        public long? Uid { get; set; } = null;

        /// <summary>
        /// Group.
        /// </summary>
        public long? Gid { get; set; } = null;

        /// <summary>
        /// New size of a file.
        /// </summary>
        public long? SizeBytes { get; set; } = null;

        /// <summary>
        /// Access time.
        /// </summary>
        public DateTime? AccessedUtc { get; set; } = null;

        /// <summary>
        /// Modification time.
        /// </summary>
        public DateTime? ModifiedUtc { get; set; } = null;

        /// <summary>
        /// Set the modification time to the server's clock (NFS SET_TO_SERVER_TIME).
        /// </summary>
        public bool ModifiedToServerTime { get; set; } = false;

        /// <summary>
        /// Windows attributes by name: ReadOnly, Hidden, System, Archive, Temporary, Offline, NotContentIndexed.
        /// </summary>
        public List<string>? DosAttributes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileAttributesUpdate()
        {
        }

        #endregion
    }
}
