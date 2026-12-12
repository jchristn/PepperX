namespace PepperX.Core.S3
{
    /// <summary>
    /// The outcome of <see cref="SigV2Presign.Verify"/>: valid, or the S3 error to return.
    /// </summary>
    public class SigV2PresignResult
    {
        #region Public-Members

        /// <summary>
        /// The access key the URL names (<c>AWSAccessKeyId</c>), or null when it names none.
        /// </summary>
        public string? AccessKey { get; set; } = null;

        /// <summary>
        /// HTTP status of the error, or 0 when valid.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// S3 error code, or null when valid.
        /// </summary>
        public string? ErrorCode { get; set; } = null;

        /// <summary>
        /// Error message, or null when valid.
        /// </summary>
        public string? Message { get; set; } = null;

        /// <summary>
        /// Whether every check passed.
        /// </summary>
        public bool IsValid
        {
            get
            {
                return ErrorCode == null;
            }
        }

        #endregion
    }
}
