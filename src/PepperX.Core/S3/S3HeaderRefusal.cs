namespace PepperX.Core.S3
{
    using System;

    /// <summary>
    /// Why <see cref="S3HeaderPolicy.Evaluate"/> refused a request: the header that asked for something PepperX cannot
    /// honor, and the S3 error to answer with.
    /// </summary>
    public class S3HeaderRefusal
    {
        #region Public-Members

        /// <summary>
        /// The request header that caused the refusal, in lower case (<c>x-amz-storage-class</c>). Never null.
        /// </summary>
        public string Header { get; }

        /// <summary>
        /// HTTP status: 400, 403, or 501.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// S3 error code, one of <see cref="S3ErrorCodes"/> (<c>NotImplemented</c>, <c>InvalidStorageClass</c>,
        /// <c>InvalidArgument</c>, <c>AccessDenied</c>). Never null.
        /// </summary>
        public string Code { get; }

        /// <summary>
        /// Message for the error body, naming the header. Never null.
        /// </summary>
        public string Message { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="header">The header that caused the refusal.</param>
        /// <param name="statusCode">HTTP status.</param>
        /// <param name="code">S3 error code.</param>
        /// <param name="message">Error message.</param>
        /// <exception cref="ArgumentNullException"><paramref name="header"/>, <paramref name="code"/>, or
        /// <paramref name="message"/> is null.</exception>
        public S3HeaderRefusal(string header, int statusCode, string code, string message)
        {
            Header = header ?? throw new ArgumentNullException(nameof(header));
            StatusCode = statusCode;
            Code = code ?? throw new ArgumentNullException(nameof(code));
            Message = message ?? throw new ArgumentNullException(nameof(message));
        }

        #endregion
    }
}
