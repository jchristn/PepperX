namespace PepperX.Core.Exceptions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// An error of the filesystem API (archive/FILE_PROTOCOLS_PLAN.md FP6, design/files/DX.md "Errors") that carries a context for the
    /// client: the missing part of a path, the existing object of a name, or the holder of a conflicting lock.
    /// </summary>
    public class FileSystemException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="errorType">Error type.</param>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Message that says what to do.</param>
        /// <param name="context">Context for the client, or null.</param>
        /// <param name="inner">Optional inner exception.</param>
        public FileSystemException(ApiErrorEnum errorType, int statusCode, string message, Dictionary<string, object>? context = null, Exception? inner = null)
            : base(errorType, statusCode, message, inner)
        {
            Context = context;
        }

        #endregion
    }
}
