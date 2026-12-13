namespace PepperX.Core.Exceptions
{
    using System;

    /// <summary>
    /// Thrown when an <c>aws-chunked</c> body ends without the trailer <c>x-amz-trailer</c> names (absent, or another
    /// checksum in its place). Amazon S3 answers <c>400 MalformedTrailerError</c> with <see cref="AwsMessage"/> (S01.4
    /// probes CHK-4 and CHK-7). A subclass of <see cref="InvalidChecksumException"/>, so callers that cannot send that code
    /// answer <c>400 InvalidRequest</c> with the same message.
    /// </summary>
    public class MalformedTrailerException : InvalidChecksumException
    {
        #region Public-Members

        /// <summary>
        /// Amazon S3's message for <c>MalformedTrailerError</c>.
        /// </summary>
        public const string AwsMessage = "The request contained trailing data that was not well-formed or did not conform to our published schema.";

        /// <summary>
        /// Amazon S3's error code.
        /// </summary>
        public const string AwsCode = "MalformedTrailerError";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception with <see cref="AwsMessage"/>.
        /// </summary>
        /// <param name="inner">Optional inner exception.</param>
        public MalformedTrailerException(Exception? inner = null)
            : base(AwsMessage, inner)
        {
        }

        #endregion
    }
}
