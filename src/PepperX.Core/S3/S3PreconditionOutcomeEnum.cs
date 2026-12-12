namespace PepperX.Core.S3
{
    /// <summary>
    /// What <see cref="S3Preconditions.Evaluate"/> decides about a request's conditional headers
    /// (S3_IMPROVEMENTS_PLAN.md S12, S13).
    /// </summary>
    public enum S3PreconditionOutcomeEnum
    {
        /// <summary>Every condition holds (or none was sent): the request proceeds.</summary>
        Pass = 0,

        /// <summary><c>If-None-Match</c> matched or <c>If-Modified-Since</c> found the object unmodified: <c>304 Not Modified</c> for <c>GET</c> and <c>HEAD</c>. A caller that is not a read (a copy source, a write) answers <c>412 PreconditionFailed</c> instead.</summary>
        NotModified = 1,

        /// <summary><c>If-Match</c> did not match, or <c>If-Unmodified-Since</c> found the object modified: <c>412 PreconditionFailed</c>.</summary>
        PreconditionFailed = 2
    }
}
