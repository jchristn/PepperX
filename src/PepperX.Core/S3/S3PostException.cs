namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A browser-based POST upload (S20) refused with an Amazon S3 error: its status, code, and message. The node turns
    /// it into an S3Server error and Warden into an S3 XML answer.
    /// </summary>
    public sealed class S3PostException : Exception
    {
        #region Public-Members

        /// <summary>HTTP status.</summary>
        public int StatusCode { get; }

        /// <summary>Amazon S3 error code (<see cref="S3ErrorCodes"/>).</summary>
        public string Code { get; }

        /// <summary>The form field the error names (<c>ArgumentName</c> in the error), or null.</summary>
        public string? ArgumentName { get; }

        /// <summary>Further elements of the XML error, in order, after <c>Message</c> (<c>ProposedSize</c> and
        /// <c>MaxSizeAllowed</c> or <c>MinSizeAllowed</c> for a <c>content-length-range</c> refusal). Never null.</summary>
        public List<KeyValuePair<string, string>> Elements { get; } = new List<KeyValuePair<string, string>>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="statusCode">HTTP status.</param>
        /// <param name="code">Error code.</param>
        /// <param name="message">Message.</param>
        /// <param name="argumentName">Field the error names, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="code"/> is null.</exception>
        public S3PostException(int statusCode, string code, string message, string? argumentName = null) : base(message)
        {
            StatusCode = statusCode;
            Code = code ?? throw new ArgumentNullException(nameof(code));
            ArgumentName = argumentName;
        }

        #endregion
    }
}
