namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when the flexible checksum of an upload (<c>x-amz-checksum-&lt;algorithm&gt;</c>, sent as a header or a
    /// trailer) differs from the checksum of the bytes received. Raised when the body ends, before the object is
    /// committed, so a refused upload leaves nothing behind. The message is Amazon S3's ("The CRC32 you specified did not
    /// match the calculated checksum."). Maps to HTTP 400 and the S3 code <c>BadDigest</c>.
    /// </summary>
    public class ChecksumMismatchException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Description of the mismatch.</param>
        /// <param name="inner">Optional inner exception.</param>
        public ChecksumMismatchException(string message, Exception? inner = null)
            : base(ApiErrorEnum.BadRequest, 400, message, inner)
        {
        }

        #endregion
    }
}
