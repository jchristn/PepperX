namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The record of one object, noncurrent version, or delete marker held by a snapshot. It has no payload; read that
    /// with <c>ReadSnapshotObjectAsync</c>.
    /// </summary>
    public class SnapshotObjectRecord
    {
        #region Public-Members

        /// <summary>Identifier of the container.</summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>Container name.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>Object key.</summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>Extent the snapshot references.</summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>Value type.</summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>Payload size in bytes.</summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>SHA-256 of the payload, hex.</summary>
        public string Sha256 { get; set; } = String.Empty;

        /// <summary>MD5 of the payload, hex, or null.</summary>
        public string? Md5 { get; set; } = null;

        /// <summary>Entity tag, or null.</summary>
        public string? Etag { get; set; } = null;

        /// <summary>Content type, or null.</summary>
        public string? ContentType { get; set; } = null;

        /// <summary>Labels.</summary>
        public List<string> Labels
        {
            get
            {
                return _Labels;
            }
            set
            {
                _Labels = value ?? new List<string>();
            }
        }

        /// <summary>Tags.</summary>
        public Dictionary<string, string> Tags
        {
            get
            {
                return _Tags;
            }
            set
            {
                _Tags = value ?? new Dictionary<string, string>();
            }
        }

        /// <summary>When the object (or version) was written.</summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>Absolute expiry, or null.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Value version.</summary>
        public long Version { get; set; } = 0;

        /// <summary>Members of a structured value; 0 for a string.</summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>Version ID; <c>null</c> (the text) for an object written while versioning was off.</summary>
        public string VersionId { get; set; } = "null";

        /// <summary><c>Active</c> for a current object, <c>Noncurrent</c>, or <c>DeleteMarker</c>.</summary>
        public string State { get; set; } = "Active";

        /// <summary>True for a delete marker.</summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>When the version stopped being current, or null.</summary>
        public DateTime? NoncurrentSinceUtc { get; set; } = null;

        #endregion

        #region Private-Members

        private List<string> _Labels = new List<string>();
        private Dictionary<string, string> _Tags = new Dictionary<string, string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotObjectRecord()
        {
        }

        #endregion
    }
}
