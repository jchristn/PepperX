namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// Memory mode: a write would exceed the memory limit and nothing could be evicted. Maps to HTTP 507.
    /// </summary>
    public class InsufficientStorageException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message naming the limit.</param>
        public InsufficientStorageException(string message)
            : base(ApiErrorEnum.InsufficientStorage, 507, message)
        {
        }

        #endregion
    }
}
