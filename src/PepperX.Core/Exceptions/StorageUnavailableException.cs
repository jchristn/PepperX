namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Too few storage nodes answer to write, or to read, an object now. It never means that the object does not exist. Maps to HTTP 503.
    /// </summary>
    public class StorageUnavailableException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message that says what to do.</param>
        /// <param name="inner">What the storage nodes answered.</param>
        public StorageUnavailableException(string message, Exception? inner = null)
            : base(ApiErrorEnum.StorageUnavailable, 503, message, inner)
        {
        }
    }
}
