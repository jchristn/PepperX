namespace PepperX.Server.Api.S3
{
    using System;

    /// <summary>
    /// An S3 error whose code S3Server 8.1.2 cannot express (its <c>ErrorCode</c> enumeration has no
    /// <c>AccessControlListNotSupported</c>). <see cref="S3ProtocolHandler"/> writes it as an S3 XML error.
    /// </summary>
    internal sealed class S3CodedException : Exception
    {
        #region Internal-Members

        /// <summary>
        /// HTTP status.
        /// </summary>
        internal int StatusCode { get; }

        /// <summary>
        /// S3 error code.
        /// </summary>
        internal string Code { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="statusCode">HTTP status.</param>
        /// <param name="code">S3 error code.</param>
        /// <param name="message">Message.</param>
        internal S3CodedException(int statusCode, string code, string message) : base(message)
        {
            StatusCode = statusCode;
            Code = code ?? throw new ArgumentNullException(nameof(code));
        }

        #endregion
    }
}
