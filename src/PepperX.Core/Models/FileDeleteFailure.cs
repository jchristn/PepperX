namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A name that a delete left where it is, and why.
    /// </summary>
    public class FileDeleteFailure
    {
        #region Public-Members

        /// <summary>
        /// Path from the container root.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The path's bytes in base64 when it is not valid UTF-8, else null.
        /// </summary>
        public string? PathBase64 { get; set; } = null;

        /// <summary>
        /// Why it was left.
        /// </summary>
        public ApiErrorEnum Error { get; set; } = ApiErrorEnum.InternalError;

        /// <summary>
        /// The same in words.
        /// </summary>
        public string Message { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileDeleteFailure()
        {
        }

        #endregion
    }
}
