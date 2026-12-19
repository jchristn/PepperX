namespace PepperX.StorageNode.Core.Models
{
    using System;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// Body of an error answer.
    /// </summary>
    public class StorageNodeErrorResponse
    {
        /// <summary>
        /// Error.
        /// </summary>
        public StorageNodeErrorEnum Error { get; set; } = StorageNodeErrorEnum.InternalError;

        /// <summary>
        /// What happened and what to do.
        /// </summary>
        public string Message { get; set; } = String.Empty;

        /// <summary>
        /// HTTP status code.
        /// </summary>
        public int StatusCode { get; set; } = 500;
    }
}
