namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The result of a range read through the filesystem API. The bytes travel as the raw body on REST and in
    /// <c>DataBase64</c> on WebSockets; they are not serialized with this record.
    /// </summary>
    public class FileDataRead
    {
        #region Public-Members

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Offset of the first byte read.
        /// </summary>
        public long Offset { get; set; } = 0;

        /// <summary>
        /// Bytes read.
        /// </summary>
        public long BytesRead { get; set; } = 0;

        /// <summary>
        /// True when the read reached the end of the file.
        /// </summary>
        public bool Eof { get; set; } = false;

        /// <summary>
        /// Size of the file as this controller sees it (with its uncommitted writes).
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Entity tag of the committed content.
        /// </summary>
        public string? ETag { get; set; } = null;

        /// <summary>
        /// Change counter of the committed content.
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        /// <summary>
        /// The bytes.
        /// </summary>
        [JsonIgnore]
        public byte[] Data { get; set; } = Array.Empty<byte>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileDataRead()
        {
        }

        #endregion
    }
}
