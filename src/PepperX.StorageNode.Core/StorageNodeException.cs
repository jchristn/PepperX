namespace PepperX.StorageNode.Core
{
    using System;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// A storage node refused or failed a request, or did not answer.
    /// </summary>
    public class StorageNodeException : Exception
    {
        /// <summary>
        /// Why.
        /// </summary>
        public StorageNodeErrorEnum Error { get; }

        /// <summary>
        /// Whether another storage node may well succeed where this one did not. False for a malformed request.
        /// </summary>
        public bool IsNodeFault
        {
            get
            {
                return Error != StorageNodeErrorEnum.BadRequest;
            }
        }

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="error">Why.</param>
        /// <param name="message">Message.</param>
        /// <param name="inner">Cause, or null.</param>
        public StorageNodeException(StorageNodeErrorEnum error, string message, Exception? inner = null) : base(message, inner)
        {
            Error = error;
        }
    }
}
