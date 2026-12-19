namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// A protection policy is in use, is the default, or has a name that is taken. Maps to HTTP 409.
    /// </summary>
    public class ProtectionPolicyInUseException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message that says what to do.</param>
        public ProtectionPolicyInUseException(string message)
            : base(ApiErrorEnum.Conflict, 409, message)
        {
        }
    }
}
