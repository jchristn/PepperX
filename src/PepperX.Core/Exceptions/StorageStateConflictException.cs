namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// A storage node, volume, job, or plan is not in a state that allows the action. Maps to HTTP 409.
    /// </summary>
    public class StorageStateConflictException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message that says what to do.</param>
        public StorageStateConflictException(string message)
            : base(ApiErrorEnum.Conflict, 409, message)
        {
        }
    }
}
