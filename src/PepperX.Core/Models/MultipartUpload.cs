namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Helpers;

    /// <summary>
    /// An in-progress S3 multipart upload. The identifier (prefix <c>mpu_</c>) is the opaque S3 UploadId
    /// returned to the client at initiation. The upload is transient state: it becomes an object only when
    /// completed, and is reclaimed by the janitor once <see cref="ExpiresUtc"/> passes.
    /// </summary>
    public class MultipartUpload
    {
        #region Public-Members

        /// <summary>
        /// Upload identifier (prefix <c>mpu_</c>). This value is the S3 UploadId.
        /// </summary>
        public string Id
        {
            get
            {
                return _Id;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Id));
                _Id = value;
            }
        }

        /// <summary>
        /// Owning container identifier.
        /// </summary>
        public string ContainerId
        {
            get
            {
                return _ContainerId;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(ContainerId));
                _ContainerId = value;
            }
        }

        /// <summary>
        /// Target object key that the completed upload will create.
        /// </summary>
        public string Key
        {
            get
            {
                return _Key;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Key));
                _Key = value;
            }
        }

        /// <summary>
        /// Content type recorded at initiation and applied to the assembled object. May be null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Tags recorded at initiation and applied to the assembled object. Never null.
        /// </summary>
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

        /// <summary>
        /// UTC time the upload was initiated.
        /// </summary>
        public DateTime InitiatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC time after which the upload is eligible for janitor reclamation.
        /// </summary>
        public DateTime ExpiresUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Time-to-live in seconds to give the completed object, measured from completion. Null when not
        /// requested. At most one of <see cref="ObjectTtlSeconds"/>, <see cref="ObjectExpiresUtc"/>, and
        /// <see cref="ObjectNoExpiry"/> is set; with none, the container default time-to-live applies.
        /// </summary>
        public long? ObjectTtlSeconds { get; set; } = null;

        /// <summary>
        /// Absolute UTC expiry to give the completed object. Null when not requested. Must still be in the
        /// future at completion.
        /// </summary>
        public DateTime? ObjectExpiresUtc { get; set; } = null;

        /// <summary>
        /// When true, the completed object never expires regardless of the container default. Default false.
        /// </summary>
        public bool ObjectNoExpiry { get; set; } = false;

        /// <summary>
        /// The completed object's user metadata and content headers given at initiate (S06), and the checksum
        /// algorithm and type the upload uses (<see cref="ObjectAttributes.ChecksumAlgorithm"/> and
        /// <see cref="ObjectAttributes.ChecksumType"/>, with no value until completion, S11). Null when none was given.
        /// The part layout is never set here; completion records it from the parts.
        /// </summary>
        public ObjectAttributes? Attributes { get; set; } = null;

        /// <summary>
        /// The completed object's file attributes given at initiate (the <c>x-pepperx-file-*</c> headers of S3
        /// <c>CreateMultipartUpload</c>, archive/FILE_PROTOCOLS_PLAN.md FP1.9), applied when the upload completes as a
        /// <c>PutObject</c> applies them. Null when none was given.
        /// </summary>
        public FileAttributes? FileAttributes { get; set; } = null;

        #endregion

        #region Private-Members

        private string _Id = IdGenerator.GenerateMultipartUploadId();
        private string _ContainerId = String.Empty;
        private string _Key = String.Empty;
        private Dictionary<string, string> _Tags = new Dictionary<string, string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty multipart upload.
        /// </summary>
        public MultipartUpload()
        {
        }

        #endregion
    }
}
