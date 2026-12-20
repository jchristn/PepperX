namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// An object, or other stored data, that cannot be read because too few of its shards are available.
    /// </summary>
    public class UnreadableObject
    {
        /// <summary>
        /// The extent that holds the data.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// <c>Object</c>, or what PepperX keeps there for itself, such as <c>BackupExport</c> or <c>Part</c>.
        /// </summary>
        public string Kind { get; set; } = "Object";

        /// <summary>
        /// Container of the object. Null for anything else.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Key of the object. Null for anything else, and for a binary key, which <see cref="KeyBase64"/> carries.
        /// </summary>
        public string? Key { get; set; } = null;

        /// <summary>
        /// The bytes of the key in base64 when it is not valid UTF-8. Otherwise null.
        /// </summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>
        /// Version of the object. Null for anything else.
        /// </summary>
        public string? VersionId { get; set; } = null;

        /// <summary>
        /// Whether it is the current version of the object.
        /// </summary>
        public bool IsCurrent { get; set; } = true;

        /// <summary>
        /// What the data belongs to when it is not an object.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Size.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Whether it is lost, because too few shards are left on storage that can return.
        /// </summary>
        public bool IsLost { get; set; } = false;

        /// <summary>
        /// Shards that can be read now.
        /// </summary>
        public int ReadableShards { get; set; } = 0;

        /// <summary>
        /// Shards that reading it takes.
        /// </summary>
        public int NeededShards { get; set; } = 1;

        /// <summary>
        /// When it was written.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    }
}
