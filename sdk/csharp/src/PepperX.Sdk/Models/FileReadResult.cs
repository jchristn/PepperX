namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Bytes read from a file by offset (<c>GET /v1.0/containers/{container}/fs/objects/{id}/data</c>). A read past the end
    /// returns no bytes and <see cref="Eof"/> true.
    /// </summary>
    public class FileReadResult
    {
        #region Public-Members

        /// <summary>
        /// The bytes read, up to the count asked for. Holes read as zeros.
        /// </summary>
        [JsonIgnore]
        public byte[] Data
        {
            get
            {
                return _Data;
            }
            set
            {
                _Data = value ?? Array.Empty<byte>();
            }
        }

        /// <summary>
        /// True when the read reached the end of the file.
        /// </summary>
        public bool Eof { get; set; } = false;

        /// <summary>
        /// The file's ETag, or null.
        /// </summary>
        public string? ETag { get; set; } = null;

        /// <summary>
        /// The object read.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// The offset the read started at.
        /// </summary>
        public long Offset { get; set; } = 0;

        /// <summary>
        /// The number of bytes read (the length of <see cref="Data"/>).
        /// </summary>
        public long BytesRead { get; set; } = 0;

        /// <summary>
        /// The object's change counter.
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        /// <summary>
        /// The file's size in bytes, when the answer carries it (WebSockets); null over REST.
        /// </summary>
        public long? SizeBytes { get; set; } = null;

        #endregion

        #region Private-Members

        private byte[] _Data = Array.Empty<byte>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileReadResult()
        {
        }

        #endregion
    }
}
