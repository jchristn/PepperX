namespace PepperX.Warden.Core.S3
{
    /// <summary>
    /// What <see cref="SigV4.Parse"/> found: nothing (an anonymous request), a well-formed signature, or a malformed
    /// one with the S3 error to return. Not thread-safe.
    /// </summary>
    public class SigV4ParseResult
    {
        /// <summary>
        /// Whether the request presented any authentication (an <c>Authorization</c> header or <c>X-Amz-*</c> presign
        /// parameters).
        /// </summary>
        public bool Presented { get; set; } = false;

        /// <summary>
        /// The parsed signature, or null when absent or malformed.
        /// </summary>
        public SigV4Signature? Signature { get; set; } = null;

        /// <summary>
        /// HTTP status for a malformed signature (400 or 403), or 0.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// S3 error code for a malformed signature (<see cref="S3ErrorCodes"/>), or null.
        /// </summary>
        public string? ErrorCode { get; set; } = null;

        /// <summary>
        /// Message safe to return to the caller, or null.
        /// </summary>
        public string? Message { get; set; } = null;

        /// <summary>
        /// Whether a well-formed signature was found.
        /// </summary>
        public bool IsValid
        {
            get
            {
                return Signature != null && ErrorCode == null;
            }
        }
    }
}
