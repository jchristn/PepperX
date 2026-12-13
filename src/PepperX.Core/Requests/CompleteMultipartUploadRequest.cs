namespace PepperX.Core.Requests
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.S3;

    /// <summary>
    /// A protocol-neutral complete-multipart-upload request. The S3 protocol handler translates
    /// S3Server's <c>CompleteMultipartUpload</c> into this type so the service never depends on the S3
    /// library. The listed parts must be strictly ascending with no duplicates.
    /// </summary>
    public class CompleteMultipartUploadRequest
    {
        #region Public-Members

        /// <summary>
        /// The parts the client claims to have uploaded, in the order given. Never null.
        /// </summary>
        public List<CompletedPart> Parts
        {
            get
            {
                return _Parts;
            }
            set
            {
                _Parts = value ?? new List<CompletedPart>();
            }
        }

        /// <summary>
        /// The algorithm of <see cref="Checksum"/> (S11: an <c>x-amz-checksum-&lt;algorithm&gt;</c> header on the S3
        /// <c>CompleteMultipartUpload</c>), or <see cref="S3ChecksumAlgorithmEnum.None"/> when the request carries none.
        /// Set by the S3 handler only (not part of the REST body).
        /// </summary>
        [JsonIgnore]
        public S3ChecksumAlgorithmEnum ChecksumAlgorithm { get; set; } = S3ChecksumAlgorithmEnum.None;

        /// <summary>
        /// The whole object's checksum the client expects (base64; a composite one may carry its <c>-N</c> suffix),
        /// compared with the one completion computes, or null for none. Set by the S3 handler only.
        /// </summary>
        [JsonIgnore]
        public string? Checksum { get; set; } = null;

        /// <summary>
        /// The checksum type the request names (<c>x-amz-checksum-type</c>), which must be the upload's, or null for
        /// none. Set by the S3 handler only.
        /// </summary>
        [JsonIgnore]
        public ChecksumTypeEnum? ChecksumType { get; set; } = null;

        #endregion

        #region Private-Members

        private List<CompletedPart> _Parts = new List<CompletedPart>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty complete-multipart-upload request.
        /// </summary>
        public CompleteMultipartUploadRequest()
        {
        }

        #endregion
    }
}
