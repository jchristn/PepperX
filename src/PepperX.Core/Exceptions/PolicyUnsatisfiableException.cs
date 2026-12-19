namespace PepperX.Core.Exceptions
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// The storage nodes that exist cannot hold a protection policy. Maps to HTTP 409.
    /// </summary>
    public class PolicyUnsatisfiableException : PepperXException
    {
        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="message">Human-readable message that says what to do.</param>
        /// <param name="context">The policy, and how many failure domains it needs and has.</param>
        public PolicyUnsatisfiableException(string message, Dictionary<string, object>? context = null)
            : base(ApiErrorEnum.PolicyUnsatisfiable, 409, message)
        {
            Context = context;
        }
    }
}
