namespace PepperX.Core.Memory
{
    using System;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// One stored payload in the Memory storage driver's table: a string extent (with its header) or a staged
    /// multipart part. While a live entry holds the payload the record is owned, and its bytes are counted in
    /// that entry; otherwise they are counted as staged bytes (an in-flight write, a part, or the payload of a
    /// key that was deleted but whose storage has not been released yet). Mutable state is changed only by
    /// <see cref="MemoryStore"/> under the record's lock.
    /// </summary>
    public sealed class MemoryPayloadRecord
    {
        #region Public-Members

        /// <summary>
        /// Driver-relative location.
        /// </summary>
        public string Location
        {
            get
            {
                return _Location;
            }
        }

        /// <summary>
        /// Container identifier; empty for a multipart part.
        /// </summary>
        public string ContainerId
        {
            get
            {
                return _ContainerId;
            }
        }

        /// <summary>
        /// Owning multipart upload identifier, or null for an extent.
        /// </summary>
        public string? UploadId
        {
            get
            {
                return _UploadId;
            }
        }

        /// <summary>
        /// Stored header, or null for a multipart part. Its metadata object is held as an immutable JSON element.
        /// Never handed out directly; the driver returns copies.
        /// </summary>
        public ExtentHeader? Header
        {
            get
            {
                return _Header;
            }
        }

        /// <summary>
        /// The payload.
        /// </summary>
        public MemoryPayload Payload
        {
            get
            {
                return _Payload;
            }
        }

        /// <summary>
        /// Accounted bytes of the payload (length plus 24 per segment).
        /// </summary>
        public long AccountedBytes
        {
            get
            {
                return _AccountedBytes;
            }
        }

        /// <summary>
        /// UTF-8 length of the compact JSON of the header's metadata object; zero when there is none.
        /// </summary>
        public long ObjectBytes
        {
            get
            {
                return _ObjectBytes;
            }
        }

        /// <summary>
        /// Lowercase hex MD5 of the payload.
        /// </summary>
        public string Md5
        {
            get
            {
                return _Md5;
            }
        }

        /// <summary>
        /// Lowercase hex SHA-256 of the payload.
        /// </summary>
        public string Sha256
        {
            get
            {
                return _Sha256;
            }
        }

        /// <summary>
        /// UTC time the record was written.
        /// </summary>
        public DateTime LastWriteUtc
        {
            get
            {
                return _LastWriteUtc;
            }
        }

        /// <summary>
        /// The current expiry record, or null when none was written. Set by the driver.
        /// </summary>
        public ExtentExpiryRecord? ExpiryRecord { get; set; } = null;

        /// <summary>
        /// Whether a live entry holds the payload.
        /// </summary>
        public bool Owned
        {
            get
            {
                return _Owned;
            }
        }

        /// <summary>
        /// Whether the record was removed from the table.
        /// </summary>
        public bool Removed
        {
            get
            {
                return _Removed;
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Location;
        private readonly string _ContainerId;
        private readonly string? _UploadId;
        private readonly ExtentHeader? _Header;
        private readonly MemoryPayload _Payload;
        private readonly long _AccountedBytes;
        private readonly long _ObjectBytes;
        private readonly string _Md5;
        private readonly string _Sha256;
        private readonly DateTime _LastWriteUtc;
        private bool _Owned = false;
        private bool _Removed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a record.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="containerId">Container identifier; empty for a part.</param>
        /// <param name="uploadId">Upload identifier for a part, else null.</param>
        /// <param name="header">Stored header for an extent, else null.</param>
        /// <param name="payload">Payload.</param>
        /// <param name="objectBytes">UTF-8 length of the metadata object JSON.</param>
        /// <param name="md5">Lowercase hex MD5.</param>
        /// <param name="sha256">Lowercase hex SHA-256.</param>
        /// <param name="lastWriteUtc">Write time.</param>
        public MemoryPayloadRecord(string location, string containerId, string? uploadId, ExtentHeader? header, MemoryPayload payload, long objectBytes, string md5, string sha256, DateTime lastWriteUtc)
        {
            _Location = location ?? throw new ArgumentNullException(nameof(location));
            _ContainerId = containerId ?? String.Empty;
            _UploadId = uploadId;
            _Header = header;
            _Payload = payload ?? throw new ArgumentNullException(nameof(payload));
            _AccountedBytes = MemoryAccountant.StringValueBytes(payload.Length, payload.SegmentCount);
            _ObjectBytes = objectBytes < 0 ? 0 : objectBytes;
            _Md5 = md5 ?? throw new ArgumentNullException(nameof(md5));
            _Sha256 = sha256 ?? throw new ArgumentNullException(nameof(sha256));
            _LastWriteUtc = lastWriteUtc;
        }

        #endregion

        #region Internal-Methods

        internal void SetOwned(bool owned)
        {
            _Owned = owned;
        }

        internal void SetRemoved()
        {
            _Removed = true;
        }

        #endregion
    }
}
